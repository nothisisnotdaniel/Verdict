# Themes

The desktop app's themes (job 728, backlog #52), modelled on Context's (`Context/docs/storage.md`, Custom themes and
Preset themes; `Context/docs/desktop-pages.md`, Appearance). Theme files are shared with Context: Verdict reads
Context's files, and Context reads Verdict's (dropping the Verdict-only keys, and reading a `verdict` base as System,
since Context does not know that base).

## Choices

`settings.json` version 3 stores the choice as `"appearance":{"theme":…}`
([desktop.md](desktop.md), data folder):

| Value | Theme |
|-------|-------|
| `verdict` | Verdict, the mockup palette in `wwwroot/app.css`, following the OS light/dark setting; the default |
| `system` | Context's Light and Dark sets, following the OS setting |
| `light`, `dark` | Context's Light or Dark set, whatever the OS says |
| `cream` | Context's Cream: the frame set (dark) on the sidebar, the card set (light) on the rest |
| `preset:dim-cream` | the one preset, Dim Cream: Context's `dim-cream.json`, byte for byte, embedded as `Themes/dim-cream.json` |
| `custom:<slug>` | the custom theme `themes/<slug>.json` |

No file, a version 1 or 2 file: `verdict`. An unknown value, a custom theme whose file is gone or refused, or a preset
the app does not ship resolves to System; Settings then shows System pressed, while `settings.json` keeps the stored
value (so the theme comes back when its file does). Clicking a theme whose file has gone shows "That theme no longer
exists." and saves nothing.

## Applying a theme

`VerdictApp.ThemeMaps` is null for Verdict, else `ThemeTokenMaps {light, dark}`, each `{root, sidebar}`: maps from a
token name to `#rrggbb` or `#rrggbbaa`. For a fixed-mode base (Light, Dark, Cream, a preset or custom theme on one)
light and dark are equal; `sidebar` is non-empty only for a Cream base. `App.razor` calls the JS function
`verdictTheme` (`ThemeScript`) on its first render and on every `ThemeChanged`; the theme editor calls it on every
colour change with the preview, and again with the saved theme on Cancel or when Settings is left while editing.

`verdictTheme` (in `wwwroot/verdict.js`) skips any entry whose name is not `--[a-z0-9-]+` or whose value is not
`#` and 6 or 8 lower-case hex digits, builds one constructed stylesheet (`:root{…}`, `aside.sidebar{…}`, the dark
copies inside `@media (prefers-color-scheme: dark)`) with `replaceSync` and adopts it after `app.css`; null removes
it. No `eval`, `innerHTML` or `style` attribute; `index.html` and its CSP are unchanged.

## File format

`themes/<slug>.json`, owner-only (the folder 0700 and the file 0600 on Unix, refused like every data file when it is
a link, of another owner or open to group or others):

```json
{
  "name": "Night",
  "base": "dark",
  "colours": { "text": "#1c1c1e", "accent": "#aa0000" }
}
```

- `base`: `system`, `light`, `dark`, `cream` or `verdict`; any other value reads as `system`.
- `colours`: only the keys that differ from the base. Unknown keys and values that are not `#rrggbb` are dropped.
- `cardColours`: read and written only for a `cream` base (Cream's card set; `colours` then holds the frame set).
- `name`: cleaned to one line with `SafeText.OneLine`; at most 60 characters; empty once cleaned refuses the file.

Limits: a file over 16 KiB is refused and never written; broken JSON, duplicate properties or a non-object refuse the
file. `ThemeStore.Read` never throws (it gives null). `List()` looks at no more than 1000 directory entries, never at
dot files or temp files (`.<slug>.json.new`), and gives at most 50 themes sorted by name ignoring case, then ordinal,
then slug. A slug is `[a-z0-9-]`, at most 40 characters, made from the name (`theme` when nothing is left); a taken
slug gets `-2`, `-3`, ... within 40 characters. Every write goes to `.<slug>.json.new` (created owner-only) and is
moved into place. Rename keeps the slug; Delete removes only the file.

## Keys and tokens

Context's 16 keys and Verdict's 8 extra keys set these `app.css` tokens (`ThemeTokens.Mapping`):

| Key | Label | Tokens |
|-----|-------|--------|
| `background` | Background | `--bg-window`, `--bg-surface`, `--bg-input` |
| `panel` | Panels and hover | `--bg-surface-subtle`, `--bg-surface-hover`, `--bg-nav-hover` |
| `frame` | Sidebar background | `--bg-sidebar` |
| `text` | Text | `--text-primary` |
| `sidebar-text` | Sidebar text | `--text-sidebar` |
| `todo-text` | To-do text (Context only) | none (read and kept for Context) |
| `grey` | Secondary text and strong borders | `--text-secondary`, `--text-muted`, `--border-strong`, `--conn-checking` |
| `line` | Lines and borders | `--border-subtle`, `--border-default` |
| `accent` | Focus glow | `--accent-ring` |
| `accent-strong` | Buttons, links and focus outline | `--accent-primary`, `--accent-primary-hover`, `--border-focus` |
| `on-accent` | Text on buttons | `--text-on-accent` |
| `selected-row` | Selected row | `--bg-nav-active`, `--accent-subtle` |
| `tag-bg` | Badge background | `--bg-badge` |
| `tag-text` | Badge text | `--text-badge` |
| `red` | Errors and relay offline | `--error-fg`, `--conn-offline` |
| `yellow` | No relay set | `--conn-missing` |
| `open`, `waiting`, `decided`, `undecided`, `escalated`, `reminder` (Verdict only) | Status: Open, Status: Waiting, Status: Decided, Status: Undecided, Status: Escalated, Status: Reminder | `--status-<kind>-fg`, `-bg`, `-border` |
| `pro`, `con` (Verdict only) | Pro arguments, Con arguments | `--pro-fg`, `--pro-bg` / `--con-fg`, `--con-bg` |

**Labels** (job 744). The Label column is the English text beside the key's colour input in the editor; it says what
the colour changes and is shown text only, so it never reaches a theme file. English and German come from
`Strings.resx` and `Strings.de.resx` (`Colour-<key>`, read by `AppearanceSection.ColourLabel`); a key without a
resource would show `Colour-<key>`, which `ThemeSettingsPageTests` refuses. The labels differ from Context's key
names on purpose; `todo-text` says "Context only" because Verdict maps it to no token.

A group label never repeats its group word (job 750). On a Cream base the frame set reads `Sidebar: <label>`, so its
two keys whose label names the sidebar have a text of their own, `SidebarColour-<key>` (`Texts.Find`, which gives
null and so the `Colour-<key>` label for the 22 keys without one):

| Key | English | German |
|-----|---------|--------|
| `frame` | `Sidebar: Bar background` | `Seitenleiste: Hintergrund der Leiste` |
| `sidebar-text` | `Sidebar: Navigation text` | `Seitenleiste: Navigationstext` |

`text` and `background` already read `Sidebar: Text` and `Sidebar: Background`, hence the words "Navigation" (the nav
items take `--text-sidebar`) and "Bar" (`--bg-sidebar` is the bar itself). The card set keeps `Cards: Sidebar
background` and `Cards: Sidebar text`, and every other base the unprefixed labels of the table above.

`accent` sets `--accent-ring` with the alpha of the Verdict ring of the same lightness (`2e` light, `40` dark).

**Derived colours.** A status, `pro` or `con` key sets the foreground; its background is 12% of the foreground over
the merged `background`, and a status border 40%. Without such a key the base's own status values stay. In Context's
sets `sidebar-text` and `todo-text` equal `text`; while a theme leaves them unset (or at that value) they follow
`text`, in the file and in the editor.

**Context's sets on Verdict.** System, Light, Dark and Cream map Context's values over the Verdict table of the same
lightness, keeping Verdict's status, pro/con, verified, connection and shadow colours.

## Contrast

`ThemeTokens.Pairs`, met by every built-in theme (in both modes where it follows the OS) and Dim Cream, checked by
`ThemeTokensTests` (WCAG 2 relative luminance); the editor lists every pair below its limit as a warning in the
app's language ("Warning: Low contrast (light): Text on Window 1.0:1 (needs 4.5:1).", German "Warnung: Geringer
Kontrast (hell): Text auf Fenster 1,0:1 (benötigt 4,5:1).", in `role="status"`), and Save still works:

- 4.5:1: `--text-primary`, `--text-secondary`, `--text-muted` on `--bg-window`, `--bg-surface`,
  `--bg-surface-subtle` and `--bg-sidebar`; `--text-sidebar` on `--bg-sidebar`; `--text-badge` on `--bg-badge`;
  each pill foreground on its background; pro and con; `--error-fg` and `--verified-fg` on `--bg-surface`;
  `--text-on-accent` on `--accent-primary`; `--accent-primary` on `--bg-surface`.
- 3:1: `--border-focus` on `--bg-surface`; `--border-strong` on `--bg-input`.

A warning is built by `ThemeTokens.Warnings(theme, maps, texts)` from resource strings only (`Strings.resx`,
`Strings.de.resx`): the sentence `ContrastWarning`, or `ContrastWarningAt` with a place (`ContrastLight`,
`ContrastDark` for a two-mode base, `ContrastSidebar` for a Cream base), the label of each token
(`ThemeTokens.Label(token, texts)`: `Token-<name>`, or for a status pill `TokenStatusText` / `TokenStatusPill` with
`TokenStatus-<key>`) and the two ratios in the culture's number format (`1,0:1` in German). A German label is the
editor's field for the token where one exists (`Text der Seitenleiste`, `Badge-Hintergrund`). The overloads without
`Texts` give the English texts; `--accent-primary-hover` has no English label and shows as its token name in
English, as before, and as `Akzentfarbe (Hover)` in German. The editor keeps the maps of its last preview and builds
the warnings on every render, so both languages list the same pairs in the same order.

Changes to the mockup palette (`app.css` and the Verdict table alike) so Verdict meets them:

| Token | Mode | Was | Now | Why |
|-------|------|-----|-----|-----|
| `--border-strong` | light | `#9ca3af` | `#8f95a0` | 2.54:1 on the input; now 3:1 |
| `--border-strong` | dark | `#4b505e` | `#5d616e` | 2.31:1 on the input; now 3:1 |
| `--text-muted` | light | `#6b7280` | `#6a717f` | 4.44:1 on the light sidebar `#f5f5f7`; now 4.50:1 |
| `--text-on-accent` | dark | `#ffffff` | `#141518` | white on the lighter accent below is under 4.5:1; dark text gives 4.91:1 |
| `--accent-primary` | dark | `#2563eb` | `#4d80ef` | 3.26:1 as link text on the dark surface; now 4.53:1 |

Opaque blends (job 741). The mockup gives these backgrounds and borders as translucent `rgba()`; the app stores each
as the opaque `#rrggbb` it has over its backing token, so every pair above is still computed on opaque colours
(`MockupParityTests` computes each blend again and allows 2 per channel):

| Token | Mode | Mockup | Over | Value |
|-------|------|--------|------|-------|
| `--bg-nav-active` | light | `rgba(0, 0, 0, 0.065)` | `--bg-sidebar` | `#e5e5e7` |
| `--bg-nav-hover` | light | `rgba(0, 0, 0, 0.035)` | `--bg-sidebar` | `#ececee` |
| `--bg-badge` | light | `rgba(0, 0, 0, 0.07)` | `--bg-sidebar` | `#e4e4e6` |
| `--bg-nav-active` | dark | `rgba(255, 255, 255, 0.09)` | `--bg-sidebar` | `#2f3033` |
| `--bg-nav-hover` | dark | `rgba(255, 255, 255, 0.045)` | `--bg-sidebar` | `#242529` |
| `--bg-badge` | dark | `rgba(255, 255, 255, 0.1)` | `--bg-sidebar` | `#313235` |
| `--status-open-bg` | dark | `rgba(37, 99, 235, 0.2)` | `--bg-surface` | `#1d2b4a` |
| `--status-open-border` | dark | `rgba(59, 130, 246, 0.35)` | `--bg-surface` | `#26406c` |
| `--status-waiting-bg` | dark | `rgba(217, 119, 6, 0.2)` | `--bg-surface` | `#412f1c` |
| `--status-waiting-border` | dark | `rgba(245, 158, 11, 0.35)` | `--bg-surface` | `#674a1a` |
| `--status-decided-bg` | dark | `rgba(5, 150, 105, 0.2)` | `--bg-surface` | `#173530` |
| `--status-decided-border` | dark | `rgba(16, 185, 129, 0.35)` | `--bg-surface` | `#175443` |
| `--status-escalated-bg` | dark | `rgba(220, 38, 38, 0.22)` | `--bg-surface` | `#451f23` |
| `--status-escalated-border` | dark | `rgba(239, 68, 68, 0.38)` | `--bg-surface` | `#6c2c2f` |
| `--status-reminder-bg` | dark | `rgba(124, 58, 237, 0.22)` | `--bg-surface` | `#30234f` |
| `--status-reminder-border` | dark | `rgba(139, 92, 246, 0.38)` | `--bg-surface` | `#463573` |
| `--pro-bg` | dark | `rgba(16, 185, 129, 0.14)` | `--bg-surface` | `#19332f` |
| `--con-bg` | dark | `rgba(245, 158, 11, 0.14)` | `--bg-surface` | `#3a2f1f` |

Only `--accent-ring` (the mockup's `rgba()` as 8-digit hex) and `--shadow-color` keep alpha; neither is in a pair.
A blend is fixed for its backing colour: the mockup's badge darkens with the active nav
row under it, the app's cannot, so the active row's badge uses `--border-default` ([desktop.md](desktop.md), "Look").
`--toggle-knob` (the knob of the Recommended switch, `#ffffff` in both modes, the mockup's literal) is a token only
because no rule may name a colour; no theme key sets it, so under every theme it is kept from Verdict.

New tokens, so a theme's `sidebar-text` and `tag-text` have somewhere to go: `--text-sidebar` (the nav items) and
`--text-badge` (nav badges and rule chips), both `#4b5563` light and `#a1a1aa` dark, the values those elements had.

## Settings: Appearance

The first section of Settings ([desktop.md](desktop.md), Pages): a group of `aria-pressed` buttons, labelled by the
heading, in the order Verdict, System, Light, Dark, Cream, Dim Cream, then the custom themes. A click saves at once
and shows `Theme: <name>.`; a failed save shows "The change could not be saved." and keeps the old choice. Each custom
theme has a row with Edit, Rename and Delete (Delete asks inline: "Delete the theme <name>? Its file is removed.");
presets have none. New theme… opens Start from (every theme, Verdict pressed first) and a name; a name that is not 1
to 60 characters shows "A theme name must be 1 to 60 characters.". The editor (`Theme: <name>`, `Based on <base>.`)
has one colour input per key, in a `role="group"` named by the editor heading (`aria-labelledby`), each labelled with
what it changes in the app's language ("Keys and tokens", Label). On a Cream base every key is shown twice, so the
frame set reads `Sidebar: <label>` (German `Seitenleiste: `) and the card set `Cards: <label>` (`Karten: `); no other
base has a prefix. A group label never repeats its group word, so the frame set reads `Sidebar: Bar background` and
`Sidebar: Navigation text` (`Seitenleiste: Hintergrund der Leiste`, `Seitenleiste: Navigationstext`) for `frame` and
`sidebar-text` ("Keys and tokens", Labels); field order, `data-key` values and the group are the same on every base.
The editor previews every change and lists contrast warnings in the app's language, naming tokens by their labels
(they follow a language change at once, "Contrast"); while it is open the theme buttons are disabled. Opening the
form, the editor, a rename or a delete confirm moves keyboard focus to its name
field, heading, rename field or Cancel. Save writes the file (nothing before Save) and chooses a new theme. Every
theme name goes through `SafeText.OneLine`, is Razor-encoded and is cut by CSS with the full text in `title`.
