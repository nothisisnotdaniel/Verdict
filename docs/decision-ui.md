# Decision screen (Verdict.DecisionUi)

`src/Verdict.DecisionUi/` is a Razor class library with the screen for deciding on a question: the question, the
options as cards with pros and cons, Add option, an optional reason and the decide button. Verdict's request page uses
it as a project, other apps (Context) as the NuGet package `Verdict.DecisionUi`, so both show the same screen.

The library has no text, no state and no app logic of its own, and no Photino, relay or identity code. It references
`Microsoft.AspNetCore.Components.Web` 9.0.1, the version Photino.Blazor 4.0.13 brings, and `Verdict.Core`, where
`SafeText` is; nothing else.

## Use

```razor
@using Verdict.DecisionUi

<DecisionScreen Question="@question" Options="@options" Texts="@texts"
                @bind-ChosenId="chosenId" @bind-Reason="reason"
                @bind-AddOptionOpen="addOpen" @bind-AddOptionDraft="draft"
                OnSendOption="SendOption" OnDecide="Decide">
    <DecideActions><button class="btn" @onclick="Skip">No longer needed</button></DecideActions>
</DecisionScreen>
```

Link the stylesheet in the host's `index.html`, before the host's own:

```html
<link rel="stylesheet" href="_content/Verdict.DecisionUi/decision.css" />
```

The host owns the state: a click only calls back, and the screen shows what the host then passes. After
`OnSendOption` the host closes the form (`AddOptionOpen` false) and empties the draft, or sets `AddOptionMessage`.

## DecisionScreen

| Parameter | Meaning |
|-----------|---------|
| `Question` | the question |
| `Options` | the cards: `ScreenOption` with `Id`, `Title`, `Pros`, `Cons`, `Recommended`, `Chosen` (the decided one; shown only when the cards are not selectable) |
| `Texts` | every fixed text (`DecisionTexts`, all required); `ChooseOption` has `{0}` for the option's title |
| `Selectable` | true (the default): each card has a radio; false: the cards only show |
| `CanChoose` | true by default; false disables the radios, not the decide box |
| `ChosenId`, `ChosenIdChanged` | the chosen option's id |
| `ShowAddOption` | true by default; false leaves Add option out, for a host without `OnSendOption` |
| `AddOptionOpen`, `AddOptionOpenChanged` | whether the form shows instead of the button; true from the button, false from Cancel |
| `AddOptionDraft`, `AddOptionDraftChanged` | what is typed (`NewOption`: `Title`, `Pros` and `Cons` with one per line, `Reason`) |
| `OnSendOption` | Send, with the `NewOption` as typed |
| `AddOptionMessage` | why the option was not sent |
| `ShowDecide` | true by default; false leaves the whole decide box out |
| `ShowReason` | true by default; false leaves the reason field out |
| `Reason`, `ReasonChanged` | the reason as typed |
| `ReasonTyped` | the text in the reason field at every key, before `ReasonChanged` |
| `OnDecide` | the decide button, with a `DecisionInput` (`OptionId`, null when none is chosen, and `Reason`) |
| `DecideHint` | a line above the reason |
| `DecideBlocked`, `BlockedNote` | true disables the reason and the decide button and shows the note; the cards follow `CanChoose` |
| `DecideMessage` | why the decision was not taken |

| Slot | Place |
|------|-------|
| `AboveQuestion` | first in the screen |
| `BesideQuestion` | in the question's row, after it |
| `BelowQuestion` | under that row |
| `BeforeOptions` | before the cards |
| `UnderOption` | under each card; gets its `ScreenOption` |
| `BeforeDecide` | between Add option and the decide box |
| `DecideActions` | the host's own buttons, after the decide button |

The host passes its own buttons in `DecideActions`. With `decision.css` they are always
in the decide button's row, directly after it, with and without the reason field. Pass the buttons without an element
around them, so that each is a direct child of `.verdict-controls`.

Opening the form puts the focus in its title field.

## DecideBox

The decide box alone; `DecisionScreen` uses it, and Verdict uses it again for "Decide as proposer", because both boxes
can be on one page. `Heading` with `Choice` (the chosen title) after it, `Hint`, `ShowReason`, `Reason`,
`ReasonChanged`, `ReasonTyped`, `ReasonLabel`, `DecideText`, `OnDecide`, `Blocked`, `BlockedNote`, `Message`,
`Actions` (buttons beside the decide button).

- `HeadingId`: the heading's id, which also names the section (`aria-labelledby`); null renders neither. Two boxes on
  one page need two ids.
- `HintTitle`: whether the hint has its text as `title` too.
- `SectionClass`, `HintClass`, `ReasonClass`, `ButtonClass`, `MessageClass`: the classes; the defaults are the
  decide box's of `DecisionScreen`.

## Text

The library cleans every text it is given (question, titles, pros, cons, texts, notes and messages) with `SafeText`
of Verdict.Core ([desktop.md](https://github.com/nothisisnotdaniel/Verdict/blob/develop/docs/desktop.md), "Peer text"),
and Razor encodes it, so a host passes peer text as it is. Ids go back to the host unchanged. What a host puts into a
slot is the host's to clean.

## Colours and stylesheet

`decision.css` loads nothing. Its rules are under `.decision-screen`, the class of the screen's root, and take every
colour, size and radius from a token (`--accent-primary`, `--bg-surface`, `--text-primary`, ...; the list is at the top
of the file). The light and dark defaults are in `:where(:root)`, so any `:root` rule of the host wins:

```css
:root { --accent-primary: #7c3aed; --accent-primary-hover: #6d28d9; }
```

A host that sets a colour sets it for both modes itself (`@media (prefers-color-scheme: dark)`).

- A `DecideBox` outside a `DecisionScreen` needs an ancestor with the class `decision-screen` to get the styles.
- The host supplies the page's font, background, `color-scheme` and any general focus ring.
- The host's own global rules for the same class names (`.btn`, `.input`, `.error`, ...) still reach into the screen.
- The text fields' width expects the browser's `content-box` sizing; a host with a global `border-box` rule sets
  `.decision-screen .input, .decision-screen .textarea { width: 100%; }`.

Verdict itself loads only its `app.css`. `DecisionCssTests` keeps the two files equal, apart from the one rule below:
every other rule of `decision.css` is the `app.css` rule of the same selector, in the same order, and none is missing.
Change both together.

The one difference between the two stylesheets is a rule that only `decision.css` has, directly after the
`.verdict-controls` rule: `.decision-screen .verdict-controls { grid-auto-flow: column; }`. It keeps the host's buttons
in the decide button's row; without it they wrap under the reason field. In Verdict, "Send again" still wraps there.

## Package

The feed is GitHub Packages: `https://nuget.pkg.github.com/nothisisnotdaniel/index.json`. A release publishes `X.Y.Z`,
and every push to `develop` that builds a prerelease publishes `X.Y.Z-develop.N`
([release.md](https://github.com/nothisisnotdaniel/Verdict/blob/develop/docs/release.md)).

The feed needs a token for every restore. The setup for a consumer:

1. Name the feed in the app's `nuget.config`, without a credential, and map the package and `Verdict.Core`, which it
   needs, to it:

   ```xml
   <packageSources>
     <clear />
     <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
     <add key="github" value="https://nuget.pkg.github.com/nothisisnotdaniel/index.json" />
   </packageSources>
   <packageSourceMapping>
     <packageSource key="nuget.org"><package pattern="*" /></packageSource>
     <packageSource key="github">
       <package pattern="Verdict.Core" />
       <package pattern="Verdict.DecisionUi" />
     </packageSource>
   </packageSourceMapping>
   ```

2. Create a classic personal access token with only the `read:packages` scope, and keep it outside every repository, in
   the environment variable `NuGetPackageSourceCredentials_github` with the value
   `Username=<github-user>;Password=<token>`. The end of the name is the source's key.
3. In the consumer's CI no stored secret is needed: the owner gives that repository read access in the package's
   settings ("Manage Actions access"), and the workflow has `permissions: packages: read` and passes the run's token in
   the same variable.

Never commit a token or a `nuget.config` that holds one. Verdict's own `nuget.config` names nuget.org only.

## Tests

`tests/Verdict.DecisionUi.Tests/` (bUnit): the screen in a small host (`Host.razor`) with marker texts, the stylesheet,
the library's sources and references, and the package. `PackageTests` copies the library and the four other published
ones ([requests.md](https://github.com/nothisisnotdaniel/Verdict/blob/develop/docs/requests.md)) to a temp folder, packs
them, and lets `tests/PackageHost` restore, build and show the screen, with that folder as the only feed and the
machine's packages folder as fallback, so it needs no network. `PackageHost` is a console app that knows the library
only as a package; it is not in `Verdict.slnx` and has no lock file, because it restores a new version on every run. The
release workflow runs it against the real feed.
