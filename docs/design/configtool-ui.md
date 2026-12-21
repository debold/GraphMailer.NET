# Config Tool UI – design rules

Binding reference for the Config Tool redesign (decided December 2026). Every page, dialog and
message follows these rules. The before/after comparison of every view is rendered by
`tools/UiSnapshots` (workflow `ui-snapshots.yml`).

**Target:** the overall layout of the WinUI 3 Gallery / Windows 11 Settings, built with the
built-in WPF Fluent theme. **Oldest OS:** Windows Server 2019, so no Mica, no Segoe Fluent Icons
font, no acrylic. Surfaces are opaque, and icons are vector geometry.

## Principles

1. One look everywhere. No inline colours, font sizes, paddings or margins in views. Everything
   comes from `Themes/Tokens.xaml`, a Fluent key, or a component in `Themes/Components.xaml`.
2. Use a standard WPF/Fluent control first. Define our own component only if none fits, make it
   reusable, and document it here.
3. Short text on the page. Explanations go into TeachingTips.
4. Follow Microsoft's measurements ([Content basics](https://learn.microsoft.com/windows/apps/design/basics/content-basics),
   [App silhouettes](https://learn.microsoft.com/windows/apps/design/basics/app-silhouette),
   [Title bar](https://learn.microsoft.com/windows/apps/design/basics/titlebar-design),
   [App settings](https://learn.microsoft.com/windows/apps/design/app-settings/guidelines-for-app-settings)).

## Foundation

| Topic | Rule |
| --- | --- |
| Theme | `Fluent.Light.xaml` merged first in `App.xaml`, then Tokens, Icons, Components, Controls, Legacy |
| Density | Variant C "light, compact" |
| Type ramp | Fluent styles: Caption 12, Body 14, BodyStrong 14 semibold, Subtitle 20, Title 28 |
| Spacing | 4-px grid. 8 between buttons and between control and header. 12 between control and label and between content blocks. 16 surface padding |
| Corners | 4 controls, 8 cards, dialogs and flyouts |
| Colours | Only Fluent system brushes, no own colour values (single exception: `Brand.LogoBrush` for the MD>_ logo). Surfaces `SolidBackgroundFillColorBase` (window), `LayerFillColorDefault` (content layer), `CardBackgroundFillColorDefault` + `CardStrokeColorDefault` (cards); status via `SystemFillColor{Success,Caution,Critical,Attention,SolidNeutral}Brush` and their `…BackgroundBrush` |
| Icons | Fluent UI System Icons (MIT) as `Geometry` in `Themes/Icons.xaml`, drawn with `IconPath` |

## Window

Modelled on the WinUI Gallery:

- **Title bar** (32 px, 48 px with search): blends with the window (`WindowChrome`). From left to
  right: back button, hamburger (collapses the navigation), app icon 16 px, app name in Caption.
  The settings search is centered. Caption buttons are drawn by the system.
- **Navigation pane** on the base layer: hierarchical, groups can be expanded and collapsed, and
  the pane can be collapsed to icons. The selection indicator is a 3 × 16 px accent bar.
  **About** sits at the bottom. The service status is shown at the bottom of the pane.
- **Content layer**: its own surface with an 8-px rounded top-left corner, above the base layer.
- **Save bar**: appears at the bottom of the content layer only while there are unsaved changes.
  It holds "Unsaved changes", "Restart required" (if any), Discard and Save. This is the only
  deviation from Windows Settings, which applies changes instantly; the service needs an
  explicit save and restart.

## Page layout (every page and sub-page)

1. **Title** (Title 28) with an (i) icon right of it that opens the page's help (also F1).
2. **Intro**: one or two short sentences (Body, secondary).
3. **Groups** as needed, each with a section header (BodyStrong), 12 px apart.
4. Content width is limited to about 1000–1100 px; the page scrolls.

### Smallest window (960 × 680)

Every page, list and dialog has to work at 960 × 680, where the content is only
about 670 px wide. The window itself may get as low as 960 × 480 (1366 × 768 at 125 %, Full HD
at 200 %): pages scroll, the save bar and dialog buttons stay visible. Check it with the `UI snapshots` workflow (input `size` = `960x680`; the
baseline renders at the same size).
- **SettingsCard**: when the control does not fit next to the header (header keeps 200 px), it
  moves under the description (`IsWrapped`, like the Toolkit card).
- **Tile rows** (`c:TileGrid`, styles `TileGrid.Kpi` / `TileGrid.State`): break into balanced rows
  (5 → 3 + 2, 4 → 2 + 2) before a tile gets narrower than its longest value.
- **Lists**: every stretching column has a `MinWidth` (100 unless the page needs more); columns
  that matter less hide below a grid width (`h:DataGridFit.HideBelow` on the column,
  `h:DataGridFit.IsEnabled` on the grid). Fixed columns plus the minimums must fit in ~665 px.
- **Command bars** hold their buttons in a `WrapPanel`: what does not fit moves to a second row.
- **Search fields** show just "Search" when the full placeholder does not fit
  (`h:Placeholder.ShortText`).
- **Dialogs**: `CardWidth`/`CardHeight` are the preferred size; the card never grows beyond the
  owner minus its margin, and its content scrolls or lays itself out smaller.

### Sub-pages vs. tabs

- **Sub-page in the navigation**: its own settings topic that one opens on purpose, and that may
  have its own help page or recommendations. Example: Mail reception → SMTP users.
- **Tabs inside a page**: different views of the *same* data or object. Examples: Metrics views,
  Rule tester, message details. Tabs are slim with icon and text and have no close button.

Navigation (round 10): Status and Recommendations at the top, then five groups, About at the
bottom. Each group is one stage of the mail flow:

| Group | Sub-pages |
|---|---|
| Mail reception | Listeners, Certificate, SMTP users, IP Filtering |
| Senders and content | Sender lists, Recipient lists, Sender validation, Malware Scan, Message Rules |
| Delivery | Graph API, Sender routing, Mail Queue |
| Operations | Monitoring, Notifications, Backup & Restore |
| Activity | Messages, Logs, Metrics |

The help (docs/help, `build-help.ps1` SiteMap) uses the same groups, one help page per sub-page
(Sender lists and Recipient lists share one). A closed group shows the summed recommendation
count of its pages and a red dot when a child has a critical marker (`UpdateNavGroupBadges`).
The page header of a sub-page is a breadcrumb like the WinUI BreadcrumbBar in Windows Settings:
group name in the secondary colour, chevron, page title (`Text.PageHeading.Parent`,
`PageHeading.Separator`). The group part is not a link, because a group has no page of its own.
Metrics keeps its tabs.

How a group is built (`Controls/NavGroupItem`): the group entry opens and closes its sub-pages
(chevron right) and carries the badges of all its sub-pages. Sub-page entries use
`NavItem.Child` (indented, own icon). While the group is closed, or the pane is collapsed to
icons, the group entry shows the selection bar of its open sub-page. Opening a sub-page opens its
group. The sub-pages of one area may share one page class that shows one section at a time
(`AccessControlPage.Show(AccessSection)`), because loading and saving work on the whole area.

## Components

| Component | Use | Notes |
| --- | --- | --- |
| **SettingsCard** | One setting: icon, header, one-line description, control right-aligned (toggle, combo, button) | Whole card clickable for navigation entries |
| **SettingsExpander** | Setting with sub-options | Header row carries the main control; at most one nesting level |
| **InfoBar** | Feedback: Informational, Success, Warning, Error | Icon, bold title, text, optional action button, close X. Replaces all free status texts and the old Info/Warn/Ok boxes |
| **InfoBadge** | Counts and markers | Attention, Informational, Success, Critical as dot, number or icon. Right of the nav entry; at the icon's top-right when the pane is collapsed |
| **ContentDialog** | Every message and edit dialog | Shown inside the main window over a grey overlay, card with radius 8 and shadow, title (Subtitle), text, grey footer with equal-width buttons, primary in accent. Replaces `MessageBox` (`AppMessage`) |
| **TeachingTip** | Explanations | Popup with arrow to the (i) icon, title, text, close X. Holds the long explanations that used to be on the page |
| **CommandBar** | Lists and views with several actions | Icon + label buttons; "…" overflow with keyboard shortcuts. Replaces per-row edit/delete buttons |
| **MenuFlyout** | Every context menu and the "…" menu | Icons, separators, submenus, toggle items, shortcuts. Same commands as in the CommandBar |
| **NumberBox** | Every numeric field | Spin buttons, arrow keys and mouse wheel, Min/Max, optional unit. Replaces `NumericField` |
| **PasswordBox** | Every secret | `c:PasswordField`: bullet mask, placeholder, eye toggle (open/closed) at the right inside the field; never a bare PasswordBox |
| **Search box** | Messages, Logs, sender directory, title bar | Magnifier, clear X, placeholder; suggestions where data exists (mailboxes from the sender-directory snapshot) |
| **Placeholder text** | Every empty free-text field | `h:Placeholder.Text` (TextBox and PasswordBox); a real example where the format matters (`192.168.1.20 or 10.0.0.0/24`, `user@contoso.com or @contoso.com`); number fields need none |

Badge mapping: recommendations = Attention (high severity) or Informational. Graph "Required" and
an undecryptable secret = Critical. Update available = Success.

Lists (`Card.List`, table variant C, Marc 2026-12-12): a card with a command bar on top
(`CommandBar` border with `c:AppBarButton`) and a compact table below (`DataGrid.InCard`,
`SelectionMode=Extended`).
- First column: check boxes (`List.SelectCell`, header `List.SelectHeader` selects all/none).
- Edit (`RequiresSingleSelection`) needs exactly one selected row; Remove, Enable and Disable act
  on all selected rows (`Helpers/ListSelection.Targets`). Double-click edits a row.
- Lists with an on/off state get Enable/Disable in the command bar after a `CommandBar.Separator`.
- Last column: row actions (`List.RowAction`, Edit/Remove) that appear only while the pointer is
  over the row. Its header uses `List.RowActionHeaderCell` (no separator), so it does not read
  as an empty column.
- The columns always share the full width: at least one column stretches (`Width="*"` with a
  `MinWidth`), and a column that is empty for every row (SMTP users: "Password unreadable") is
  collapsed until a row needs it.
- Repeating values (type, encryption, sign-in, "Any address") are pills (`StatusBadge.Cell`).
  Only deviations are coloured; normal values stay Neutral.
A section header and a one-line description (`Text.SectionDescription`) sit above the card.
Allow-lists show an Informational InfoBar once they have an entry ("only these … may …").

Other shared pieces: `NumberBox` style (TextBox + spin buttons, `NumericField.StepUp/StepDown`,
arrow keys, wheel while focused), `SettingsExpander` (Expander style; header like a SettingsCard,
nested rows use `SettingsCard.Nested`), `c:InfoTip` ((i) toggle with a popup card; the TeachingTip
stand-in), `Nav.Separator` (line above About), `Logo.MD` (the author's MD>_ logo in its original navy,
`Brand.LogoBrush` in Tokens.xaml, the only own colour; `Nav.Brand` at the very bottom of the pane, hidden when collapsed).

Status messages: a problem card has a short headline (under ~45 characters) and the compact
detail plus the fix as its description; the "checks passed" list groups rows by area with aligned
name/value columns, values trimmed to one line (`Helpers/HealthSummary`).

Dialogs (`c:ContentDialogWindow`): every message and edit dialog derives from it. It stays a
modal window (ShowDialog, DialogResult, IsDefault/IsCancel), but borderless and transparent over
the owner's client area: smoke layer, centred card (`CardWidth`, optional fixed `CardHeight`),
title = `Window.Title`, content scrolls when too tall, footer = `UniformGrid` with style
`Dialog.Buttons` (equal widths, accent button `Dialog.PrimaryButton` first). Fields:
`Dialog.Field` stack with `Text.FieldLabel`, the control, `Text.FieldHint` / `Text.FieldError`;
on/off options as `Dialog.ToggleRow` (text left, switch right). Large tool windows (rule tester,
sender directory, Entra setup) stay real windows.

Nav groups: see the table above. A group is a `c:NavGroupItem` followed by a panel of `NavItem.Child` entries, listed in
`MainWindow.NavGroups`.

CommandBar placements: above every editable list (SMTP users, sender lists, IP lists,
listeners, sender routes), Message Rules (add, edit, duplicate, test, move), Messages and
Mail Queue (resend, open file, refresh), Logs (refresh, filter; "Add IP to list" also by
right-click).

### Settings pages (Settings-app layout)
Every settings page is built like the Windows Settings app, not by swapping controls in the old cards:
section header (BodyStrong) → `SettingsCard` per setting (icon, header, one short sentence, control right).
Groups of related settings, or a feature with sub-settings, are a `SettingsExpander` whose header is a
`SettingsCard` with style `SettingsCard.Header` (its own toggle sits left of the chevron) and whose rows are
`SettingsCard.Nested` (no icon). Long explanations go into an `InfoTip` (`InfoTip.Inline`) or the help
page, never into the page text. Results and states are `InfoBar`s; validation text under a card uses
`Text.CardError` / `Text.CardError.Nested`.

- **Every row has a header and a short description**, nested rows included. No header-only rows.
- **Units belong in the header**, never as text right of the field: "Idle timeout (seconds)",
  "Number of backups to keep". There is no unit style any more.
- **Lists on settings pages** (allowed/blocked lists, recipients, third-party list) are a
  `SettingsExpander`: header card with icon, title, description and the entry count as a small
  bubble (`Badge.Count`, bound to `Items.Count` of the grid); the `Card.List.InExpander` with its
  CommandBar is the content. Only a page whose whole topic is one list (SMTP users, listeners,
  certificates) shows the list directly.

## Settings search

The title-bar search finds individual settings, not only pages, and suggests matches while
typing. Choosing one opens the page, scrolls to the setting and briefly highlights it (same
mechanism as the recommendation links). A central settings index (title, keywords, page, anchor)
backs it, and a unit test checks that every anchor exists.

- Index: `Helpers/SettingsIndex.cs`. One entry per page and per SettingsCard (header, description,
  page, sidebar entry, page type, `x:Name` of a control in the card). **Add an entry when you add
  a setting**; `SettingsIndexTests` fails if a sidebar entry or anchor does not exist.
- Ranking: title starts with the query, then all words in the title, then title + page, then
  description. Pages come before their settings. At most 8 suggestions.
- Flyout: `Card.Flyout` + `List.Suggestions` (title, page below; selected row has the accent
  bar), `Text.SuggestionsEmpty` for "No results found". Up/Down moves, Enter opens, Esc closes the
  flyout and then clears the box.
- Reveal: `Helpers/SettingReveal.cs` opens the expanders around the anchor, scrolls the card to
  the top (12 px gap) and tints it in the accent colour for about two seconds.

## About page

At the bottom of the navigation. It shows:

- the author card: MD>_ logo, one line and "Visit team-debold.de" (`Helpers/HomepageLink`; the
  link carries `utm_source=graphmailer&utm_medium=app&utm_campaign=configtool&utm_content=nav|about`
  because a desktop app sends no referrer)
- version and build
- software update (moved here from Status)
- links to repository, issues, changelog and help
- data and log folders
- third-party notices, including the Fluent UI System Icons (MIT)
- copyright and disclaimer

## Help pages

The HTML help (docs/help/assets/help.css, _template.html) follows the same look: light title
bar, navigation on the base layer with the accent selection pill, content on a raised layer,
tables and code as cards with 8 px corners, callouts styled like InfoBars. The email report
keeps its own palette.

## Order of work

1. Window, core components, pilot pages Status, Access Control (with sub-pages) and About.
2. Remaining pages in batches of two or three, each checked in the comparison gallery.
3. Polish: texts, empty and error states. Done: `Themes/Legacy.xaml` is deleted.

## Keyboard and screen readers

- **Names**: `Helpers/AccessibleNames` gives inputs, toggles and icon buttons their UI Automation
  name automatically (card header, else the label before the field, else the placeholder; icon
  buttons: label or tooltip). Set `AutomationProperties.Name` yourself only where none of that
  fits; a value set in XAML always wins.
- **Clickable things are controls**: a badge or text that opens something is a `Button` with
  style `Button.Bare` and a `Click` handler, never a `Border`/`TextBlock` with a mouse event.
- **Tab order** in the window: search, navigation (one stop; arrow keys, Home/End, Enter), page
  header, page, save bar. F6 / Shift+F6 jump between these regions. Dialogs: fields first, then
  OK/Cancel; the first field has focus when the dialog opens.
- **Lists** (`DataGrid`) are one Tab stop. Inside: arrows move, Space selects, Enter runs the
  list's "Edit" button and Delete its "Remove" button (`Helpers/ListKeyboard`, found through
  `AppBarButton.SelectionTarget`).
- **Shortcuts**: Ctrl+S save, Ctrl+F settings search, Alt+Left back, F5 the page's "Refresh".
- **Announcements**: InfoBars, field errors (`Text.FieldError`) and the save bar's state carry
  `AutomationProperties.LiveSetting`; Narrator reads them when they appear.
- **High contrast**: Windows contrast themes replace the Fluent colours. Anything with its own
  fill (badges, logo) needs a `SystemParameters.HighContrast` trigger that switches to
  `SystemColors` (Highlight/HighlightText, WindowText). Check with the `A11y audit` workflow
  (started by hand; it also records every control's screen reader name and the Tab order).
- **Contrast**: text at least 4.5:1, so secondary text uses `TextFillColorSecondaryBrush`, not
  tertiary; no text below 11 px.
- **DPI**: the manifest declares PerMonitorV2, so the window stays sharp when moved between
  screens with different scaling.

`tests/GraphMailer.Tests.Unit/ConfigTool/AccessibilityLintTests.cs` fails when a view puts a
mouse click handler on an element that cannot take keyboard focus, when field errors lose their
`LiveSetting`, or when the automatic names are no longer registered.

## Style lint

`tests/GraphMailer.Tests.Unit/ConfigTool/StyleLintTests.cs` fails when
- a view or `MainWindow.xaml` sets Foreground, Background, BorderBrush, Fill, Stroke, a font
  property, CornerRadius, BorderThickness, Padding or Opacity to a literal value (placing with
  Margin, Width, Height and Grid stays allowed; `WindowChrome` is exempt);
- code uses `Color.FromRgb`, an all-literal `Color.FromArgb`, a `"#RRGGBB"` string, a named
  `Brushes.*`/`Colors.*` other than Transparent, or `FontSize = <number>`. Use
  `SetResourceReference` / `TryFindResource` with a Fluent key instead (charts: see MetricsPage).

Known exceptions to the rules, on purpose:
- NumberBoxes have no placeholder: they always hold a value.
- Read-only lists (Logs, Metrics tables, sender directory, "Blocked right now") have no select
  column: there is nothing to act on.
- Topic lists (SMTP users, sender/recipient allow-lists, listeners, certificates, message rules)
  are not collapsible: the page is about the list.

## Data views (Messages, Logs)

- Page = `Grid Style=DataView.Root` with two columns: the list card (`Card.DataView`) and a
  details pane (`Card.DetailsPane`, 440 px) that shows only while one row is selected. In a
  narrow window the pane shrinks to 320 px and the list drops more columns (Messages: `FitLayout`).
- The list card starts with a `CommandBar`: filters as `ComboBox.InCommandBar` on the left,
  then the `c:SearchField` (takes the free width), commands (`c:AppBarButton`) and the
  count (`Text.CommandBarInfo`) on the right. The count gives way first when the bar is too narrow. "Load more" below the list uses `Button.ListFooter`.
- Lists use `DataGrid.DataView` (virtualised, one line per row with `DataGrid.TextCell.NoWrap`).
  Status/level is a `StatusBadge.Cell`; only what needs a look is coloured (sent and info stay neutral).
- While the details pane is open, the list hides the columns the pane repeats, so it stays readable.
- Details pane: title row (`Text.PaneTitle`, status badge, `Button.PaneClose`), a command bar
  with the row's commands, then an `InfoBar` summary, `Text.SectionHeader` sections and a
  `Text.FactLabel` / `Text.FactValue` raster. Timelines use the `Timeline.*` styles.

| Component | Use |
|---|---|
| Search field | `c:SearchField`: magnifier, clear button while it has text, Esc clears. One per list. |
