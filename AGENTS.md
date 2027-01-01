# AGENTS.md

Guidance for AI agents working in this repository.

## Project

**LogGrokX** — a fast WPF log viewer for very large log files. It parses
structured log lines with configurable regex formats, builds in-memory indexes,
and supports search, filtering, colorization and marking while streaming files
that may be many gigabytes.

- Platform: **Windows only** (WPF).
- Target framework: `net10.0-windows` / `net10.0`.
- SDK pinned by `global.json` (10.0.100, `rollForward: latestMajor`).

## Commands

Run from the repository root unless noted. The OS shell is Windows PowerShell.

```powershell
dotnet restore
dotnet build LogGrokX.sln
dotnet test LogGrokX.sln
dotnet run --project LogGrokX\LogGrokX.csproj
dotnet run --project LogGrokX.Benchmarks -c Release
dotnet format LogGrokX.sln
```

- All warnings are errors in every project and configuration
  (`TreatWarningsAsErrors`). Only NuGet advisories (`NU1901`-`NU1904`) stay
  warnings; the `code_quality` CI job turns them into errors.
- Common project settings live in `Directory.Build.props`, package versions in
  `Directory.Packages.props`: a `PackageReference` has no `Version`.
- .NET analyzers run in the `recommended` mode with the rule set of .NET 10
  (`AnalysisLevel`). Rules turned off for the solution are listed with the reason
  in `.editorconfig`; suppress a single place with a commented `#pragma`.
- Build output is redirected to `bin\Debug\` / `bin\Release\` (not the default
  per-project `bin`).
- After changing code, always verify with `dotnet build` and `dotnet test`.
- Do not commit unless the user explicitly asks.

## Layout

| Project | Purpose |
| --- | --- |
| `LogGrokX` | WPF app: views, view models, controls, theming, DI bootstrap. |
| `LogGrokX.Data` | UI-agnostic core: stream loading, line parsing, indexes, search, virtualization. |
| `LogGrokX.Platform` | Platform-neutral service contracts and release DTOs (`net10.0`, no WPF). |
| `LogGrokX.Tests` | Tests for the UI layer. |
| `LogGrokX.Data.Tests` | Tests for the core data layer. |
| `LogGrokX.Benchmarks` | BenchmarkDotNet benchmarks for the core data layer. |

Key areas in `LogGrokX.Data`: `Loader`/`LoaderImpl` (buffered line-aware
reader), `RegexBasedLineParser`, `IndexTree`/`LineIndex`/`SearchLineIndex`,
`Search`/`Pipeline`, `Virtualization`, and `MergedLineOrder`/`MergeSource`/
`MergedLineRef`/`TimeIndex` (k-way, time-ordered merge of several parsed logs).

`LogGrokX.Benchmarks` covers line parsing (`LineParsingBenchmark`), stream
loading (`LoaderBenchmark`), loading with parsing and indexing
(`LoadPipelineBenchmark`; `ParallelLoadBenchmark`: one and four workers for usual lines of 100 to 1000 characters, very short and huge ones), filtered paging (`IndexedLinesProviderBenchmark`),
line reading and `VirtualList` paging (`LineFetchBenchmark`), merged rows
(`MergedRowsBenchmark`), timeline marks (`MatchBucketsBenchmark`), search
(`SearchBenchmark`: `Search.Pipeline`, `DocumentViewModel.FindMatchingLines`;
`MergedSearchBenchmark`: sequential and parallel search over large, small and tiny files),
JSON formatting (`StructuredTextBenchmark`), Base64/HEX/value mapping
(`ValueDecodingBenchmark`) and the merge core (`MergeBenchmark`:
`MergedLineOrder.Build`, `MergedLineOrder.BuildTimeIndex`,
`TimeIndex.FindLineRange`). It references the WPF project, so it targets
`net10.0-windows`. The nightly workflow compares its results with the
previous ones of the default branch (`.github/scripts/Compare-Benchmarks.ps1`)
and reports regressions as warnings.

The UI layer uses **WPF-UI 4.3.0** (Fluent controls/theming) and
**AvalonDock 5** for docking. Branding/window title is **LogGrokX** plus the
build version: `BuildInfo.Version` (release `-p:Version`, default `0.0`).
Beside the profile selector, the title bar keeps **Open**, **View**,
**Settings** and **Support**, plus the conditional update indicator. The View
menu contains text zoom, explicit timeline placement/visibility, thread
grouping, merged view and light/dark theme selection.
JSON folding lives in `Controls/TextRender` (`TextView`,
`TextViewSharedFoldingState`, `CollapsibleRegionsMachine`, `FoldingManager`).
JSON and XML fragments are detected by `TextOperations.GetStructuredRanges`
(outer range wins on overlap), formatted by `FormatInlineStructured`, and
`TextModel` builds collapsible line ranges from braces and brackets (JSON) or
`GetXmlElementRanges` (XML). XML fragments inside JSON string values are also
formatted and folded, retaining JSON string escaping and original-source mapping
through whitespace and XML attribute quote normalization. XML is recognized only
when the root element has child elements, so text like `List<int>` or `<br/>`
stays plain (#49).
`ViewSettings.UseMessageFoldingGutter` (Settings -> View, default on) reserves
the 12 DIP folding gutter for every Message line, including plain text. It is
published through `SettingsMonitor.FoldingLayout` on settings load, hot reload and
save. Generated Message cells and marked-lines whole text bind the inherited
`TextView.UseFixedFoldingGutter` to it through `BaseLogLineViewModel.FoldingLayout`;
other columns keep the previous collapsible-only margin. Turning the setting off
restores that legacy margin in Message and marked lines too. Changes invalidate
text measurement and highlight geometry on the owning UI dispatcher.
Thread grouping is driven by `ThreadGroupingService` (toggled from the title-bar View menu,
persisted as `ViewSettings.GroupByThread`); group boundaries are attached
properties (`IsGroupFirst` / `IsGroupLast` / `IsGroupContinuation`) on
`Controls/ListControls/BaseLogListViewItem`, computed by
`Controls/ListControls/VirtualizingStackPanel` and rendered by
`Styles/ListViewItemStyle.xaml`. The horizontal group separators are toggled by
`ViewSettings.ShowThreadGroupSeparators` (Settings -> View, default on), exposed
as `ThreadGroupingService.ShowSeparators` /
`VirtualizingStackPanel.ShowGroupSeparators`; disabling them leaves
`IsGroupContinuation` (thread-value dimming) intact. While grouping is on, rows of other threads than
the current line are dimmed (`IsOtherThread`, computed by the panel from
`CurrentPosition`, rendered as reduced `RowPresenter` opacity). Search results
are intentionally not filtered by the focused thread in either the single-log
or the merged view (#154): clicking a result moves the focus but never hides
other matches. The support window is `SupportWindow.xaml` /
`SupportViewModel` (opened through `OpenSupportCommand`).

Row visuals live in `Styles/ListViewItemStyle.xaml`: `LogLineControlTemplate`
overlays a `MarkedOverlay` border on marked rows (`SystemFillColorAttentionBrush`,
opacity `0.2`), shown while `Content.IsMarked` is `true` and the
`BaseLogListViewItem.HighlightMarkedRows` attached property is set. The latter is
`True` in `LogGridItemContainerStyle` (single log, `LogViewTemplate.xaml`) and in
the merged view's `MergedItemContainerStyle`, so marked rows are highlighted
across the full row width in both grids. The item container sets `Margin=0`: the
custom `VirtualizingStackPanel` reserves the margin box, so any margin left a
background seam between rows. Selection is painted with the theme accent
(`LogLineSelectionBrush`) and has no border; the text selection brush
(`LogGridViewCellStyle.xaml`'s `Selection`) uses the accent too.

Field columns can be hidden from the grid header's right-click menu
(`Controls/ListControls/ListView.cs`): `Hide column`, the checkable `Columns`
submenu (`StaysOpenOnClick`) and `Show all columns`. Only columns whose
`LogGridViewColumn.FieldName` is set (the `Component`/`Message`-style field
columns, assigned in `GridViewFactory.CreateView`) are affected; the line-number
and pin columns are not. Hidden state lives in `ColumnSettings.HiddenColumns`
with `IsColumnHidden`/`SetColumnHidden`/`ShowAllColumns` and the
`HiddenColumnsChanged` event; `ListView` keeps the full ordered set in
`_allColumns`, removes hidden columns and re-inserts them at their original
position on restore. Hidden state and the full auto-fit width array stay in memory.
`ViewSettings.RememberColumnWidths` (default off) saves only manual widths in
`Data/ColumnWidths.json`, keyed by log format and column name. Enabling it saves
current manual widths without resizing open grids. Later changes are saved after
350 ms of inactivity and flushed on exit. The merged view uses its own key across
schema changes. Menu labels are the `Strings` keys
`HideColumn`/`Columns`/`ShowAllColumns`.

The timeline/minimap strip is `Controls/LogMinimapControl.cs` (a
`FrameworkElement` that draws the time-range handles, markers, search matches and
a hover readout). Hovering shows a vertical guide line plus the timestamp under
the cursor (or `Line N` in line-number mode) drawn directly in the canvas via
`DrawHoverTime`/`GetHoverText`, so it does not use a WPF `ToolTip`. Placement is
controlled by `TimelinePlacementService` and persisted as
`ViewSettings.TimelineAtTop` and `ViewSettings.TimelineVisible`. The minimap
caches the segment drawing for a published `TimelineSegmentSnapshot` in device-independent
units. Never mutate the list after publishing it. A new snapshot, size or total line count
rebuilds the drawing. The scroll indicator and search overlays stay separate.

The **merged files view** combines several opened documents into one
time-ordered grid and lives in `MergedView/`: `MergedViewModel` owns the merge,
filtering, timeline and navigation; `MergedDocumentItem` holds one document's
parsed lines; `MergedSchema`/`MergedComponentIndexer` align columns across
formats; `MergedSearchDocumentViewModel` and `MergedTimeRangeFilterViewModel`
mirror the single-log search and time-range panes; `MergedViewPalette` supplies
per-source colors; `MergedLineViewModel`/`MergedLineProvider` adapt merged rows to
the grid. The view is toggled by `MergedFilesViewService` (title-bar View menu / Settings,
enabled only for the current session) and rendered by
`Styles/MergedViewTemplate.xaml`. Cross-format rules: identical column names are
aligned case-insensitively, plain-text/unrecognized lines put the whole line into
`Message`, and `Level`/`Severity` are unified into a single `Severity` column.
Covered by `MergedLineOrderTests`/`TimeIndexTests` (`LogGrokX.Data.Tests`) and
`MergedSchemaTests` (`LogGrokX.Tests`).

## Conventions

- `LangVersion=latest`, `Nullable=enable` in all projects, tests included. Prefer file-scoped namespaces.
- **Do not add comments** unless they are necessary to explain non-obvious code.
- Tests use **MSTest** (`[TestClass]`, `[TestMethod]`, `[DataRow]`), not xUnit or
  NUnit. Assertion arguments are `(expected, actual)`.
- Test classes of `LogGrokX.Tests` run in parallel. Mark a test with
  `[DoNotParallelize]` if it changes or listens to process-wide state
  (`Trace.Listeners`, WPF binding traces, the theme, the default culture, focus).
  Also mark tests that load XAML of the app (`GridViewFactory.CreateView`, `pack://`
  dictionaries, controls with `InitializeComponent`): WPF reads it through
  `PackagePart.GetStream`, which is not thread-safe.
- Tests that need a window, input or application resources use `WpfTest`
  (`LogGrokX.Tests`): it shows windows offscreen and simulates the keyboard and
  the mouse without touching the real cursor. `MainWindowTests.RunWithDocument`
  opens a log in the main window. Do not open popups or context menus in tests,
  WPF moves them to the visible screen. The window takes its layout and placement
  files from `MainWindowFiles`, so tests never write to the user profile.
- Keep changes minimal and mirror the style of neighbouring files.

## Gotchas

- **Platform boundary**: ViewModels use `IUiDispatcher` / `IUiTimer`,
  `IDesktopService`, `IAppDialogs`, `IThemeService` and `IUpdateService`.
  These dependencies are required constructor arguments; there are no global
  dispatcher/desktop factories or fallback services. Tests pass their owner
  dispatcher explicitly and never install an assembly-wide dispatcher factory.
  Windows/WPF implementations live in `LogGrokX/Platform` and are wired in
  `Bootstrap/App.xaml.cs`; the early WER configuration uses `ICrashDumpService`
  in `EntryPoint`. Native title-bar hooks and cursor access use `ITitleBarService`
  owned by the WPF control; neither native service is registered in application DI.
  Keep WPF objects out of ViewModel contracts: `LogGridModel`, `ColorRuleSet`,
  color strings and `IsTimelineAtTop` are converted by the UI layer
  (`Styles/PresentationConverters.xaml`). `ColorRuleSet` and its configuration
  live in `LogGrokX.Platform.Colors` and require `IColorValidator` at creation.
  `Colors/ColorSettings` contains only the attached property; `ColorBrushes`
  owns rendering and handles malformed colors without throwing. Accent colors
  use the platform `AccentColorKind` enum; `DockThemes` owns AvalonDock theme
  instances and their accent updates, while the converter only selects a theme.
  WPF UI theme brushes defined as `Color="{DynamicResource SystemAccentColor*}"`
  (list pills, selection, toggles, hyperlink buttons, …) do not follow an accent
  change until the theme dictionary reloads, so `UiThemeService.AccentBrushColorKeys`
  (and the theme-dependent `ThemeAccentBrushColorKeys`) re-create them in the
  application resources; add new keys there when a window uses another one.
  Marked-line grouping and per-view saved-search filtering belong to XAML.
- **No global settings**: `EntryPoint` loads `ApplicationSettings`, owns it and
  passes it to `App` and `App.RegisterDependencies`; everything else gets it from
  the container. `App.xaml` is a `Page`, because `App` has no parameterless
  constructor. Do not add static mutable singletons; static maps of UI objects are
  `[ThreadStatic]`. `ThemeState` is a resource of the dictionaries that use it.
- **Unhandled exceptions**: `Diagnostics/UnhandledExceptionHandler` (created in
  `App`) logs exceptions that reach the UI dispatcher and shows them in a
  message, then the app keeps running. The next message needs `QuietInterval`
  without any error; until then errors are only logged, so a failing layout pass
  cannot flood the user even when its errors alternate. Before the main window is loaded the error is shown and the
  process still terminates. Only actions of the user are `async void`
  (`ViewModelArchitectureTests` lists them), so their errors reach this message. Other
  work returns a task and is started with `LogFailure`: its errors are logged. With `EnableCrashDumps` on at startup (when
  Windows Error Reporting is configured), nothing is handled, so the dump is written. Unobserved task exceptions are only
  logged.
- **Load failures**: `ILineDataConsumer.CompleteAdding` carries the loader error to
  `LineIndex.Finish`; an indexing failure calls `LineIndex.Abort`, which drops
  the last, incompletely indexed line, after `TimeIndex.Truncate` has cut the time
  index to the same lines. A parsing failure keeps the lines before it.
  The index is always finished, otherwise
  loading and searches wait forever. `LogModelFacade.LoadError` backs
  `DocumentViewModel.HasLoadError` / `LoadErrorMessage` (document banner and
  merged source icon). `Loader` skips the encoding preamble, so line offsets of a
  file with a BOM start after it.
- **Huge inputs**: `LoaderImpl` splits a line longer than 8 MB (`maxLineSize`)
  at a character boundary and passes the pieces on as separate lines, so a file
  without line breaks does not grow the read buffer. A record of a structured
  format still includes all its pieces, but in a plain-text log every piece is a
  separate row. `SplitLineSearch` therefore searches such a row together with the
  first 64K characters of the next one (`Pipeline`):
  a match across the boundary belongs to the row where it starts, but is not
  highlighted, and one that needs text further than that is not found.
  `VirtualList` loads the rows of a page larger than 8 MB
  (`IItemProvider.GetSize`) one by one and keeps only 32 MB of the recent ones;
  the rest live as long as the view holds them. Fetching can reenter the list, so a
  cached page is taken out of the cache while it is being extended; otherwise
  eviction disposes a page in use. `LineProcessor` starts a new
  `LineBatch` when an offset no longer fits into `int` relative to the batch
  start. `LineIndex` keeps full offsets and caps a record length at
  `int.MaxValue`. `LineProvider.Fetch` and the search read at most
  `LineProvider.MaxLineLength` (64 MB) of a record, so the rest of a longer record
  is not shown or searched, and split larger line ranges into parts.
- **Parallel loading**: `LoaderImpl` finds the lines on one thread, `LineProcessor`
  copies them into batches of up to 256 KB, and up to 4 workers of
  `ParsedBufferConsumer` decode and parse the batches, each with its own parser.
  The batches are published in file order by one consumer, which alone fills
  `LineIndex`, `TimeIndex` and `Indexer`: `TimeIndex` depends on the order, and the
  time of a line must be added before the next line makes it visible. Lines are
  parsed independently, because a line that is not a record only extends the
  previous one. A batch whose text does not fit into `StringPool` (very long lines)
  waits until the previous one is published and reuses its buffer; otherwise the
  queue would hold tens of megabytes per batch. `ParsedBufferConsumer.Dispose` cancels the queued batches, so wait
  for `LineIndex.IsFinished` first when the whole file is needed.
- **Indexed lines**: an indexer holds every line number from 0 without gaps, so
  `IndexerBase.GetIndexedLinesProvider` returns `AllLinesProvider` (position equals
  line number) when nothing is excluded and never touches the per-key indexes.
  With exclusions `IndexedLinesProvider` positions each included key through
  `IndexTree.FindIndexByValue`: `GetIndexByValue` sums these positions, `Fetch`
  bisects the line range to a chunk of at most 16384 lines, sorts it and caches
  it, so neighbouring pages do not visit all keys. `IndexerBase.LineCount` is
  published after the line is in its key index; the provider reads it first and
  ignores later lines, so every counted line can be fetched while loading.
- **Search prefilter**: for a pattern without regex syntax `BlockSearchFilter` takes
  the longest ASCII fragment and `Pipeline` skips a block of lines whose decoded text
  does not contain it. It may only reject blocks: matches are always found by the
  regex. When the case is ignored, the fragment has no `i` and `k`, because `Regex`
  equates them with characters that `OrdinalIgnoreCase` does not. Other patterns,
  stateful encodings and blocks from 8 MB are searched without the filter.
  After 8 blocks in a row with the text the filter is off until the end of the search.
  `SearchFilterBenchmark` shows the gain and the price when every block has a match.
- **AvalonDock 5**: the XML layout serializer lives in the separate package
  `Dirkster.AvalonDock.Serializer.Xml`; its namespace is
  `AvalonDock.Serializer.Xml` (not `AvalonDock.Layout.Serialization`).
- **NLog 6**: `nlog.config` must stay compatible with NLog 6 — `concurrentWrites`
  was removed, and `${threadid}` accepts no properties.
- **WPF-UI theming**: switch themes through `ApplicationThemeManager` /
  `Theming/UiThemeService.cs`. Reference `DynamicResource` brushes
  (`ApplicationBackgroundBrush`, `TextFillColorPrimaryBrush`,
  `ControlStrokeColorDefaultBrush`, …) instead of hard-coded colors so both
  themes work. `ToolbarButtonStyle` sets `Foreground` and `PressedForeground`
  directly to `TextFillColorPrimaryBrush`: the generic `ButtonForeground` can
  remain from the previous theme during startup and make title-bar icons dark.
  WPF-UI ships *keyed* styles (e.g. `UiGridViewColumnHeaderStyle`), so implicit
  styles are not always picked up — define overrides explicitly in
  `Bootstrap/App.xaml`.
- **Window backdrop**: keep `WindowBackdropType="None"` on every `FluentWindow`
  (`MainWindow`, `SupportWindow`, `SettingsWindow`) and `WindowBackdropType.None`
  in `Theming/UiThemeService.cs`. The Mica material breaks composition of
  AvalonDock's auto-hide flyout (`LayoutAutoHideWindowControl` is an `HwndHost`),
  which then renders blank — most visibly in the light theme.
- **AvalonDock themes**: the main `DockingManager` uses `Vs2013LightTheme` /
  `Vs2013DarkTheme`, but the search pane's inner `DockingManager` merges the
  light `AvalonDock.Themes.Metro` theme. Metro keys (e.g.
  `AvalonDock_ThemeMetro_BaseColor5`) therefore sometimes need theme-aware
  overrides in `Styles/DocumentSearchTemplate.xaml`.
- **JSON folding state** is shared per opened document. `DocumentContainer` opens a child
  scope of the application container and
  registers one `TextViewSharedFoldingState` (exposed as `FoldingState` on
  `LogViewModel` / `SearchDocumentViewModel` / `DocumentViewModel`) and the
  templates bind it via `textRender:TextView.SharedFoldingState`. The marked-lines
  view must use `Document.FoldingState` and the same `TextModel.UniqueId` as the
  grid's JSON component, otherwise expansion falls out of sync. Only rows whose
  folding differs from the current default are stored (`SetCollapsedLines`); a
  missing entry means the default, so callers fall back to `GetDefaultSettings`.
- **Multiline record display limit**: `ViewSettings.CollapseToLines` (default 20) reaches cells as `TextOptions.CollapseToLines` (a positional parameter on the record struct, so `default(TextOptions)` is normalized to 20 in `TextModel`); `int.MaxValue` disables collapsing. Plain records test `sourceLineCount - 1 > limit` on source lines and fold visual tail lines with the existing `More {0} lines >>>` substitution. Structured records with more than one fragment (JSONL) compute visible lines in the default collapsed view (one per collapsed fragment or plain line); when `visibleCount - 1 > limit`, `AddStructuredTail` adds one range `(tailStart, count - tailStart)` starting at the first fragment whose visible position is `>= limit`, replacing a same-start range when the tail is longer or equal. Only previews of the tail use the `More lines` marker (`_previewSubstitutions` in `GetCollapsedTextPreview`); `GetCollapsedTextSubstitution`, copy and search keep the full hidden text (tail lines are newline-separated for copy), and `TryGetOriginalText`/`GetOriginalHighlightRanges` ignore collapsed preview-marker offsets (`isCollapsed`). Single JSON/XML fragments and plain text mixed with a single fragment never get a tail. `DisplaySettingsMonitor` clears every stored folding state when the limit changes (including records without a live `TextView`), and `TextView.OnTextModelChanged` removes the old state for live views so expansion is not carried over or restored when the limit changes back. Covered by `TextModelTests`, `FoldingStateSharingTests`, `DecodedValuesTests`, `ValueMappingTests`, `LiveSettingsRefreshTests`, `ProfileSettingsTests`, `SettingsAutoFixTests`, `WindowTests` and `LocalizationTests`.
- **JSON folding performance**: `TextView` keeps one cached `GlyphLine` per
  source line (`_textLines`, plus its collapsed state) and builds line objects only
  for lines visible under the current folding, so toggling a region re-creates
  just the affected lines. `GlyphLine` measures without glyph runs or width arrays
  and materializes them on rendering or hit-testing; `TextControl` clips rendering
  and highlight geometry to the visible rectangle and keys highlight caches by it. `TextModel.GetCollapsedTextSubstitution`
  memoizes the full inlined text for copy/search, while
  `GetCollapsedTextPreview` builds only the bounded display prefix. Avoid
  reintroducing full re-creation of all lines on every folding change — it makes
  expanding large JSON sluggish (#38).
- **Clipping** can be provisional during arrange while a recycled row still has
  its old offset. If the clip differs, `Tracker.GetClip()` clears `_lastClip` so
  `LayoutUpdated` redraws the row even when the final clip matches the old one.
- **Merged snapshots**: `MergedViewModel` builds merge order, time index, timeline
  segments and filtering on worker tasks, then publishes an immutable
  `MergedViewSnapshot` on the UI dispatcher. Source changes invalidate the full
  `MergedDataSnapshot`; column/time filters reuse it. Request versions and
  cancellation prevent stale results from publishing. `MergeSource` captures the
  line count and time availability on the UI thread; workers only read that
  already-published prefix of the append-only source indexes. Never mutate a
  published snapshot: searches share its arrays and cache source matches by
  data snapshot and query, so filters do not reread the files.
  The sources are searched one after another by `Search.FindMatchingLinesAsync`:
  the same `Pipeline`, limited to `MergedDataSnapshot.SourceLineCounts`, because the
  files may still be loading. It returns ascending line numbers, matched to the
  snapshot in one pass. A read error fails only the search and must not mark the
  document as unreadable, so the search can be retried. `RegexPool` gives every
  concurrent scanner its own `Regex` copy, because a shared instance allocates a
  runner per line. Compiling a copy takes milliseconds, so all sources of one
  search share the pool. The number of scanners is limited by the number of
  blocks: starting one per core made a search over many small files slower than a
  sequential one (`MergedSearchBenchmark`).
  Append-only growth queues a follow-up rebuild without cancelling the current
  one; source/schema/filter changes invalidate and cancel it. Only one rebuild
  runs at a time, so loading sources can publish intermediate snapshots.
  `MergeSource` captures a `TimeIndexPrefix` under the index lock in O(1).
  Its backing-array prefix is never overwritten, including across `Clear`;
  merge workers do not read the mutable `TimeIndex`. Snapshot source adapters
  have independent field maps; compare their identity by `Document`/`ColorIndex`,
  not adapter reference. Rebuild failures keep the previous view and expose
  `RebuildError` with a retry command.
- **Merged rows**: `MergedLineProvider` reads a page of the grid or of the search
  results from every source in ranges of adjacent lines, and reports the page size,
  so `VirtualList` loads huge lines one by one. `MergedLineViewModel.Text` (the whole
  line as a `TextModel`) is created on first use, by copying: creating it for every row
  formats all JSON of the page on the UI thread (`MergedRowsBenchmark`).
  In the merged grid and search results, `MergedItemContainerStyle` binds
  `TextView.SharedFoldingState` to `Content.Source.Document.FoldingState` once per
  row. Cells inherit it when the row is reused for another document.
- **Search timeline**: `MatchBuckets` marks the buckets of the timeline that have
  matches. Without exclusions it jumps from bucket to bucket on the UI thread. With
  exclusions all matches are read on a worker, because positioning in many keys is
  slower; `SearchDocumentViewModel` cancels an outdated update (`BucketsUpdateTask`).
- **Merged timeline range**: derive the timeline axis (`Minimum`/`Maximum`,
  `TotalLineCount`, `TimelineSegments`, `TimeRangeFilter.Refresh`) from the full
  `MergedDataSnapshot`, while the grid/search use `MergedViewSnapshot.Lines`
  mapped back through `FullIndexMap` (`GetVisibleIndex`).
  Deriving the axis from the filtered buffer makes
  `MergedTimeRangeFilterViewModel.Refresh` clamp the handles to the shrunken
  bounds and silently reset the time range.
- **Update check**: on startup `UpdateCheckService` resolves the latest tag from
  the redirect of the `https://github.com/.../releases/latest` web page (not the
  API: unauthenticated API allows 60 requests/hour per IP, shared behind corporate
  NAT, #40). Only if the tag is newer than `BuildInfo.Version` (`UpdateVersion`)
  and not skipped, it calls the `releases/tags/<tag>` API for notes and assets; on
  403/429 it remembers the reset time (`X-RateLimit-Reset` / `Retry-After`) and uses
  `CreateFallbackRelease` (well-known asset URLs, no notes). Then it shows
  `UpdateWindow` / `UpdateViewModel`. "Update"
  downloads `LogGrokX-<ver>-<arch>-setup.exe` to `%TEMP%\LogGrokX\Update`,
  verifies it against `SHA256SUMS.txt`, and `App.OnExit` starts it silently
  (`/VERYSILENT /AUTOUPDATE=1`, `/ALLUSERS` + UAC for Program Files installs)
  with `/WAITPID=<pid>`: `InitializeSetup` in `installer/LogGrokX.iss` waits for the
  process to exit for up to 60 seconds; on timeout it cancels the update and appends the reason to
  `%LOCALAPPDATA%\LogGrokX\update.log` (`/UPDATELOG`). No PowerShell or other helper process is used. The app checks size, SHA-256 and
  Authenticode (`InstallerSignature`) and lets setup inherit the read-locked file handle. Setup
  elevates itself, so the restarted app stays unelevated. Portable builds (no `unins000.exe`) only open the
  release page. The mode is `ViewSettings.UpdateMode` (`disabled`/`check`/`install`,
  Settings -> View); `install` downloads without a dialog. The installer task
  `autoinstallupdates` applies `install`/`check` through the app running as
  the original setup user during manual installation. Setup retains its
  defaults for new user configurations in `setup-defaults.ini` across automatic updates.
  Local builds default to `0.0`, so they are older than
  any release and prompt when updates are enabled.
  When an installer is downloaded, its release notes are saved to
  `%LOCALAPPDATA%\LogGrokX\Data\pending-update.json`; on the next launch
  `App.OnStartup` calls `UpdateRestartStore.TakePendingReleaseForCurrentVersion`,
  which returns the notes only if the stored version matches `BuildInfo.Version`
  (a `v`-prefix is ignored), deletes the file either way, and `WhatsNewWindow` /
  `WhatsNewViewModel` shows them. `IUpdateService.Status` / `StatusChanged`
  drive one title-bar update pill (#99): an accent-outline download button for
  `Available`, a neutral percent/progress indicator for `Downloading`, and a
  filled accent restart button for `Ready`; the regular `WindowTitle` stays
  unchanged. `ViewSettings.ShowUpdateIndicator` (Settings -> View, default on)
  hides only the pill through `UpdateIndicatorService`, without stopping update
  checks or downloads. The available release is stored in `available-update.json` and
  restored as `Available` after restart while it is still newer than the current
  build; skipping it or catching up to its version deletes the file. The pill's
  single command downloads the available release; when installation is ready,
  it saves every open `DocumentId` with its search tabs, marked lines, current
  line, first visible line and active-document marker to `update-restart.json` and shuts down through
  `IApplicationLifetime`; setup gets `/RESTARTAPP=<exe>` and its `DeinitializeSetup`
  starts the app with `--restore-update` as the original user (also after a failed install,
  but not when UAC is declined), which reads the state once, reopens
  the files and restores navigation after loading. The legacy path-only JSON
  format is still accepted. Ordinary application exit keeps the original
  install-without-restart behavior.
- **Search results selection**: the search pane's `VirtualizingStackPanel` sets
  `ReplaceSelectionOnCurrentPosition="True"` so F3/next/previous replace the
  selection. Mouse and Shift+arrow selection must change `CurrentPosition`
  through `SetCurrentPositionKeepingSelection`, otherwise Ctrl/Shift+click
  multi-selection collapses to a single line (#43). The selected search lines
  flow to the timeline as `ISearchDocument.SelectedMatchLines` ->
  `SearchViewModel.CurrentSelectedMatchLines` -> `LogViewModel.SearchSelectedLines`
  -> `LogMinimapControl.MatchLines` (merged view binds
  `Search.CurrentSelectedMatchLines`). They are drawn like `MatchLine` but
  semi-transparent; the current line (`MatchLine`) stays opaque on top.
- **Large selections**: `Controls/Selection` stores normalized, merged ranges
  instead of one `HashSet` entry per line and raises `Changed` only for actual
  changes. `Snapshot()` is ordered and independent of later edits. The panel
  passes snapshots to `ListView.UpdateReadonlySelectedItems`, which exposes a
  deferred enumerable; never add `.ToList()`, `.OrderBy()` or `SequenceEqual`
  over the whole selection on the UI thread. Copy captures
  `GrowingLogLinesCollection.CreateSnapshot()` first, retaining the old virtual
  lists across a merged `Lines.Reset` without materializing the selected rows.
  Copy, marking and selected-value
  filtering use `BulkSelection` batches with explicit cancellation. Enumeration
  checks the token before every `MoveNext`, so a closed document cannot fetch
  the next row from an already released provider before cancellation is seen.
  `Ctrl+A` is intercepted in `ListView.OnPreviewKeyDown` and handled by
  `VirtualizingStackPanel.SelectAll` as one range before the base WPF `ListBox`
  `SelectAllCommand` can enumerate the collection. `ListView.OnItemsChanged`
  clears WPF selection before a reset, matching the panel's own source-change
  reset; otherwise `Selector.LocateSelectedItems` materializes every selected
  row while a merged snapshot is being replaced.
  Clipboard text is capped at `BulkSelection.MaxClipboardCharacters`; larger
  selections can be saved to a file in batches. Search timelines show at most
  4096 selected matches. `BulkOperationService` is a singleton shared by the
  main window, documents and controls: a non-focusable floating card over the
  top-right of the document area shows title, progress and processed/total
  counts with Cancel. Its margin keeps it below the column headers and clear
  of the scrollbar; `ApplicationBackgroundBrush` makes the card opaque. The
  fixed-width counter column prevents resizing as numbers change. A separate
  bottom row stretches the progress bar to 12 px before the Cancel button,
  independently of the counter width. It appears only after `IndicatorDelay` (one second), so
  short operations do not change the UI; `Esc` cancels an active operation
  without moving keyboard focus. Operation titles use `Strings`: `ToggleMarks`
  changes the selection, then `UpdateMarkedLines` publishes the marked-lines
  pane after its bulk update is disposed. Batches report every 128 items; starting
  an operation cancels the previous one and stale completion cannot hide a newer
  one. Batches yield through `BulkSelection.YieldToUiAsync`, which resumes at
  `DispatcherPriority.Background` (falling back to `Task.Yield` off the UI
  thread): a plain `Task.Yield` resumes at `Normal` priority and starves the
  `DataBind`/`Render` work, so the progress bar would not repaint and the Cancel
  button would not react on large documents. Focus loss, view unloading and
  selection changes never cancel an operation or hide its card. Cancellation is
  explicit (Cancel/`Esc`), or implicit when an operation is replaced or its
  owner is disposed. `BaseListView` uses its `DataContext` as the operation
  owner (falling back to itself), so disposing the document/search/merged view
  model cancels the matching list operation without cancelling other documents.
  `MergedViewModel.OnDocumentsChanged` also cancels its selection operation
  before synchronizing sources, because closing a source does not dispose the
  merged view itself and its rows may reference the released document.
  Mark toggling uses `Selection.BeginBulkUpdate()` per document and compact
  snapshots of changed ranges, not one reference per changed row. Cancelling it
  starts `RestoreMarks`: `Selection.Restore` intersects the original and changed
  ranges and subtracts them from the current ranges, so unrelated edits made
  during the operation survive. Rollback runs in reverse document batches and
  can be cancelled without finishing the remaining documents. A single
  contiguous document restores in O(ranges), without a second per-row pass.
  Both operations report progress and use localized titles.
  `DocumentViewModel.MarkedLineViewModels` is deferred and
  `MarkedLinesViewModel.UpdateLinesCollection` builds a replacement in
  cancellable batches, reusing unchanged rows, and publishes it in one
  `MarkedLines` property change. Cancellation leaves the original collection
  and selection untouched instead of exposing a partially updated list.
  The marked-lines pane groups rows by document through a `CollectionViewSource`
  in `Styles/MarkedLinesViewTemplate.xaml`; WPF disables item virtualization as
  soon as grouping is on unless `VirtualizingPanel.IsVirtualizingWhenGrouping`
  is set (with `ScrollViewer.CanContentScroll`), so that attribute is required
  there — without it opening the pane with many marked lines realizes every row
  container at once and freezes the UI. Each document group header has a
  localized Clear all button bound to `MarkedLinesListView.ClearDocumentMarksCommand`;
  it clears keyboard focus, then clears only that document and coalesces the
  resulting pane refresh into one update. `BaseLogListViewItem.IsCurrentItem`
  raises `ItemActivated`, so arrow navigation follows the current row. During
  collection synchronization `MarkedLinesViewModel` suppresses immediate
  activation and `MarkedLinesListView` suppresses deferred activation through
  the next layout pass, preventing navigation and reentrant layout while rows
  disappear. Explicit mouse input and `Enter` also activate a row.
- **Base64 decoding** (#35): `LogGrokX.Data/Base64Detector` finds Base64 in a
  cell value (whole value, optionally quoted, from 8 chars; fragments from 16
  chars; standard or URL-safe alphabet) and accepts it only if it decodes to
  valid UTF-8 without control characters. Multi-line PEM blocks are matched
  first (`PemRegex`, real or escaped `\n` line breaks, same label in BEGIN/END);
  the markers are kept and the body becomes text, an X.509 summary
  (`X509CertificateLoader`, certificate labels only) or a hex dump capped at
  `MaxHexDumpBytes`. Fragment search runs only outside PEM blocks. A candidate glued to
  surrounding text by `/`, `-`, `_` or `+` (`api/v1/eyJ...`, `X-Token-eyJ...`,
  `..._v2`) is retried as its suffixes/prefixes at those separators; the split
  with the best `GetTextScore` wins (a misaligned split decodes to junk such as
  `)#~` and loses).
  A Base64 token that decodes to a PEM block is unfolded further
  (`TryDecodeTokenDeep` -> `TryDecodePemBlocks`), so the certificate summary (or
  text / hex dump) shows in place of the raw PEM text, in plain text and inside
  JSON/XML values alike; such content reports both `Base64Content.Pem` and
  `Base64Content.Base64`.
  Binary Base64 without markers is accepted only by `TryDescribeBinaryKey`
  (token from 64 chars starting with `MI`/`Bg`): DER X.509 certificate, DER
  SubjectPublicKeyInfo or CryptoAPI `PUBLICKEYBLOB` (`RSA1`); it is reported as
  `Base64Content.Pem`.
  Inside JSON/XML the caller passes `StructuredSpan`s (from
  `TextOperations.GetStructuredRanges`, mapped in `LinePartViewModel`):
  `CollectJson` decodes only string values (not keys) after
  `JsonSerializer.Deserialize<string>` and writes back nested JSON / an array of
  lines / an escaped string (`EncodeJsonValue`). A value that is one or more
  decoded PEM blocks or a key description (`X.509 certificate`, CryptoAPI
  `PUBLICKEYBLOB`, SubjectPublicKeyInfo) is written as a JSON object with one
  property per field (`Base64Detector.TryFormatKeyDescriptionAsJson` in
  `Base64Detector.Json.cs`, #77): `Type` (PEM label or title), then
  `Name: value` lines; a `Name:` line followed by plain lines becomes an array
  (`Modulus`), subject alternative names are split into an array, several PEM
  blocks become an array, and a PEM body that is not `Name: value` lines goes to
  `Content` (nested JSON, array of lines or string). Other text with
  `Name: value` lines (e.g. decoded HTTP headers) stays an array of lines; `CollectXml` handles element
  text, attribute values and CDATA via `WebUtility.HtmlDecode` and re-escapes.
  Text outside the spans goes through the plain path.
  `Base64Detector.Detect` returns `Base64Content` flags (`Pem`, `Base64`), and
  `TryDecode(source, Base64Content, ...)` decodes only the selected kinds.
  `LinePartViewModel.IsPem` / `IsBase64` are computed lazily on first binding;
  `IsPemDecoded` / `IsBase64Decoded` are independent and swap `TextModel` to a
  model cached per flag combination with its own `UniqueId` (so folding state of
  the decoded JSON does not clash with the original). The single `BIN` toggle
  is row-level: `BaseLogLineViewModel.IsDecodable` (= `IsPem || IsBase64`) and
  `IsDecoded` aggregate `GetDecodableParts()` (all fields of
  `LineViewModel`/`MergedLineViewModel`, `Text` of `MarkedLineViewModel`) and
  follow part changes; setting `IsDecoded` decodes every available kind. It is
  rendered by `DecodeTogglesTemplate`
  (`Styles/LogGridViewCellStyle.xaml`) at the right edge of the `Component`
  field column (`GridViewFactory.CreateView`); if the format has no `Component`
  field they fall back under the pin in the pin column
  (`GridViewFactory.CreatePinCellTemplate`, `MarkedLinesViewTemplate.xaml`;
  `PinColumnMinWidth` keeps the column wide enough). The
  "Decode PEM" / "Decode Base64" items in `Styles/LogViewContextMenu.xaml` bind to
  `PlacementTarget.DataContext` (collapsed when it is not a `LinePartViewModel`).
  The index column is created with `detectBase64: false`.
  `LineViewModel.GetDisplayText` uses the decoded model for decoded parts, so
  "Copy" copies what is shown.
  The decoded state of a cell is **not** owned by the row view model: rows are
  re-created by `VirtualList` page eviction (24 pages of 128 rows) and by every
  `GrowingLogLinesCollection.Reset` (filters, merged view rebuilds), while the
  panel keeps already shown containers whose `Content.Equals` the new row
  (`LineViewModel.Equals` compares line index and text). So the state lives in a
  per-view `DecodedPartsState` keyed by (source document, original line number,
  field index) (#78): `LineViewModelCollectionProvider` (main grid),
  `SearchDocumentViewModel`, `MergedViewModel` and
  `MergedSearchDocumentViewModel` each own one and pass it to
  `LineViewModel` / `MergedLineViewModel` (`decodedParts:`), which give every
  part a `DecodedPartKey`. `LinePartViewModel` saves `_decoded` /
  `_isHexDecoded` on every change and re-reads its entry whenever
  `DecodedPartsState.Version` changed (`SyncDecodedState`, called from
  `RefreshSettingsIfNeeded`), so an old row still on screen and its replacement
  stay in sync; the restored kinds are masked by the current detection.
- **HEX to text** (#48): `HexText` detects and decodes HEX runs (more than 64 bits, i.e. from 9 bytes, `MinBytes`;
  contiguous or separated by space/`-`/`:`/`,`, optional `0x`; UTF-8, then
  UTF-16LE limited to chars below U+0800 to avoid CJK-looking noise; printable
  text with a letter only, or a binary X.509 certificate / SubjectPublicKeyInfo /
  CryptoAPI `PUBLICKEYBLOB` described by `Base64Detector.TryDescribeBinaryKeyFromBytes`).
  HEX that decodes to a PEM block is unfolded via
  `Base64Detector.TryDecodePemBlocks`, so the certificate summary shows instead
  of the raw PEM text (also inside JSON/XML).
  When a HEX run is the whole JSON string (not a property name) and decodes to
  such a certificate / key, the string literal is replaced by the JSON object from
  `Base64Detector.TryFormatKeyDescriptionAsJson` (#77).
  A text longer than `HexText.MaxSourceLength` (1M characters, as for Base64) is not checked.
  Shorter runs are numbers; `IsHexNumber` also skips a
  contiguous run of digits 0-9 only (optionally `0x`-prefixed). Inside JSON/XML ranges (`TextOperations.GetStructuredRanges`)
  only HEX in JSON string literals is decoded and JSON-escaped; in XML the text is
  XML-escaped. If the fragment is no longer the same valid JSON/XML afterwards, it
  is kept unchanged, so folding keeps working. HEX is a third kind of the row-level
  `BIN` toggle: `LinePartViewModel.IsHex` / `IsHexDecoded` (aggregated by
  `BaseLogLineViewModel.IsHex` / `IsHexDecoded`, included in `IsDecodable` /
  `IsDecoded`), plus the per-cell "Decode HEX" context menu item. The decoded
  model is cached per combination of `Base64Content` flags and the HEX flag
  (`DecodedKey`); Base64/PEM are decoded first, then HEX on the result.
  `detectBase64: false` (index column) disables HEX detection as well.
- **Binary detection settings** (#53): `ViewSettings.DetectBinary` (master) and
  `DetectPem` / `DetectBase64` / `DetectHex` (all `true` by default) are turned
  into `BinaryDetectionOptions`. Startup, reload and save publish one versioned
  `SettingsMonitor.Current` snapshot with detection, mappings, symbol options and
  text wrapping. `TextModel` receives its options directly. Explicit detection
  overrides remain fixed and `detectBase64: false` forces `None`.
  The application-scoped `DisplaySettingsMonitor` subscribes to invalidations,
  tracks cells through weak references and batches notifications on its injected
  UI dispatcher. Cells have neither a dispatcher field nor a per-cell static-event
  subscription. The part refreshes its detection caches, decoded models and
  `TextModel`, re-raising `IsPem` / `IsBase64` / `IsHex` / `IsDecoded` / `TextModel`
  via the monitor or lazily on next access.
  `BaseLogLineViewModel` forwards part `IsPem` / `IsBase64` / `IsHex` changes to
  the row's `IsDecodable`. Disabled Base64 kinds are
  masked out of `Base64Detector.Detect` (`Base64Kinds`), and HEX detection is
  skipped, so `IsPem` / `IsBase64` / `IsHex` and therefore `BIN` and the context
  menu items stay hidden. Covered by
  `BinaryDetectionOptionsTests` and `LiveSettingsRefreshTests`.
- **Value mappings** (#58): `Settings.ValueMappings` (`ValueMappingList[]`:
  `Name`, `Enabled`, `IgnoreCase`, `Fields`, `Items` of `Value`/`Mapping`) is
  compiled into `LogGrokX.Data/ValueMapper` in the settings snapshot.
  `ForField(name)` returns
  a cached `FieldValueMapper` with the enabled lists whose `Fields` contain the
  field (case-insensitive) or are empty; `ForField(null)` (whole-line text: marked
  lines, merged `Text`) uses only lists without fields. `ForFields(names)` is
  cached by the joined names, because `LogFormat.FieldNames` builds a new array on
  every call: callers keep the names (`LineViewModelCollectionProvider`,
  `SearchDocumentViewModel`, `MergedDocumentItem.FieldNames`). Values match as
  whole tokens (`(?<!\w)`/`(?!\w)` only at word-character edges) and never as a part
  of a dotted number (`5` in `5.25`); the longest
  value wins, then the first list. `LineViewModel` gets one mapper per field and
  passes it to `LinePartViewModel` (product call sites pass a
  `valueMappersResolver: mapper => mapper.ForFields(...)`, so existing
  rows follow mapping changes; explicit `valueMappers` / `valueMapper` stay
  fixed), which builds its `TextModel` (and every
  decoded model, after Base64/HEX) from `ValueMappingText.Apply`, so the display
  and "Copy" show `value(mapping)` while `OriginalText`, search, filters and
  indexes keep the raw value. Resolver-backed parts and
  lines refresh their `TextModel` (decoded models are rebuilt lazily) so a saved
  change reaches every open document without reopening the log. `ValueMappingText` maps JSON string values (inside
  the quotes, `value(mapping)`) and JSON numbers (as a trailing `5 /*mapping*/`
  comment, so the number stays a number; a match inside a longer number such as
  `5.25` is ignored); property names are not mapped. JSON
  comments are tolerated by `TextOperations.IsValidJson` (`JsonCommentHandling.Skip`)
  and preserved by `FormatJsonWithComments`, so commented JSON is still formatted
  and folded. XML text/attribute values/CDATA are mapped with the mapping escaped,
  and the fragment is kept unchanged if it is no longer the same JSON/XML
  (`TextOperations.GetStructuredRanges`). JSON
  import/export is `ValueMappingJson` (object, array or a plain value->mapping
  object). The YAML block is written by `SettingsYamlRenderer.RenderValueMappings`;
  `YamlSettingsFile.EnsureKey` adds a missing `ValueMappings:` key to older
  files first. Covered by `ValueMapperTests`/`ValueMappingJsonTests`
  (`LogGrokX.Data.Tests`) and `ValueMappingTests` (`LogGrokX.Tests`).
- **Search shortcuts** (#65): `Ctrl+F` / `Ctrl+L` / `Alt+D` activate search,
  `Alt+X` clears it, and `F3` / `Shift+F3` navigate. They are bound both in the
  document templates (`DocumentTemplate.xaml`, `MergedViewTemplate.xaml`) and on
  `MainWindow` (`ActivateSearchCommand`, `ClearSearchCommand`, `FindNextCommand`,
  `FindPreviousCommand`), which route to the merged view search when
  `IsMergedViewActive` or to `CurrentDocument`. Activation focuses the primary
  editor and selects its text through the opt-in
  `SetFocusBehavior.SelectAllOnFocus`; clearing commits immediately without a
  focus request. The window-level bindings handle focus outside a document (e.g.
  right after start); `MainWindow.EnsureKeyboardFocus` focuses the window after
  loading if nothing in it has keyboard focus.
- **Alt hover/click to search** (#97): `TextControl.OnMouseDown` with only `Alt`
  pressed takes the term under the cursor (`GlyphLine.GetCharacterIndexAtPosition`,
  `LogGrokX.Data/SearchTermExtractor.GetTermRange`: a word of letters, digits,
  `_`, `.`, `-`, or a whole `key = value` / `key: value` pair with optional
  spaces/tabs around the separator when hovering the key or separator; hovering
  the value selects only the value. Single/double-quoted values and Windows
  paths such as `\\?\Volume{GUID}\` and `\Device\HarddiskVolume1` stay intact;
  hovering either bracket of `[]`, `<>` or `()` selects the contents without
  the brackets and honors nested pairs; an apostrophe between letters stays
  part of the word instead of opening a quoted range; curly-braced values stay
  intact) and routes `RoutedCommands.AppendToSearch` to
  `RootDocumentControl.AppendToSearchCommand` ->
  `SearchViewModel.AppendToSearchCommand`. `TextControl.HandleAltClick` also
  appends the term when the click is the second one of a double-click
  (`e.ClickCount > 1`), not only on the first: the leading click may have been
  consumed by window activation or row selection, so ignoring it left the search
  box empty (#104). `_altClickAppended` deduplicates, so a genuine
  Alt+double-click still appends the term once. The same range resolver drives the
  transient Alt-hover rectangle drawn by `TextControl.OnRender` with
  `SelectionBrush`; window preview key events update it without mouse movement,
  and pointer leave, scrolling, text replacement, unloading or window
  deactivation clears it. For unmodified JSON and XML, `TextModel` retains the
  source and bidirectional `StructuredSourceMap` uses the JSON or XML lexical
  builder: clicked formatted ranges map back to source whitespace, while
  raw-source regex matches are cached and projected onto expanded/collapsed
  formatted lines, including matches crossing plain/structured boundaries and
  mixed JSON+XML. The XML builder preserves text-node whitespace and fails
  closed on entity/attribute normalization. `TextView` merges these with direct
  matches and deduplicates/clips them; `TextControl` invalidates highlight
  geometry when `TextLines` changes. Unsupported non-whitespace changes, plain,
  decoded and value-mapped models use only displayed-text matching and fall back to the
  displayed term for Alt+click. `SearchHighlightPattern` instruments consuming
  `.*` / `.*?` in a secondary regex only for presentation: explicit ranges use
  `HighlightBrush`, wildcard captures use the dimmer `WildcardHighlightBrush`
  (opacity `0.25` in the light theme and `0.3` in the dark theme); direct and
  structured-projected ranges are classified alike. Lookarounds, numeric
  backreferences/conditionals and match mismatches fall back to a wholly bright
  match without changing search semantics. `SearchTermExtractor.AppendToPattern` escapes the term
  (`Regex.Escape`, spaces
  kept), joins it with `.*`, escapes a plain-text existing pattern, and the
  search switches to regex and commits immediately (no throttle).
- **Call stack symbols** (#89): `LogGrokX.Data/Symbols` holds the testable part —
  `CallStackParser` (frames `N# mod!GUID,age!rva`, `N# mod!rva`, `N# mod+0xrva`),
  `SymbolPath` (WinDbg `srv*cache*server;dir` syntax), `SymbolStore` (store layout,
  HTTP download into the first cache, `file.ptr`), `PdbFile` (minimal MSF reader for
  the identity and the `srcsrv` stream), `SourceServerData` (`%var1%`, `%targ%`,
  `%fnvar%()`, `%fnbksl%()`, `%fnfile%()`) and `SourcePathResolver`. Address to
  function/line goes through `ISymbolReader` (`LogGrokX.Platform`), implemented by
  `Platform/DbgHelpSymbolReader` (DbgHelp is not thread safe, so it is serialized
  with a lock; each PDB is loaded at its own fake base). `Symbols/CallStackSymbolService`
  (singleton) caches PDB lookups and frames, raises `Reset` and bumps `Version` on
  `Refresh()` / `SymbolOptions` change; `DisplaySettingsMonitor` forwards it to the
  cells. `LinePartViewModel.IsCallStack` / `IsSymbolsResolved` back the `SYM` toggle
  (stored in `DecodedPartState.Symbols`); pending frames refresh the cell via
  `DisplaySettingsMonitor.Post`. Source server commands run only when
  `AllowSourceServerCommands` is on. The call stack window is shown through
  `ICallStackPresenter` (`WpfCallStackPresenter`); its source viewer colors C/C++
  with `Data/Symbols/CppSyntax` tokens via `Controls/SourceCodeTextBlock` and
  centers `CurrentSourceLine` in item scroll units (`CallStackWindow.CenterLine`).
  Symbol servers and PDB files are untrusted input. `PdbFile` checks every size
  against the file before allocating, and `SourceServerData` limits variable
  expansion. `SymbolStore` accepts a PDB only if its GUID and age match, and
  verifies a download before it enters the cache. Several searches may store the
  same PDB at once: `StoreAsync` accepts a matching file stored by another search
  and retries while the file is busy. Paths taken from `file.ptr` or
  a PDB go through `TrustedHosts` before any file access: opening a UNC path sends
  NTLM credentials, so only hosts from the symbol and source paths are allowed.
  A server that sends nothing for `DefaultStallTimeout` (headers included) is
  given up; there is no limit on the total time of a PDB. Source files are limited
  by `MaxSourceSize`.
  `CallStackSymbolService` keeps all caches in a `Session` that is replaced, and
  its searches cancelled, on `Refresh()` / options change. Every frame must end
  with a result, otherwise it stays pending forever. Open call stack windows and
  rows with `SYM` resolve their frames again after `Reset`. `SymbolDownloadMonitor`
  (singleton) feeds `Controls/SymbolDownloadIndicator` in the title bar; its cross
  cancels all PDB searches. Cancelled frames stay cached, so redrawing a row does
  not restart the download; `RetryCancelled` drops them when the user turns on
  `SYM` or opens the call stack window.
- **Settings auto-fix** (#91): `SettingsViewModel.Save` fills `AutoFixes`
  (descriptions from `GetAutoFixes` in `Settings/SettingsViewModel.AutoFix.cs`)
  when validation fails; `FixAndSave` applies every fix and saves again, and the
  settings window shows the list with a **Fix and save** button
  (`OnFixAndSaveClick`). Each `Validate` error that has a safe repair needs a
  matching fix there; an invalid log format regex has none on purpose.
  `Validate` returns `SettingsProblem`s (`Settings/SettingsProblem.cs`: message,
  `SettingsField` and the owning profile / log format / color rule / mapping
  list and item), published as `Problems`; `AutoFixes` are problems as well.
  Clicking one calls `SettingsViewModel.NavigateTo`, which selects the owners and
  raises `NavigationRequested`; `SettingsWindow.OnNavigationRequested` switches
  tabs and focuses the field (log format boxes are found by their
  `Tag="{x:Static settings:SettingsField.*}"`, grid cells via `FocusCell`).
  Clicking a proposed fix calls `ApplyAutoFix`: it finds the fix whose problem
  equals the clicked one (records compare by value), applies it, re-runs
  validation (`Revalidate`, no save) and navigates to the field.
- The app writes diagnostic logs to `%LOCALAPPDATA%\LogGrokX\`.
- Runtime configuration is `%LOCALAPPDATA%\LogGrokX\appsettings.yaml` (watched
  and hot-reloaded). `SettingsFileLocation` in `LogGrokX.Platform` initializes
  the user file from the legacy YAML beside the executable or the bundled
  `appsettings.defaults.yaml`. A malformed file never crashes the app
  (`Settings/ProfileYamlConfigurationSource.cs`): parse/IO failures are logged
  and, on hot reload, the last good configuration is kept (`LastLoadFailed`
  makes `ApplicationSettings.LoadFromFile` skip the reload); at startup the app
  falls back to defaults (#116). The `ChangeToken.OnChange` subscription must be
  stored in `ApplicationSettings._reloadSubscription`: an unreferenced
  registration is collected by the GC and hot reload silently stops working
  (#115, #106). Applying a profile whose log formats are all invalid fails with
  `Profile change failed` and keeps the previous profile. `TryApplyProfile`
  reports a failed attempt through the dialog on every user selection
  (`notify`), while hot-reload applications pass `notify: false` and keep the
  repeated-error suppression (`_lastFailedProfile`); when such a profile is
  the selected one at startup, `MainWindowViewModel.ResolveStartupProfile` skips
  its formats (logging them) and switches to the legacy `Default` (plain text)
  profile without a dialog, so the selector shows the profile actually applied
  (#114). The title-bar profile
  `ComboBox` (`ProfileSelector`) binds `SelectedItem` one-way and applies the
  selection in `MainWindow.OnProfileSelectionChanged` through
  `ProfileSelectorSync.ApplySelection`, which sets the item back to the profile
  that is really applied (matched by reference, else by name): a two-way binding
  leaves the `ComboBox` on the rejected item when the setter reverts.
- **Settings save errors**: `ApplicationSettings.SaveFailed` reports a failed save of a
  single value, and `MainWindowViewModel` shows it. The change still applies until the
  app is closed. The event is raised once until a save succeeds, because zooming saves
  on every step. The settings window shows the error in itself, so
  `SettingsViewModel.Save` turns the event off (`ReportSaveErrors`).
- **Build version** is injected by the `GenerateBuildInfo` / `GenerateAppManifest`
  targets in `LogGrokX.csproj`: they write `BuildInfo.g.cs`, `VersionInfo.g.cs`
  and a version-stamped `LogGrokX.generated.manifest`. The manifest is fed to
  the compiler via `Win32Manifest` (overriding `ApplicationManifest` alone is not
  enough, the SDK snapshots it at evaluation). `LogGrokX.exe --version` prints
  the version and exits before WPF starts; the release workflow smoke-tests it.
- **App icon**: `LogGrokX/app.ico` is a multi-frame icon (white glyph with a thin
  dark outline on a transparent background) set as `ApplicationIcon` and used for
  `Window.Icon` / the title-bar `ui:ImageIcon`. WPF decodes only the **first**
  `.ico` frame (16×16), so for larger renders use `LogGrokX/app-large.png`
  (256×256). Both files are `<Resource>` items.

## Verification

Minimum bar for any change:

```powershell
dotnet build LogGrokX.sln -t:Rebuild
dotnet test LogGrokX.sln
```

Both must succeed with 0 warnings and 0 errors.

CI (`run-tests.yml`) also builds with `-warnaserror`, runs
`dotnet format LogGrokX.sln --verify-no-changes` and fails when a direct or
transitive NuGet package has a known vulnerability (`dotnet restore -warnaserror`).
Run `dotnet format LogGrokX.sln` before committing.
