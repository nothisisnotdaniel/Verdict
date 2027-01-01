# Identity, peers, signing and sealing

Each Verdict instance has its own keys, knows its peers by their peer card, signs every message and seals it to one
recipient (architecture: trust and privacy). The relay sees only sealed blobs and can neither read nor forge them.

## Where the code lives

- `src/Verdict.Core/Identity/` (namespace `Verdict.Core.Identity`, no packages, no file access):
  - `ICurve25519`: Ed25519 public key from private, sign, verify; X25519 public key from private, agree. .NET 10
    has no Ed25519 or X25519 API, and Core takes no package, so Core asks for this interface.
  - `IIdentityKeys`: the own instance's keys (public signing and sealing keys, `Sign`, `Agree`); private keys stay
    inside the implementation.
  - `IRandomSource` (`GetBytes(count)`) and `SystemRandomSource` (the system's cryptographic generator). Key
    generation and sealing take it; tests pass a fixed fake. It is separate from the relay's `INonceSource`, which
    gives fixed 32-byte nonces.
  - `PublicIdentity`, `PeerCard`, `InviteCode`, `PeerBook`, `Fingerprint`, `Envelope`, `OpenedMessage`,
    `SignedVerdicts`, `IdentityException`.
  - `ParticipantId.FromSigningKey(key)` (in `Verdict.Core`): the canonical base64url (no padding) of the 32-byte
    signing key, the same text as the peer's relay mailbox.
- `src/Verdict.Identity/` (BouncyCastle.Cryptography 2.6.2, the relay's version): `BouncyCurve25519`,
  `InstanceKeys` (implements `IIdentityKeys` and the relay client's `IRelaySigner`), `KeyStore`, `PeerStore`,
  `FolderCheck`, and
  internally `OwnerOnlyFile` (file and folder checks) and `NativeFile` (the native open and `fstat`).
  It also holds the desktop's `SettingsStore`, `RequestStore` and `FileOutboxStore` (internally `JsonFile`), checked
  and written like `peers.json` ([desktop.md](desktop.md)). `Verdict.Requests` and
  Desktop reference it. It is published as the package `Verdict.Identity`, which `Verdict.Requests` brings with it
  ([requests.md](requests.md)).

## Keys on disk

`new KeyStore(curve, random).LoadOrCreate(folder)` returns the `InstanceKeys` of a data folder:

| File | Content |
|------|---------|
| `signing.key` | the Ed25519 private key (seed): exactly 32 raw bytes |
| `sealing.key` | the X25519 private key: exactly 32 raw bytes |

- A missing key file is created with 32 new random bytes, under the identity lock and through a temp file with a
  random name (see "Two apps, one folder"), then moved to its name without replacing a file that is there. When
  both key files exist they are only read: no lock, no write. A missing folder is created.
- On a new folder (see "The folder check") `LoadOrCreate` writes an empty `peers.json` before either key, all in one
  hold of the identity lock. So keys without a contacts file always mean an older Verdict, also after a start that
  broke off.
- The data folder (`OwnerOnlyFile.PrepareFolder`, also used by `PeerStore`) is created `0700` when nothing is
  there. Otherwise it is opened without following a link (below) and refused, with nothing created in it, when it
  is a symbolic link ("The data folder is a link."), not a folder ("The data folder is not a folder.") or, on macOS
  and Linux, owned by another uid than the process's effective uid ("The data folder is owned by another user.");
  "The data folder could not be opened." and "The data folder could not be checked." (also on a platform that is
  not supported, below) cover the rest.
  A folder that grants group or others access is narrowed to `0700` on its open handle. Only the folder's own last
  part is checked: the folders above it belong to the user (on macOS `/var` itself is a link).
- macOS and Linux: each key file is created `0600` through `UnixCreateMode`, so it is owner-only from the first
  moment (never `chmod` after the write).
- Loading (`OwnerOnlyFile.Read`, shared with `peers.json`) opens the file once through `NativeFile`, then makes
  every check on that open handle, never again by path, and refuses, with an `IdentityException`, leaving the file
  as it is:

  | Key file | Message |
  |----------|---------|
  | a symbolic link | A key file is a link. |
  | a folder, a FIFO, a device or anything else that is not a regular file | A key file is not a regular file. |
  | macOS and Linux: owned by another uid than the process's effective uid | A key file is owned by another user. |
  | macOS and Linux: a mode that grants the group or others any access | A key file grants access to group or others. |
  | not exactly 32 bytes | A key file does not have 32 bytes. |
  | the open fails for another reason (no access, a socket) | A key file could not be opened. |
  | the handle cannot be described, or the platform is not supported (below) | A key file could not be checked. |

- `NativeFile` is the one place in Identity that calls the operating system, because .NET has neither a
  link-refusing, non-blocking open nor a file owner's uid; the imports, flags and `struct stat` layouts it uses are in
  Verdict.Native ([native.md](native.md)), shared with Outputs' `RegularFile`:
  - macOS and Linux: `open(path, O_RDONLY | O_NOFOLLOW | O_NONBLOCK | O_NOCTTY | O_CLOEXEC)` from the C library
    (`libc.so.6` on glibc). A link at the last part fails with `ELOOP` (the link message); a FIFO opens at once
    without a writer and `fstat` names it. `fstat` gives the kind, owner and size; its `struct stat` offsets are
    per platform, and every call checks them against .NET's `File.GetUnixFileMode(handle)` on the same handle (a
    mismatch is "could not be checked"). The two reads happen at two moments, so a mismatch counts only when the
    mode did not change during the check: on a mismatch `Describe` calls `fstat` again, and when that mode differs
    from the first one (another store or program narrowed the data folder to `0700` in between) it makes the
    whole check again, at most 3 times in all (`NativeFile.DescribeTries`, the shared `UnixFile.StatTries`). A
    mismatch with an unchanged `fstat` mode, or one left after the last try, is refused as before. `geteuid` gives
    the expected owner.
  - Supported platforms: macOS (arm64 and x64), Linux x64 and Linux arm64 (glibc or musl), and Windows. On any
    other (Linux arm32, FreeBSD, any layout `NativeFile` does not know) it throws `PlatformNotSupportedException`
    before any native call, and `OwnerOnlyFile` maps that to the fixed `IdentityException` "… could not be
    checked." ("The data folder could not be checked.", "A key file could not be checked."), so a caller that
    catches only `IdentityException` fails closed without crashing. The Unix flavour comes in as `NativePlatform`
    (`NativePlatform.Current` in the app; tests pass an unknown one through the stores' internal constructors).
  - Windows: `CreateFileW` with `FILE_FLAG_OPEN_REPARSE_POINT` (and `FILE_FLAG_BACKUP_SEMANTICS` for folders), so
    a link opens as itself; `GetFileInformationByHandle` refuses a reparse point as a link and a folder, and
    `GetFileType` anything that is not a disk file. Owner and mode are not checked (below).
  - Tests cannot `chown`, so `KeyStore` and `PeerStore` have internal constructors that take the expected owner
    uid and the `NativePlatform`; the tests pass another uid.
- Windows: no owner or mode checks; the files get the user profile's default ACL. Windows ACLs and owners are out
  of scope (701): a file an elevated process creates is owned by the Administrators group, so an owner check would
  refuse the user's own files.
- No rotation, revocation, backup or passphrase protection yet.
- `InstanceKeys` never exposes a private key: no property, and `ToString()` names only the public signing key.
  `InstanceKeys.Generate(curve, random)` makes in-memory keys (tests, tools).

## Peer card

One line a user pastes to add a peer:

```
verdict-peer-v1.<name>.<signKey>.<sealKey>.<check>
```

Every part after the prefix is base64url without padding: `name` the UTF-8 bytes of the display name, `signKey`
the 32-byte Ed25519 public key, `sealKey` the 32-byte X25519 public key, `check` the first 4 bytes of SHA-256 over
the ASCII text before the last dot. `PeerCard.Format(identity)` writes it; `PeerCard.Parse(text)` ignores outer
white space and refuses (in this order) a card over 512 characters, a part count other than five, a wrong prefix,
a part that is not canonical base64url, a wrong check, a key that is not 32 bytes, a name over 100 UTF-8 bytes,
a name that is not valid UTF-8 and a blank name.

The name is untrusted peer text: stored as given (1 to 100 UTF-8 bytes) and cleaned where the desktop app shows it
(`SafeText`, [desktop.md](desktop.md)).

## Invite code

A short one-time code that stands in for a peer card (job 743) and connects both sides (job 749): the inviter's
app parks its card on the relay and shows the code; the invitee pastes the code, the app takes the card from the
relay, adds the inviter as a Verified peer and sends its own card back sealed; the inviter's app then adds the
invitee as a Verified peer.

```
verdict-invite-v2.<secret>.<check>
```

Both parts are canonical base64url without padding, 22 characters each, 63 characters in all.

- `secret`: 16 bytes from `IRandomSource`. It never leaves the two apps; everything below is derived from it.
- `Id`: base64url of the first 16 bytes of SHA-256 over ASCII `verdict-invite-id-v2\n` followed by the 16 secret
  bytes. It is the name the relay keeps the card under (`POST /invites/{id}`, [relay.md](relay.md), "Invites").
  The id is not in the code text, and the secret cannot be computed from it.
- reply key: SHA-256 over ASCII `verdict-invite-reply-v2\n` followed by the secret bytes (32 bytes, never sent).
- `check`: the first 16 bytes of SHA-256 over ASCII `verdict-invite-v2\n` followed by the exact card bytes the
  inviter uploaded (the UTF-8 text of `PeerCard.Format`). The relay holds the card and could compute a check, but
  cannot change this one: it is in the code, which the relay never sees.

`InviteCode.Create(random, card)` makes a code, `InviteCode.Parse(text)` reads one (outer white space is ignored)
and `Matches(card)` compares the check in fixed time. `Parse` refuses with "The invite code is not valid." a text
over 80 characters, a part count other than three, another prefix, and a part that is not canonical base64url of
16 bytes. A `verdict-invite-v1.` code (job 743) is another prefix and is refused: an inviter and an invitee on
different versions make a new code after both upgraded.

`ReplyProof(card)` is HMAC-SHA256 under the reply key over the exact bytes of the invitee's own card text (32
bytes), and `ProvesReply(card, proof)` compares it in fixed time (false for a proof of another length). The proof
shows that the sender of a reply holds the code and binds the reply to that one card: a proof copied onto another
card fails.

`Clear()` (job 824) zeroes the reply key with `CryptographicOperations.ZeroMemory` once the code's use ends, so a
memory dump holds less key material; it can be called more than once. `IsCleared` reads the key buffer itself and
is true only when every byte is 0. A cleared code makes and proves no reply: `ProvesReply` returns false without
computing an HMAC (an HMAC under the all-zero key could be forged), and `ReplyProof` throws
`InvalidOperationException` "The invite code was cleared.". `Id`, `Text` and `Matches` work as before. The secret
inside `Text` and the text the user pasted are .NET strings and cannot be zeroed.

Why the relay never sees the secret (the v1 code carried the relay's id itself): with the id alone the relay, or
anyone who reads its traffic, could neither make a reply proof nor guess the code. Whoever can add itself to the
inviter's peer book must hold the code, not just see the request path.

Why the check covers the whole card: the relay is not trusted, and it holds the card unsealed. A check over the
signing key alone would let the relay keep that key and swap the sealing key (to read what the invitee later seals
to the inviter) or the name (to pass one peer off as another). With every byte of the card under the check, any
other card fails `Matches`, and forging one that passes needs a second preimage of 128 bits. The peer card's own
4-byte check only catches typing errors and is no protection here.

What the code gives and does not give:

- Whoever has the code can take the card once, within 60 minutes. Someone who sees the code first can take the
  card before the invitee does: that uses the invite up and shows a public card, nothing more; the invitee then
  gets "The invite was not found: it is used up or has expired." and the inviter makes a new code. Taking a card
  first cannot swap the card, which the check refuses.
- Whoever has the code can also send the one reply the inviter takes for it, within the same 60 minutes, and so
  become a Verified peer of the inviter under a name of its choice. The inviter sees that name in the note
  "<name> accepted your invite and is now in your peers." and in the peer list, and can remove the verification
  there. A code is therefore worth as much as the channel it travelled over, in both directions.
- A reply under a name that reads as the inviter's own name or as another peer's name is not marked Verified: a
  new sender is added Unverified, and a sender already in the book keeps the flag it has. The names are compared
  by a key made for this decision only (`NameKey`): `SafeText.OneLine`; then without every invisible code point,
  which is the Unicode category Format (Cf: the soft hyphen, the zero-width joiners, U+061C, U+180E, U+2061 to
  U+2064 and more), U+034F, U+17B4, U+17B5, the Mongolian free variation selectors (U+180B to U+180F), the
  Hangul fillers (U+115F, U+1160, U+3164, U+FFA0), the Braille pattern blank (U+2800), the variation selectors
  (U+FE00 to U+FE0F, U+E0100 to U+E01EF), the reserved default-ignorables U+2065 and U+FFF0 to U+FFF8, and the
  whole range U+E0000 to U+E0FFF (the tag characters U+E0000 to U+E007F and the reserved default-ignorables
  U+E0080 to U+E00FF and U+E01F0 to U+E0FFF among them); every Unicode noncharacter (U+FDD0 to U+FDEF, U+FFFE,
  U+FFFF and the last two code points of each further plane) as U+FFFD, because the runtime refuses to
  normalise U+FFFE; then normalised to NFKC, so a composed and a decomposed letter ("ë" as one code point or as
  "e" with a combining mark) and a letter and its compatibility forms (a fullwidth "Ｂ") are one; then every
  Unicode white space as one space, runs collapsed, trimmed. A name that holds a blank filler that can stand for
  a space (U+2800, U+3164 or U+FFA0) gets a second key: the same steps, but each of these three becomes a space
  before NFKC instead of being dropped (U+115F and U+1160 stay dropped in both), so "Bob", U+2800, "Doe" reads
  both as "BobDoe" and as "Bob Doe", and "Bo", U+2800, "b Doe" both as "Bob Doe" and as "Bo b Doe". Two names
  read alike when any key of one equals any key of the other; a name without these three has its one key, as
  before. NFKC and not NFC because the key only decides whether a sender is marked Verified without a compare,
  so folding more is the safe side; the key is never stored or shown. A name that still cannot be normalised (in
  one of its readings) has no key, and the reply is then not marked Verified: taking a reply never throws on a
  name (a test seam, `RequestServiceOptions.NameNormalizer`, internal and never set by the app, makes the normaliser
  throw to check this). This check catches only names that differ in these ways; any other difference gives another key,
  even where the pages show the two names alike. One known gap is letters of another script that look the same
  (homoglyphs, a Cyrillic "о" for a Latin "o"), and any other blank-looking code point than the three fillers above in
  place of a space. A sender with such a name is still marked Verified, so these stay with the fingerprint compare, as
  for a pasted card. With the exact name of a known peer, `PeerBook.Add` also clears that peer's Verified flag, as a
  pasted card of that name does: whoever holds a code can so make the inviter compare one fingerprint again, and nothing
  more. The Peers page says so in a fixed line under the note ([desktop.md](desktop.md), "Pages"), and the peer list
  shows both as Unverified.
- Both apps mark the other side Verified without a fingerprint compare: the code is the out-of-band check, just
  as the manual compare is worth as much as the channel used to compare. Both cover the signing key and the
  sealing key: the code's check covers the whole card (see the check above), the reply's proof covers the whole
  card of the invitee, and the fingerprint of the manual compare covers both keys.
- The inviter's app keeps its open codes in memory only: after a restart of the inviter's app a reply to an
  earlier code is dropped, and the invitee sends its card or the inviter makes a new code. The invitee is not
  told that its reply was dropped.
- While the relay holds the card it can read the display name and the public keys in it ([relay.md](relay.md)).
  The reply is a sealed envelope like every other message: the relay reads neither the invitee's card nor the
  proof in it.

## Peer book and peers.json

`PeerBook(own)` holds the peers in the order added. `Add` refuses a peer with the own signing or sealing key and a
peer whose signing key or sealing key is already in the book; a refused add changes nothing. `Find(signingKey)`
returns the peer or null.

`Remove(signingKey)` (job 1164) takes a peer out of the book ("The peer is not known." for any other key) and keeps
its signing key and last name in `Removed`, each key once. `Find` and `Peers` never return a removed peer, so `Envelope`
opens no message from it; `Removed` has no sealing key and serves names only. `Add` of a removed card makes it a new,
Unverified peer. Its entry stays for good, because a request whose deadline passed while the person was gone must not
open again ([requests.md](requests.md), "Removing a peer").

Each peer has a Verified flag (job 720). It is advisory: `Envelope.Open` and the desktop's inbound rules never read
it, so a message from an Unverified peer is taken exactly as from a Verified one. A new peer is Unverified.
`SetVerified(signingKey, bool)` sets or clears it (an unknown key: "The peer is not known.", nothing changes) and
`IsVerified(signingKey)` reads it (false for an unknown key and the own one). `Add` of a card whose name equals
(ordinal) a known peer's name, with other keys, adds it Unverified and clears the flag of every known peer of that
name, so a lookalike card makes the user compare again; a refused add keeps every flag.

### Fingerprint

`Fingerprint.Of(signingKey, sealingKey)` is what two people compare out of band before marking each other
Verified; `Fingerprint.Of(identity)` is the same for a `PublicIdentity`. It is the first 9 bytes of SHA-256 over
ASCII `verdict-fingerprint-v2\n`, then the 32-byte Ed25519 signing key, then the 32-byte X25519 sealing key (always
in this order), base64url (12 characters), grouped 4-4-4 with U+00B7 (`·`). Two all-zero keys give
`Vl0s·KaYU·GacC`; signing key bytes 0, 1, …, 31 with sealing key bytes 32, 33, …, 63 give `hJaT·8pyn·ZLsT`. A
signing or sealing key that is not 32 bytes: "A public key does not have 32 bytes.". 72 bits, domain-separated:
enough for a human check, not a key identity.

The fingerprint covers both public keys of the card (job 748), so a card whose sealing key was swapped on the way
shows another fingerprint and the compare fails; there is no method that takes one key. The display name is not
part of it (the own fingerprint shows before a name is set; a lookalike name clears the flags in `PeerBook.Add`).

Builds before job 748 used `verdict-fingerprint-v1\n` and the signing key only. Every fingerprint therefore differs
from the one an older build shows: both sides need a build with job 748 to compare. A Verified flag given by an
older build proved the signing key only, so it does not count: it loads Unverified (below) and the user compares
again. The flag is advisory (`Envelope.Open` never reads it), so no message is refused after the update.

### peers.json

`PeerStore(folder)` keeps the book in `peers.json` (version 3):

```json
{
  "version": 3,
  "peers": [
    { "card": "verdict-peer-v1.…", "verified": null },
    { "card": "verdict-peer-v1.…", "verified": "RgK3·uK4n·_3dc" }
  ]
}
```

Once a peer was removed (job 1164) the root also has `removed`, written in the same file write as `peers`:

```json
"removed": [{ "id": "<participant id>", "name": "Anna" }]
```

Each entry has exactly `id` (a participant id in its canonical text, not the own one) and `name` (1 to 100 UTF-8
bytes, not blank), each once, and no id twice; anything else is refused with "The peer file is not valid.". Without a
removal `removed` is not written, and a file without it loads.

`verified` is the fingerprint the flag was given for, or null. `Load` marks a peer Verified only when it equals the
card's `Fingerprint.Of` (signing key and sealing key), so a hand-edited or replaced card, also one in which only the
sealing key was replaced, loads Unverified. A `verified` written by a build before job 748 (the signing-key-only
fingerprint) never equals it either: the file loads without error, that peer is Unverified, and the next write has
null for it. Flags are applied
after every card is added (two peers of one name can both stay Verified). Each entry has exactly `card` (a string)
and `verified` (a string or null), each once; any other entry (missing or extra property, duplicate, other type) is
refused with "The peer file is not valid." and the file is left as it is.

**Older formats.** Version 2 has the shape of version 3. A version 1 file (`{"version":1,"peers":["verdict-peer-v1.…",
…]}`) has cards only, so every peer loads Unverified. Only a store made with `convertOlder: true` reads them, and only
Verdict makes one (`RequestServiceOptions.ConvertOlderContacts`):

- Verdict converts at its start, in the start's one hold of the identity lock, through the same parser and card checks
  as every load, so a conversion adds no contact and no mark.
- The old file is first copied byte for byte, owner-only, to `peers.v1.json` or `peers.v2.json`; an existing copy is
  never overwritten. Then `peers.json` is replaced. When either write fails or the folder is in use, the old file stays,
  Verdict starts with its contacts, and the next contact change or start tries again.
- A start that breaks off in between leaves the old file or the complete new one, never less. A version 3 file is not
  written again.
- Every other store refuses version 1 and 2 with "Verdict needs an update." in `Load`, `LoadIfChanged`, `Change` and
  `Save`, by the same rule as the folder check below, and changes nothing. Any other number is "The peer file is not
  valid." with and without the switch.

**Older builds.** The number went from 2 to 3 although the shape stayed, so that every older build refuses the file:
one from before job 1164 would drop `removed` at its next write. An older build does not start on a version 3 file, and
one that is already running changes no contact. `tests/OldBuilds/run.sh` shows this with the real code of `v0.2.0` and
`f18fd4c`; run it by hand when the contacts file changes (it is not part of CI).

**Quit an old Verdict before you update, because one that is still running can write its other files.** Only
`peers.json` is protected by its number; `requests.json`, `outbox.json` and `settings.json` are not.

To go back to an older build, quit Verdict and put the copy back as `peers.json`; contacts added since are not in it.

`Load` first checks an existing data folder as `KeyStore` does (a link, not a folder or another owner is refused; a
wider folder is narrowed to `0700`); `Save` checks it the same way and creates a missing one. `Save` takes the identity
lock, writes a temp file with a random name owner-only (`0600` on Unix, from creation) and moves it over `peers.json`
(see "Two apps, one folder", also for `Change` and `LoadIfChanged`). A save that would be over 1 MiB is refused with
"The peer file is not valid.", and the old file stays. `Load(own)` gives an empty book when there is no file, reads each
card through `PeerCard.Parse` and `PeerBook.Add`, and refuses an empty file or one over 1 MiB, any other shape, a
version other than 1, 2 or 3, or a bad card with `IdentityException`. The peer book is the trust anchor (only its keys
can sign a message `Open` accepts), so `Load` reads `peers.json` through the same `OwnerOnlyFile.Read` as a key file,
with every check on the open handle: "The peer file is a link.", "The peer file is not a regular file." (a folder, a
FIFO or device), "The peer file is owned by another user." and "The peer file grants access to group or others." (macOS
and Linux), "The peer file is not valid." (the size), "The peer file could not be opened." and "The peer file could not
be checked."

### The folder check

`FolderCheck.Look(folder)` tells a program what a data folder is before it opens it. It only reads: no file or folder is
created, no mode changed and no lock taken, so it also answers while another program holds the folder, and it never
throws for what the folder holds. `PeerStore` without the switch and `RequestService` refuse by the same check. The
first matching row counts. "Signs" of earlier contacts are `peers.v1.json`, `peers.v2.json`, or a request in
`requests.json` that is not a draft or that names a decider or consulted person.

| Folder | `FolderState` |
|--------|---------------|
| a link, not a folder or another user's; `peers.json` unsafe, damaged or of a version other than 1, 2, 3 | `Unreadable` |
| `peers.json` of version 1 or 2 | `NeedsUpdate` |
| version 3, both keys | `Ready` |
| version 3, a key missing, no contact, no removed name, no signs (a first start that broke off) | `NewFolder` |
| version 3, a key missing, otherwise | `Unreadable` |
| no `peers.json`, and `requests.json` is needed for the answer but can't be read | `Unreadable` |
| no `peers.json`, signs | `ContactsMissing` |
| no `peers.json`, no signs, at least one key | `NeedsUpdate` |
| anything else, also a missing or empty folder | `NewFolder` |

- The keys are looked at before `peers.json`, so a first start running beside the check is not taken for an old Verdict.
- The check reads no key content, so a card with the instance's own key is found only when the folder is opened.
- On keys without a contacts file and without signs, Verdict writes the empty file at its start. With signs it starts as
  before but writes none, and the folder stays `ContactsMissing` until the file is put back or a contact is added.
- The fixed texts are "Verdict needs an update." (`PeerStore.NeedsUpdate`), "The contacts file is missing."
  (`PeerStore.ContactsMissing`) and "A key file is missing.", besides those of an unreadable file.

## Two apps, one folder

Verdict and Context can run at the same time on one data folder, with one identity and one peer book (job 745) and,
since job 1159, one set of requests, unsent messages and settings. The rules below keep them from damaging each
other's files. They cover `signing.key`, `sealing.key`, `peers.json`, `requests.json`, `outbox.json`, `settings.json`,
the one-time copies of older versions, `commit.json` and `invites.json`.

**The lock.** Every write of those files holds `identity.lock`, a file in the data folder (`IdentityLock`):

- macOS and Linux: an exclusive `flock` on the open file, taken without blocking. It works between processes and
  between two opens in one process, and the system ends it when the holder exits or crashes. Windows: the file is
  opened with no sharing, so a second open fails while the first is open.
- A try that finds the lock held is repeated every 20 ms until the wait limit has passed (10 s; the stores'
  internal constructors take another, zero meaning one try). Then the write fails with the `IdentityException`
  "The data folder is in use by another program." and has changed nothing.
- The lock file is empty, created owner-only (`0600`) with `CreateNew` and never deleted (deleting it would let
  two programs lock two different files). It is opened without following a link and checked on the open handle:
  "The lock file is a link.", "The lock file is not a regular file.", "The lock file is owned by another user."
  (macOS and Linux), "The lock file could not be opened." and "The lock file could not be checked." refuse the
  write. The folder itself was checked before (`OwnerOnlyFile.PrepareFolder`).
- Letting go unlocks first and closes then: a child process started at that moment holds a copy of the open file
  until its `exec`, and a close alone would keep the lock that long.
- Reading takes no lock. A reader sees the old file or the new one, never a half-written one, because every
  write is a move of a complete file.

**Temp names.** A write goes to `<file>.<32 lower-case hex digits>.tmp` (for example
`peers.json.0123456789abcdef0123456789abcdef.tmp`): 16 bytes from `RandomNumberGenerator`, so no other program can
know the name before; the file is created with `CreateNew` (an existing file or link makes the write fail) and
owner-only from its creation. It is then moved to its name and is gone after the write, also when the write fails.
A crash can leave one behind: each write, once it holds the lock, first deletes every file of that pattern for the
names above, and the `<file>.new` earlier versions used. No other file is deleted.

**The file is the truth.** A book in memory is a copy that another program may have outdated:

- `PeerStore.Change(own, change)` is how a running program edits the book: under the lock it reads `peers.json`
  as `Load` does, applies `change` to that book, writes it and returns it. So a peer the other app added a moment
  ago is kept. When `change` throws, nothing is written and the exception passes through. When the file is gone
  although this store has seen one, `Change` throws `IdentityException` "The peer file is gone." without calling
  `change` and writes no file (a new one would hold only the changed peer). `Save(book)` still
  replaces the whole file with the book given (the last writer wins); use it only for a book that was read under
  the caller's own control, such as in a test or a first setup.
- `PeerStore.LockForChange(wait)` and `PeerStore.Change(held, own, change)` (job 814) are `Change` in two steps:
  the first takes the identity lock (creating the folder 0700 if missing; zero wait means one try; "The data
  folder is in use by another program." when it stays held) and touches nothing the store has loaded or saved, so
  a caller can wait for it on another thread; the second is `Change` with that lock (`PeerStore.PeerLock`, which
  the caller disposes to release it). `Change(own, change)` is both with the store's own wait (`LockWait`).
- `PeerStore.LoadIfChanged(own)` returns null while the bytes of `peers.json` are the ones this store last loaded
  or wrote, and the newly loaded book otherwise. It compares the bytes, never size or time, so two changes within
  one clock tick are seen. A file that cannot be read safely throws exactly as `Load` does, every time, until it
  is valid again; a caller must never go on with its old book then. A file that is gone although this store has
  seen one throws `IdentityException` "The peer file is gone." the same way, on every call while it is missing;
  it is never read as an empty book.
- **A vanished `peers.json`** (job 746). "Seen a file" means: this store's last `Load`, `LoadIfChanged`, `Save` or
  `Change` that succeeded read or wrote a `peers.json`, whatever its number of peers. Every write moves a complete
  file into place, so no legitimate writer makes the file vanish; a file that is gone was deleted by accident or
  by another program, and treating it as an empty book would refuse (and so delete from the relay) every waiting
  message and let the next `Change` write a file with one peer. The desktop app shows a banner on every page
  while its `Receive` stops for this or for an unreadable file (job 819, [desktop.md](desktop.md), "Peer file
  banner"); it goes by itself after the next poll once the file can be read. There are two ways out: put the
  file back (with the bytes last seen `LoadIfChanged` returns null again, with other valid bytes it returns that book), or restart
  Verdict, which starts with an empty book as on a first start (`Load` on a folder without `peers.json`; the mail
  waiting then is refused as from unknown senders). A store that has seen no file is unchanged: `LoadIfChanged`
  returns null while there is none and `Change` creates it, and `Save(book)` writes the file also when it is gone.
  `Change` may still create the data folder (empty, 0700) before it refuses.
- `KeyStore.LoadOrCreate` creates missing keys under the lock and looks again once it holds it: of two programs
  that start on an empty folder at the same time, the second loads the keys the first wrote. Both return the
  identity on disk.

**Requests, outbox and settings** (job 1159). `RequestStore`, `FileOutboxStore` and `SettingsStore` follow the same
pattern: `LooksChanged` is the cheap check (size and write time, for the sync loop only), `LoadIfChanged` compares the
bytes, and a save needs the lock (`PeerStore.PeerLock`). `RequestService` makes every change in one way: take
`identity.lock`, read again each file whose bytes differ, apply the change to that, save. A file that is gone or not
valid while the program runs is neither overwritten nor created again.

**One step for two files.** A request and the messages it sends are saved together (`RequestCommit`):

1. `commit.json` is written: the new outbox items and the SHA-256 of the new `requests.json`.
2. `requests.json` is saved.
3. The items are added to `outbox.json`.
4. `commit.json` is deleted.

A program that ends in between leaves `commit.json`, and whoever takes the lock next finishes it: when `requests.json`
has that hash, the missing items are added; otherwise nothing of the change was saved and the journal is dropped. A
program whose save fails but goes on takes the change back itself.

**Two more locks** (`FolderLock`), each tried once and made like `identity.lock`, except that a lock file open to group
or others is refused: `relay.lock` is held by the one program that polls the relay, `intake.lock` by the one that takes
intake files. A program that does not get one skips that round.

**The order** is always `relay.lock` or `intake.lock`, then `identity.lock`, then the state lock in memory. Nothing
waits for `identity.lock` while it holds the state lock, and no HTTP call is made while `identity.lock` is held.

**Invites.** The code of an invite stays in the memory of the program that made it. `invites.json` (`InviteMarkers`)
lists each open invite with a random id and its expiry only, never the code or anything made from it. A program that
gets an `invite-reply` it cannot match leaves it on the relay while another listed invite is open, so the program that
made the invite can take it. Once the listed invites have expired, such a reply is refused and deleted as before. An
invite whose program crashed stays listed until it expires. The wait has a limit in every case: an entry open for longer
than 60 minutes from now is ignored, and while `invites.json` cannot be read a reply is left for 60 minutes at most,
counted from when the program first found it unreadable. Replies left on the relay count towards the 100 messages of one
fetch, so 100 made-up ones, sent while the program with the listed invite is gone, hold later mail back until the
invite expires. None is refused earlier: the real reply could be among them.

**Two builds, one folder.** The fingerprint covers both keys since job 748 ("Fingerprint"). A program on the folder
that is still an older build reads the flags this build writes as a mismatch and shows those peers Unverified, and
it writes signing-key-only fingerprints that this build loads as Unverified. So a flag can flip between the two
programs until both are updated; nothing else breaks, and no message is refused.

**Every program on the folder must be from job 1159 or later.** One from job 745 to 1158 takes the lock for the keys and
`peers.json` only and writes the other files from its own memory, so it drops what the other program saved there. A
Verdict from before job 745 takes no lock, writes `<file>.new` (which a newer program deletes as a leftover, so the older
one's save fails) and replaces the whole `peers.json` with the book it loaded at its start, which drops a peer the other
app added since. A `peers.json` of version 3 enforces this for programs started later ("Older builds"). Update Verdict
before Context shares its data folder: until Verdict has converted it, Context is refused.

The app (`RequestService`) uses `Change` for `AddPeer`, `MarkPeerVerified` and `RemovePeerVerification` (the mark
checks, inside the change, that the saved card still has the compared name and fingerprint, job 822) and `LoadIfChanged`
before each received message ([desktop.md](desktop.md)). Since job 814 it waits for the lock (`LockForChange`) outside
its state lock, off the UI thread for the pages' calls, and only then takes the state lock for `Change(held, …)`; a peer
change that times out says "The data folder is in use by another program.". A received `invite-reply` is taken under the
state lock, so it tries the lock once with no wait; while another program holds it the blob stays on the relay and the
next poll tries again. The wait itself (10 s) and the lock file are unchanged.

### Strong name

Context is strong-named, so the assemblies it references must be too (`CS8002` otherwise). `Directory.Build.props`
sets `SignAssembly`, `PublicSign` and `AssemblyOriginatorKeyFile` (`Verdict.snk`) for every project, the way
Context does with `Context.snk`:

- `Verdict.snk` (repo root, 288 bytes) is a **public key blob only**: a 2048-bit RSA public key. There is no
  private key. The key pair was made once in memory (`openssl genrsa 2048` piped into
  `openssl rsa -noout -modulus`); only the modulus was written, in the blob format, and the private half was
  never stored and is gone. Nobody can full-sign with it, and nothing needs to: a public-signed assembly carries
  the key and its token, which is all the compiler asks for. .NET does not verify strong names when it loads an
  assembly, so the name is an identity, not a protection.
- `VerdictPublicKey` in `Directory.Build.props` is the hex text of that file. Every `InternalsVisibleTo` names its
  friend with `Key="$(VerdictPublicKey)"`; a friend without the key no longer compiles.
- `Verdict.Core`, `Verdict.Identity`, `Verdict.Outputs`, `Verdict.Native`, `Verdict.DecisionUi` and
  `Verdict.Requests` build without `CS8002` (BouncyCastle is strong-named).
  Only `Verdict.Desktop` turns the warning off, for `Photino.Blazor` and `Photino.NET`, which have no strong name.
- `StrongNameTests` check the token of the six libraries, the file's size and kind, and the friends' keys.

## Envelope (one message, one recipient)

`new Envelope(curve)`; `Seal(sender, recipient, kind, payload, random)` gives a blob; `Open(recipient, peerBook,
blob)` gives an `OpenedMessage` (`Sender` from the book, `Kind`, `Payload`). Only `Envelope` creates an
`OpenedMessage`, so holding one means every check below passed. `kind` is 1 to 32 characters of `a-z`, `0-9`, `-`.

`OpenUnknown(recipient, blob)` (job 749) makes every check of `Open` except the peer-book lookup, with the same
texts: the signature is checked under the signing key the blob itself names. It gives an `UnknownSenderMessage`
(`SenderKey`, `Kind`, `Payload`), which only `Envelope` creates and which says nothing about who the sender is:
only that the holder of `SenderKey` signed this kind and payload for this recipient. The desktop app uses it for
one thing, the `invite-reply` of a sender it does not know yet ([desktop.md](desktop.md), "Inbound rules"); the
payload's proof decides there, not the signature.

Blob bytes:

| Bytes | Content |
|-------|---------|
| 1 | version `0x01` |
| 32 | ephemeral X25519 public key (new for every message) |
| 12 | AES-GCM nonce (new for every message) |
| n | ciphertext of the signed message |
| 16 | AES-GCM tag |

- Key: HKDF-SHA256 of the X25519 shared secret (ephemeral private key with the recipient's sealing key), salt =
  ephemeral public key followed by the recipient's sealing key, info `verdict-seal-v1`, 32 bytes (AES-256-GCM).
  The associated data is the 45-byte header (version, ephemeral key, nonce).
- Signed message (the plaintext): `0x01`, sender signing key (32), recipient signing key (32), kind length (1),
  kind (ASCII), payload length (4, big endian), payload, Ed25519 signature (64). The signature covers the ASCII
  text `verdict-sign-v1\n` followed by every byte before the signature, so it binds the version, kind, both
  signing keys and the payload. The prefix keeps it apart from relay request signatures (`verdict-relay-v1\n…`).
- A sealed blob is at most 65536 bytes (the relay's limit); a larger payload throws.

`Open` refuses with `IdentityException` (fixed messages, no key bytes or peer text):

| Check | Message |
|-------|---------|
| shorter than header plus tag (61 bytes) | The message is shorter than its header. |
| version byte not `0x01` | The message has an unknown version. |
| over 65536 bytes | The message is too large. |
| all-zero X25519 shared secret (low-order key) | The shared secret is all zero. |
| tag does not verify (wrong recipient, any changed byte) | The message could not be opened. |
| bad inner layout | The message is malformed. |
| recipient signing key is not the own one (forwarding) | The message is addressed to another instance. |
| sender signing key not in the peer book | The message is signed by an unknown key. |
| signature does not verify under that key | The message signature does not match the sender's key. |

## Signed verdicts

A verdict travels as kind `verdict` with the UTF-8 JSON payload `SignedVerdicts.Payload(requestId, round, optionId,
reason)`:

```json
{"requestId":"request-1","round":1,"optionId":"b","reason":"cheaper"}
```

`round` (an integer, 1 or more) is the round the decider answered, so a delayed or replayed verdict of an earlier
round cannot decide a reopened request: `Apply` throws `DecisionException` "The verdict is for another round." when
it is not the request's current round, and `RoundOf` reads it before applying.

`reason` may be `null`. The payload names no decider. `SignedVerdicts.Apply(request, opened)` gives the verdict on
`request` as `ParticipantId.FromSigningKey(opened.Sender.SigningKey)`, so a verdict counts only when a named
decider's key signed it (deciders are named by that id). It throws `IdentityException` for another kind or a
payload that is not exactly these four properties (no duplicates, strings, `round` an integer of 1 or more,
`reason` string or null), and
`DecisionException` for another request id ("The verdict is for another request.") or any refusal of
`GiveVerdict` (for example "Only a decider can give a verdict."). Nothing changes when it throws.

The distinct `Open` messages ("addressed to another instance", "unknown key", "mismatched key") tell whoever reads
them whether a signing key is in the peer book. Anyone who knows the sealing key can make such a blob, so the desktop
app only counts these texts locally (Settings shows the last one) and never sends anything back to the sender.

`SignedVerdicts.RequestIdOf` reads a verdict's request id before it is applied, and `OptionIdOf` its option id (job
729), so the asker can tell an identical repeat from a changed verdict; both throw `IdentityException` as `Apply`
does for another kind or a bad payload. The request,
comment and update payloads, and the replay rules across messages (known request ids, comment ids, update
revisions), are in [messages.md](messages.md) and [desktop.md](desktop.md).
