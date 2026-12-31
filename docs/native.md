# Native file calls (Verdict.Native)

.NET has no link-refusing, non-blocking open, no file type or owner's uid on an open handle and no `flock`, so
Verdict calls the operating system directly. Those calls have one copy, in `src/Verdict.Native/` (namespace
`Verdict.Native`), which `Verdict.Identity` (`NativeFile`, see [identity.md](identity.md)) and `Verdict.Outputs`
(`RegularFile`, see [outputs.md](outputs.md)) reference. A fix to a flag or an offset lands in both at once.

## The project

- No `PackageReference`, `ProjectReference` or `FrameworkReference`; framework assemblies only. It is the one
  project with `AllowUnsafeBlocks` (`LibraryImport` passes the `fstat` buffer as a pointer).
- Every type is `internal`. `InternalsVisibleTo` names Verdict.Identity, Verdict.Outputs, Verdict.Core.Tests and
  Verdict.Desktop.Tests, each with `Key="$(VerdictPublicKey)"`. It is public-signed like the other libraries and
  builds without `CS8002` (identity.md, "Strong name").
- Verdict.Core still references nothing and touches no files.
- It is published as the package `Verdict.Native`, because the package `Verdict.Identity` needs it at run time
  ([requests.md](requests.md)). It has no public types, so no app references it itself.

## What it holds

- `NativePlatform`: the Unix flavour (`IsMacOS`, `IsLinux`, `Architecture`); `NativePlatform.Current` in the app,
  tests pass one it does not know. `NativeFile` and `RegularFile` both choose their flags and layout by it.
- `LibC`: the C library imports (`open`, `fstat`, `fstat$INODE64` on macOS x64, `__fxstat` on glibc before 2.33,
  `flock`, `geteuid`) and the one `SetDllImportResolver` of the assembly, which loads `libc.so.6` on Linux (glibc's
  `libc.so` is a linker script). `LibC.FileStat` holds the handle with `DangerousAddRef`/`DangerousRelease` for the
  call and throws `IOException` "stat failed" when it fails.
- `UnixFile`:
  - `OpenFlags(platform, noFollow)`: `O_RDONLY | O_NONBLOCK | O_NOCTTY | O_CLOEXEC`, plus `O_NOFOLLOW` when asked.
    `O_NOFOLLOW` is `0x100` on macOS, `0x20000` on Linux x64 and `0x8000` on Linux arm64. Any other flavour
    throws `PlatformNotSupportedException` before any native call.
  - `TryOpen(path, platform, noFollow, out error)`: the open, with the errno sorted into `NoSuchFile` (`ENOENT`),
    `LinkLoop` (`ELOOP`: 62 on macOS, 40 on Linux) and `Other`. The callers map these to their own fixed exception
    texts.
  - `Stat(handle, platform, readMode)`: the type (regular, folder, link, other from the `st_mode` type bits), owner
    and size of an open handle. The `struct stat` layouts (offsets of `st_mode`, `st_uid`, `st_size`): macOS
    `(4, 16, 96)` with a 16-bit `st_mode`, Linux x64 `(24, 28, 48)`, Linux arm64 `(16, 24, 48)`; any other throws
    `PlatformNotSupportedException` before any native call.
  - `TryLock` and `Unlock`: `flock` with `LOCK_EX | LOCK_NB` and `LOCK_UN` (see identity.md for why the lock is
    let go before the close). `EffectiveUser`: `geteuid`.
- `WindowsFile`: the kernel32 imports (`CreateFileW`, `GetFileInformationByHandle`, `GetFileType`),
  `BY_HANDLE_FILE_INFORMATION` (`WindowsFileInformation`), the shared access, creation, flag and attribute
  constants, and `WindowsLongPath` (the `\\?\` and `\\?\UNC\` form that `CreateFileW` takes at any length).

## The layout guard and its retry

Every `Stat` checks its offsets: the permission bits of `fstat`'s `st_mode` must equal what `readMode` (.NET's
`File.GetUnixFileMode(handle)` in the app; tests pass a fake that changes the mode at that point) reads from the same
handle. The two reads happen at two moments, so a mismatch counts only when the mode did not change in between: on a
mismatch `Stat` calls `fstat` again (into a named local, never inside an `if` condition), and when that mode differs
from the first one it makes the whole check again, at most 3 times in all (`UnixFile.StatTries`). A mismatch with an
unchanged second `fstat`, or one left after the third try, throws `IOException` "stat layout mismatch", so a wrong
layout is still refused. `NativeFile.Describe` (`NativeFile.DescribeTries` is `UnixFile.StatTries`) and, since job
848, `RegularFile.OpenRead` both use it; before that `OpenRead` failed at once when a mode changed between its two
reads.

Tests: `NativeProjectTests` (references, that the native calls and layouts appear in code lines only under
`src/Verdict.Native/`, the retry's named local, this doc's index line), `NativeFileDescribeTests` and the retry tests
in `RegularFileTests`, `StrongNameTests`.
