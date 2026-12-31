# LogGrokX

[![Latest release](https://img.shields.io/github/v/release/zhenyatnk/LogGrokX)](https://github.com/zhenyatnk/LogGrokX/releases/latest)
[![Run Unit tests](https://github.com/zhenyatnk/LogGrokX/actions/workflows/run-tests.yml/badge.svg)](https://github.com/zhenyatnk/LogGrokX/actions/workflows/run-tests.yml)
[![Upload Binaries](https://github.com/zhenyatnk/LogGrokX/actions/workflows/build_upload.yml/badge.svg)](https://github.com/zhenyatnk/LogGrokX/actions/workflows/build_upload.yml)
[![Benchmarks](https://github.com/zhenyatnk/LogGrokX/actions/workflows/benchmarks.yml/badge.svg)](https://github.com/zhenyatnk/LogGrokX/actions/workflows/benchmarks.yml)

A fast WPF log viewer for very large log files. LogGrokX parses structured
log lines with configurable regular expressions, builds in-memory indexes for
columns and fields, and lets you search, filter, colorize and mark lines while
remaining responsive even on multi-gigabyte files.

## Installation

LogGrokX is **Windows-only** (Windows 10 or later) and is published for **x64**
and **x86**. Download the latest build from the
[Releases page](https://github.com/zhenyatnk/LogGrokX/releases/latest).

### Installer (recommended)

| Windows   | File                                |
| --------- | ----------------------------------- |
| 64-bit    | `LogGrokX-<version>-x64-setup.exe`  |
| 32-bit    | `LogGrokX-<version>-x86-setup.exe`  |

The installer is **self-contained** — no .NET runtime needs to be installed — and
offers:

- a Start Menu shortcut and an optional desktop shortcut;
- an optional **.log** file association;
- **Install updates automatically** (checked downloads and installs new versions
  silently on exit; unchecked only notifies — see
  [Automatic updates](./FEATURES.md#-automatic-updates));
- a standard uninstaller in **Add/Remove Programs**.

Setup installs **per-user** by default; choose to install for all users to place
LogGrokX under `Program Files` (this asks for elevation). Upgrading keeps your
existing settings in your Windows user profile.

The interface, settings and installer support English, Russian, German, French,
Spanish, Japanese, Polish and Brazilian Portuguese. A fresh installation uses
the language selected in Setup; portable builds use the system language, falling
back to English. Change it under **Settings -> View -> Language**, then restart.
The choice is saved as `Settings.ViewSettings.Language` (`system`, `en`, `ru`,
`de`, `fr`, `es`, `ja`, `pl`, `pt-BR`) and is preserved on upgrade. Log contents,
field names (including column headers) and configuration keys retain their
original text.

### Portable

No installation needed — extract the archive and run `LogGrokX.exe`.

| Variant                              | 64-bit                                        | 32-bit                                        | Needs .NET runtime |
| ------------------------------------ | --------------------------------------------- | --------------------------------------------- | ------------------ |
| Self-contained (recommended)         | `LogGrokX-<version>-win-x64-selfcontained.zip` | `LogGrokX-<version>-win-x86-selfcontained.zip` | no                 |
| Framework-dependent                  | `LogGrokX-<version>-win-x64-portable.zip`      | `LogGrokX-<version>-win-x86-portable.zip`      | [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) |

Portable builds cannot update themselves: the **Update** button opens the release
page instead of installing silently.

### Verify the download

Every release ships `SHA256SUMS.txt`. Compare the hash of the file you downloaded:

```powershell
Get-FileHash .\LogGrokX-<version>-x64-setup.exe -Algorithm SHA256
```

### Open a log from the command line

```powershell
LogGrokX.exe C:\logs\app.log C:\logs\worker.log
```

## Features

- **Large file support** — files are streamed and indexed in the background
  instead of being loaded into memory; UI virtualization keeps scrolling fast.
- **Configurable log formats** — describe your log layout with named-capture
  .NET regular expressions. Multiple formats can be configured, each with its
  own indexed fields.
- **Big lines** — oversized lines are pruned (truncated with an ellipsis) or
  wrapped into fixed-size chunks (`BigLine` / `BigLineSize`), so a single
  malformed record cannot stall the grid or bury everything around it.
- **Multiline record display limit** — long plain-text records and JSONL records
  (multiple JSON values in one record) show the first `CollapseToLines` lines
  (default 20) and collapse the tail behind `More lines: M`; JSONL tails start
  on a value boundary and hidden values are copied in full without the marker.
  Single JSON/XML fragments are not limited: they are folded to one line by
  default and expand completely. Configure **Settings → View → Lines before
  collapse** or `ViewSettings.CollapseToLines`; changes apply to open documents
  without reopening them, `int.MaxValue` disables the limit, and invalid values
  fall back to 20 (with validation and auto-fix in the settings window).
- **Column / field indexing** — fields declared under `IndexedFields` are
  available as filterable columns and as search facets.
- **Search** — regex search with match-case and regex toggles, a progress
  indicator, result navigation and an autocomplete cache. Search patterns can be
  saved and reused. `Ctrl+F`, `Ctrl+L` or `Alt+D` focuses the editor and selects
  its text; `Alt+X` clears the active search without explicitly moving focus.
  Holding `Alt` previews the term under the pointer, and Alt+click appends it to
  the pattern. Explicit match parts are highlighted brightly while text consumed
  by `.*` is dimmed.
- **Filtering** — filter by indexed column values directly from the grid, with
  removable filter chips.
- **Time filter & timeline** — a minimap/timeline strip (top or bottom) to
  filter by time range (or line numbers when no timestamps are available) and to
  navigate through marked lines. Hovering the strip shows the timestamp under the
  cursor (or the line number) with a vertical guide line. Choose its placement or
  hide it from the title-bar **View** menu.
- **JSON/XML folding** — inline JSON and XML blobs and oversized strings are
  formatted and can be expanded/collapsed inline. Alt+click uses the original
  unformatted substring, and raw-source search matches are highlighted in the
  formatted view. The folding state is shared across the log grid, search results
  and the marked-lines view of the same document. By default, Message reserves a
  fixed folding gutter so expanders do not shift ordinary text; marked-lines whole
  text uses it too, while other columns keep collapsible-only margins. Disable **Settings → View → Fixed folding gutter in
  Message** (`UseMessageFoldingGutter: false`) to restore the legacy Message layout.
- **HEX to text** — cell values that contain HEX-encoded text (UTF-8 or
  UTF-16LE, blocks longer than 64 bits, e.g. `48656C6C6F20776F726C64`, `48 65 6C 6C 6F 20 77 …`,
  `0x48, 0x65, …`; shorter values such as `0x80070005` are treated as numbers) are decoded
  by the same row `BIN` toggle as Base64 (or per cell with "Decode HEX" in the
  context menu), including HEX values inside JSON strings and XML, which keep
  their folding.
- **Color rules** — highlight matching lines and text with rules in
  `appsettings.yaml`; colors adapt to the active theme.
- **Marked lines** — mark interesting lines and browse them in a dedicated view.
  Each file's group has its own **Clear all** button that removes list focus and
  resets only its marks without triggering navigation during the update.
  Arrow keys navigate to the current marked line without `Enter`.
- **Text zoom** — scale log text with `Ctrl` + mouse wheel, `Ctrl` + `+`/`-` or
  the title-bar **View → Text size** menu, and reset with `Ctrl` + `0`; the size
  is persisted in `appsettings.yaml`.
- **Centered navigation** — jumping to a search hit (including `F3`) or a marked
  line centers the target row in the grid.
- **Thread grouping** — group consecutive visible lines that share the same
  `Thread` field, separated by subtle dividers and with the thread value dimmed
  on continuation rows. Rows of threads other than the current line are dimmed;
  search results always include every thread. Toggled from the
  title-bar **View** menu and persisted in `appsettings.yaml`.
- **Text transformations** — rewrite matched fragments of a line before display
  (for example Base64/JSON decoding) via `Transformations`.
- **Base64 decoding** — rows with Base64 that decodes to readable UTF-8 text
  (a whole value or a fragment such as a JWT or `payload=...`), multi-line PEM
  blocks, or plain Base64 DER certificates, public keys and CryptoAPI RSA key
  blobs get a single `BIN` toggle at the right edge of the `Component` column
  (under the pin if there is no `Component` field), so the text does not shift
  and the row does not grow. It shows the decoded content in place: text,
  formatted and foldable JSON, a certificate summary or a hex dump. Values
  inside JSON and XML are unescaped before detection and re-escaped after
  decoding, so the document stays valid and foldable. Per cell, Base64 and PEM
  can also be toggled separately with "Decode Base64" / "Decode PEM" in the
  context menu. Detection is on by default and can be turned off completely or
  per kind (PEM, Base64, HEX) in Settings → View → Binary data detection.
- **Call stack symbols** — call stacks such as
  `0# test_.dll!38B3DC8D-3D1D-FADD-E67B-593D48ABEC14,1!86da0` are resolved to
  function names and source lines through a symbol server and a source server
  configured like in WinDbg (Settings → Symbols): a `SYM` toggle replaces the
  frames in place, and "Show call stack" opens a window with source links and
  a source viewer with C/C++ syntax highlighting. Symbols are loaded only on
  demand, symbol and source paths may contain several elements. The title bar
  shows the download progress with a button to cancel it. Files on network shares
  that a symbol server or a PDB refers to are opened only if the server is listed
  in the symbol or source path.
- **Value mappings** — show a readable meaning next to codes and identifiers:
  a value from a mapping list is displayed as `value(mapping)`, for example
  `0x00001(type 1)` or `0x80070005(E_ACCESSDENIED)`. Lists can be limited to
  specific fields, are case-sensitive or not, are edited in Settings → Value
  mappings and are imported/exported as JSON. Search, filters and indexes still
  work on the original values.
- **XOR-masked logs** — transparently de-obfuscate XOR-encoded log files.
- **Light & dark themes** — switch theme from the title-bar **View → Theme**
  menu; chrome, log colors and search highlighting follow the active theme. The
  window uses solid theme
  colors rather than the Windows 11 Mica material, which is incompatible with
  AvalonDock's auto-hide flyout.
- **Crash dumps** — optional Windows Error Reporting local dumps for diagnostics.
- **Support window** — version, commit, runtime/OS info and links to releases,
  issues and source, a manual update check, plus "copy diagnostics" and "open logs folder"
  (`?` button in the title bar).
- **Automatic updates** — checks GitHub for a new release at most once a day.
  The title-bar indicator shows an available download, download progress or the
  restart action; release notes are shown in a dialog when interactive checks are
  enabled. Modes: do not check, check, or install automatically (Settings,
  installer); a manual check is available in the Support window. Installation
  runs silently when the app is closed, and restart after a downloaded update can
  reopen the current log files. After an update is applied, a **What's new**
  window shows the release notes on the next launch.
- **Multiple documents** — dockable tabs powered by AvalonDock. Open files from
  the command line or by drag & drop, and use the tab context menu to copy a
  path or file name or open the containing folder.
- **Grid conveniences** — horizontal scrolling, auto-width columns, hide/show
  field columns from the header context menu (**Hide column**, the checkable
  **Columns** submenu and **Show all columns**; the line-number and pin columns
  are not hideable), and copy-as-displayed / copy-as-native for whole rows or
  single cells. Enable **Settings → View → Remember column widths between sessions**
  to restore manually resized columns for each log format and the merged view.
  Enabling it keeps open grids unchanged and saves current and future manual
  widths automatically. Other columns still fit their content. This option is off
  by default. Large
  selections, including `Ctrl+A`, are stored as compact ranges and processed in
  cancellable batches; operations longer than one second show a floating,
  non-focusable progress card with localized operation titles and Cancel (also
  available via `Esc`). Focus loss does not interrupt the operation or hide it.
  Cancelling mark toggling restores rows already changed through a separate,
  range-based rollback operation, which can also be cancelled and does not
  retain a reference to every changed row. Closing a document cancels
  its own list operations before the next row is fetched; merged operations are
  cancelled when any source closes. Copying during a merged rebuild keeps reading
  the original collection snapshot. Grid resets do not rematerialize all selected
  rows. Cancelling a marked-lines refresh keeps the
  previous published list intact.
  Oversized clipboard text can be saved to a file instead.
- **Settings** — a tabbed settings window (View, Profiles, Value mappings,
  Symbols, Debug), with Colors and Log formats grouped under Profiles. Most
  changes apply without a restart and mirror `appsettings.yaml`.
- **Interface languages** — English, Russian, German, French, Spanish,
  Japanese, Polish and Brazilian Portuguese, plus a system-language option.
  Select a language in Settings → View, save and restart.
- **Configuration profiles** — named sets of log formats and color rules,
  managed in Settings → Profiles and switched from the title bar for all open
  logs. Fresh configurations include Classic, Venn and Plain text profiles.
- **Merged files view** — combine several opened logs into one time-ordered grid.
  Columns are aligned across different log formats, rows are tinted per source,
  and search, time-range filtering, thread grouping, JSON folding and marking
  all work as in a single document. Toggled from the title-bar **View** menu or
  Settings and enabled only for the current session.

### Feature guides

In-depth walkthroughs with Full HD screenshots, business context and code
snippets for every feature live in [FEATURES.md](./FEATURES.md):

- [⚡ Large file support](./FEATURES.md#-large-file-support)
- [🧩 Configurable log formats](./FEATURES.md#-configurable-log-formats)
- [📊 Column and field indexing](./FEATURES.md#-column-and-field-indexing)
- [🔍 Search](./FEATURES.md#-regex-search)
- [🧾 Filtering](./FEATURES.md#-filtering)
- [⏳ Time filter and timeline](./FEATURES.md#-time-filter-and-timeline)
- [📦 JSON/XML folding](./FEATURES.md#-jsonxml-folding)
- [🔣 HEX to text](./FEATURES.md#-hex-to-text)
- [🎨 Color rules](./FEATURES.md#-color-rules)
- [📌 Marked lines](./FEATURES.md#-marked-lines)
- [🔠 Text zoom](./FEATURES.md#-text-zoom)
- [🎯 Centered navigation](./FEATURES.md#-centered-navigation)
- [🧵 Thread grouping](./FEATURES.md#-thread-grouping)
- [🔁 Text transformations](./FEATURES.md#-text-transformations)
- [🔓 Base64 and PEM decoding](./FEATURES.md#-base64-and-pem-decoding)
- [🧷 Call stack symbols](./FEATURES.md#-call-stack-symbols)
- [🏷️ Value mappings](./FEATURES.md#️-value-mappings)
- [🔐 XOR-masked logs](./FEATURES.md#-xor-masked-logs)
- [🧱 Big lines](./FEATURES.md#-big-lines)
- [📏 Multiline record limit](./FEATURES.md#-multiline-record-limit)
- [📑 Files and documents](./FEATURES.md#-files-and-documents)
- [🧭 Grid behaviour](./FEATURES.md#-grid-behaviour)
- [⚙️ Settings](./FEATURES.md#️-settings)
- [🌐 Interface languages](./FEATURES.md#-interface-languages)
- [🗂️ Configuration profiles](./FEATURES.md#️-configuration-profiles)
- [🌗 Light and dark themes](./FEATURES.md#-light-and-dark-themes)
- [🩺 Crash dumps](./FEATURES.md#-crash-dumps)
- [🛟 Support window](./FEATURES.md#-support-window)
- [🧬 Merged files view](./FEATURES.md#-merged-files-view)
- [🔄 Automatic updates](./FEATURES.md#-automatic-updates)

## Requirements

### To run

- Windows 10 or later (x64 or x86).
- The **installer** and the **self-contained** portable ZIPs bundle the .NET
  runtime, so nothing else is required.
- The **framework-dependent** portable ZIPs need the
  [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

### To build from source

- .NET SDK 10.0.100 or later (pinned by `global.json`)
- Visual Studio 2022+ or the .NET CLI

## Building

```powershell
dotnet restore
dotnet build LogGrokX.sln --configuration Release
```

The build output is written to `bin\Release\`. Run the application with:

```powershell
dotnet run --project LogGrokX\LogGrokX.csproj
```

## Testing

The solution contains two test projects: `LogGrokX.Tests` and
`LogGrokX.Data.Tests`.

```powershell
dotnet test LogGrokX.sln
```

## Benchmarks

Benchmarks for the core data layer and text processing live in `LogGrokX.Benchmarks` and are
powered by [BenchmarkDotNet](https://github.com/dotnet/BenchmarkDotNet). The
suite covers line parsing (`LineParsingBenchmark`), stream loading
(`LoaderBenchmark`), loading with indexing (`LoadPipelineBenchmark`, `ParallelLoadBenchmark`), reading and
paging of lines (`LineFetchBenchmark`, `IndexedLinesProviderBenchmark`), search
(`SearchBenchmark`, `MergedSearchBenchmark`), JSON formatting (`StructuredTextBenchmark`), decoding and
value mapping (`ValueDecodingBenchmark`) and the merge core (`MergeBenchmark`:
`MergedLineOrder.Build`, `MergedLineOrder.BuildTimeIndex`,
`TimeIndex.FindLineRange`).

```powershell
dotnet run --project LogGrokX.Benchmarks -c Release
```

Pass `--list flat` to list the benchmarks, `--filter` to select a subset, or
`--job Dry` for a quick smoke run. Reports are written to
`BenchmarkDotNet.Artifacts/`.

A smoke run executes on every push and pull request. The nightly **Benchmarks**
workflow runs the full suite only when the branch has changed since the last
successful run, and uploads the reports as a build artifact. The run summary
compares them with the previous results: a benchmark that became more than 20%
slower or allocates over 5% more memory is reported as a warning. Timings are not
judged when the runner has a different processor.

## Support

The **Support** window (the `?` button in the title bar) shows the application
version, git commit and branch, .NET runtime, OS and CPU architecture. From
there you can check for updates, open the latest release, report an issue, view the source, copy
the diagnostics block to the clipboard, or open the log folder at
`%LOCALAPPDATA%\LogGrokX\`.

## Project layout

| Project              | Description                                                       |
| -------------------- | ----------------------------------------------------------------- |
| `LogGrokX`        | WPF application: views, view models, controls, theming.           |
| `LogGrokX.Data`   | Platform-agnostic core: stream loading, line parsing, indexes, search, virtualization. |
| `LogGrokX.Platform` | Platform-neutral service contracts and release DTOs, without WPF dependencies. |
| `LogGrokX.Tests`  | Tests for the UI layer.                                           |
| `LogGrokX.Data.Tests` | Tests for the core data layer.                                |
| `LogGrokX.Benchmarks` | BenchmarkDotNet benchmarks for the core data layer and text processing. |

The UI is built on [WPF-UI](https://github.com/lepoco/wpfui) (Fluent controls
and theming) with [AvalonDock](https://github.com/Dirkster99/AvalonDock) for
docking.

### `LogGrokX.Data`

- `Loader` / `LoaderImpl` — buffered, line-aware stream reader.
- `RegexBasedLineParser` — parses lines using the configured log formats.
- `IndexTree`, `LineIndex`, `SearchLineIndex` — in-memory indexes and
  search-result to source-line mapping.
- `Search` / `Pipeline` — asynchronous regex search pipeline.
- `Virtualization` — `IItemProvider`/`VirtualList` abstractions consumed by the UI.
- `MergedLineOrder`, `MergeSource`, `MergedLineRef` — k-way, time-ordered merge
  of several parsed logs.
- `TimeIndex` — normalized, day-aware timestamps with monotonic bounds and range
  lookup, shared by the single-log and merged timelines.

## Configuration

Installed and portable builds use `%LOCALAPPDATA%\LogGrokX\appsettings.yaml`.
On first launch, LogGrokX copies a legacy `appsettings.yaml` from beside the
executable if one is present. Otherwise it copies the bundled defaults.
If the file already exists in AppData, LogGrokX keeps it on upgrade.
The app watches the user file and reloads changes at runtime. Open it with
**Settings → Open appsettings.yaml**.

```yaml
Settings:
  DebugSettings:
    EnableCrashDumps: false
    MaxDumpsCount: 10

  ColorSettings:
    Rules:
      - RegexString: \tERR\t
        ForegroundColor: Red
      - RegexString: (?i)fatal
        BackgroundColor: "#FFCD5C5C"

  ViewSettings:
    # Interface language; save and restart after changing
    Language: system
    # BigLine: prune|break
    BigLine: prune
    BigLineSize: 4096
    # Lines shown before a multiline record tail collapses (plain text and JSONL)
    CollapseToLines: 20
    # Log text size in points; adjustable from the UI (Ctrl+wheel / Ctrl+0)
    LogFontSize: 12
    # Group consecutive lines that share the same Thread field
    GroupByThread: false
    # Draw horizontal separators between thread groups
    ShowThreadGroupSeparators: true
    # Fixed folding gutter in Message; false restores collapsible-only margins
    UseMessageFoldingGutter: true
    # Binary data detection (BIN): DetectBinary turns it off completely,
    # the other keys select the kinds
    DetectBinary: true
    DetectPem: true
    DetectBase64: true
    DetectHex: true
    # Updates: disabled | check (notify about a new version) | install (install silently on exit)
    UpdateMode: check
    # Show update availability, download progress and restart action in the title bar
    ShowUpdateIndicator: true

  # Shown as value(mapping); Fields empty = every field
  ValueMappings:
    - Name: Types
      Enabled: true
      IgnoreCase: true
      Fields:
        - Message
      Items:
        - Value: 0x00001
          Mapping: type 1

  LogFormats:
    - Regex: ^(?<Time>\d{4}-\d{2}-\d{2}\s[^\s]+)\s+(?<Level>[^\s]+)\s+(?<Thread>[^\s]+)\s+(?<Component>[^\s]+)\s+(?<Message>.*)
      IndexedFields:
        - Level
        - Thread
        - Component
```

### Log format options

The example above uses the legacy shared format and color sections, which remain
supported as the **Default** profile. Named profiles store these sections under
`Settings.Profiles`; `Settings.SelectedProfile` selects the active one. See
[Configuration profiles](./FEATURES.md#️-configuration-profiles) for a complete
example and switching behaviour.

| Option            | Description                                                        |
| ----------------- | ------------------------------------------------------------------ |
| `Regex`           | Named-capture regex describing one logical log line.               |
| `IndexedFields`   | Capture group names exposed as indexed/filterable columns.         |
| `Transformations` | Ordered rewrite rules applied to matched line fragments.           |
| `XorMask`         | XOR mask used to decode encrypted log files.                       |

## Privacy

LogGrokX has no telemetry and does not upload log files. It connects to other systems
only in these cases:

- **Updates.** By default, LogGrokX automatically checks GitHub for a new version once
  a day. If GitHub cannot be reached, it retries every hour while running. It downloads
  a new version if you request it or enable automatic installation.
  Turn checks off in **Settings → View → Automatic updates**. GitHub receives
  standard connection data, such as your IP address; see the
  [GitHub Privacy Statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement).
- **Call stack symbols.** When you resolve a call stack, LogGrokX requests symbol and
  source files from the servers set in **Settings → Symbols** or `_NT_SYMBOL_PATH`, and
  from source servers referenced by the symbol files. Those servers receive the names
  and identifiers needed to find the files.

## Downloads

Build artifacts are produced by the **Upload Binaries** workflow and attached to
the workflow run under `LogGrokX-build-<run_number>`.

Tagged releases are published by the **Release** workflow, which runs on `v*`
tags (or manually via `workflow_dispatch` with a version input). It runs the
tests, publishes self-contained and framework-dependent builds for x64 and x86,
builds Inno Setup installers, optionally signs them, and attaches the installers,
portable ZIPs and `SHA256SUMS.txt` to a GitHub Release. Installed copies use
these assets for automatic updates; the installer's **Install updates
automatically** option sets `UpdateMode: install` (unchecked — `UpdateMode: check`).

When the `CODESIGN_CERTIFICATE` (Base64 PFX) and `CODESIGN_CERTIFICATE_PASSWORD`
secrets are set, the workflow signs `LogGrokX.exe` before packaging, then Inno
Setup signs the installer and uninstaller. Without them the release is unsigned.

## License

LogGrokX is based on [LogGrokCore](https://github.com/pekabon/LogGrokCore) and is
released under the [MIT License](LICENSE). The bundled JetBrains Mono font is
distributed under the SIL Open Font License 1.1.
