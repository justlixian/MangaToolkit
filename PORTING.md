# Porting map: Python (PySide6) -> C# (WPF, .NET 10)

Conventions that stay fixed across every batch:

* Three projects. `src/MangaToolkit.Core` (net10.0, no UI), `src/MangaToolkit` (net10.0-windows, WPF, the exe),
  `tests/MangaToolkit.Tests` (net10.0, xUnit, references Core only).
* Root namespace `MangaToolkit`. A Python sub-package becomes a sub-namespace and a same-named folder:
  `cbzmeta/` -> `MangaToolkit.CbzMeta`, `editor/` -> `MangaToolkit.Editor`, `tabs/` -> `MangaToolkit.Tabs`,
  `ui/` -> `MangaToolkit.Ui`. A namespace may span Core and the app (e.g. `Editor`).
* One Python module -> one PascalCase file, one main type of the same name. Functions become static methods.
* Anything that needs no WPF goes in Core, so it can be unit-tested.
* The version lives only in `Directory.Build.props`.
* Single exe: `dotnet publish src/MangaToolkit -c Release -o dist` (self-contained, win-x64, single file).

| Batch | Python | C# | Where |
| --- | --- | --- | --- |
| 1 (done) | `version.py` | `AppVersion.cs` | Core |
| 1 (done) | `util.py` | `Util.cs` | Core |
| 1 (done) | `settings.py` | `Settings.cs` | Core |
| 1 (done) | `safezip.py`, `tests/test_safezip.py` (safezip part), `tests/test_version.py` | `SafeZip.cs`, `SafeZipTests.cs`, `VersionTests.cs` | Core / Tests |
| 2 (done) | `chapterlib.py` | `ChapterLib.cs` | Core |
| 2 (done) | `mangadex.py` | `MangaDex.cs` (HttpClient replaces `requests`) | Core |
| 2 (done) | `difflib.SequenceMatcher` (used by `mangadex.py` and, in batch 3, `matching.py`) | `SequenceMatcher.cs` | Core |
| 2 (done) | zip helpers that Python's `zipfile` gives for free | `ZipTools.cs` | Core |
| 2 (done) | `Util.SplitExt`, `Util.ParseDecimal` (added to `Util.cs`) | | Core |
| 3 (done) | `cbzmeta/constants.py` | `CbzMeta/Constants.cs` (generated from the Python module) | Core |
| 3 (done) | `cbzmeta/filenames.py`, `log.py`, `logic.py`, `matching.py` | `CbzMeta/Filenames.cs`, `Log.cs`, `Logic.cs`, `Matching.cs` | Core |
| 3 (done) | (dicts of strings) | `CbzMeta/Metadata.cs` | Core |
| 3 (done) | `cbzmeta/seriesdb.py` | `CbzMeta/SeriesDb.cs` (class `SeriesDatabase`) + `SqliteDb.cs` | Core |
| 3 (done) | `cbzmeta/comicinfo.py` + the ComicInfo tests from `test_safezip.py` | `CbzMeta/ComicInfo.cs` | Core |
| 3 (done) | `cbzmeta/dump.py` | `CbzMeta/Dump.cs` | Core |
| 3 (done) | `requests.Session` set-up | `HttpFactory.cs` (also used by `MangaDex`) | Core |
| 4 (done) | `theme.py` (palettes, `blend`, `system_theme`) | `Theme.cs` | Core |
| 4 (done) | `theme.py` (`qss()` stylesheet) | `Ui/ThemeResources.cs`, `Themes/Styles.xaml` | App |
| 4 (done) | `ui/icons.py` (the icon table) / (the painting) | `Ui/IconShapes.cs` (Core) / `Ui/Icons.cs` (App) | Core / App |
| 4 (done) | `ui/widgets.py` | `Ui/Widgets.cs`, `Ui/Buttons.cs`, `Ui/Stepper.cs`, `Ui/LogBox.cs` | App |
| 4 (done) | `main.py`, `app.py` | `App.xaml(.cs)`, `MainWindow.xaml(.cs)`, `PageBase.cs`, `WindowGeometry.cs` (Core) | App / Core |
| 4 (done) | placeholders for the five screens | `Tabs/RenamePage.cs`, `Tabs/MissingPage.cs`, `Tabs/CoversPage.cs`, `Editor/EditorPage.cs`, `CbzMeta/MetadataPage.cs` | App |
| 5 (done) | `tabs/rename.py` | `Tabs/RenamePage.cs` (App) + `Tabs/RenameModel.cs` (Core) | App / Core |
| 5 (done) | `tabs/missing.py` | `Tabs/MissingPage.cs` (App) + `Tabs/MissingModel.cs` (Core) | App / Core |
| 5 (done) | `tabs/covers.py` (page, Fix dialog, language dialog) | `Tabs/CoversPage.cs`, `Tabs/CoverDialogs.cs` (App) + `Tabs/CoversModel.cs` (Core) | App / Core |
| 5 (done) | (support the screens need) | `Ui/Support.cs`: `MessagePump`, `SegmentGroup`, `HintBox`, `DialogWindow`, `HexBrushConverter`; table helpers in `Ui/Widgets.cs` | App |
| 6a (done) | `editor/model.py` | `Editor/Model.cs` (`Page`, `PageRules`) | Core |
| 6a (done) | `editor/imaging.py` (pixel maths) | `Editor/Imaging.cs` | Core |
| 6a (done) | `editor/imaging.py` (reading files) | `Editor/ImageLoader.cs` (+ ImageMagick fallback) | App |
| 6a (done) | `editor/grid.py` (geometry, hit-testing, drag rules, thumbnail cache) | `Editor/GridLayout.cs` (`GridLayout`, `ThumbCache`) | Core |
| 6a (done) | `editor/grid.py` (drawing, mouse, thumbnail jobs) | `Editor/PageGrid.cs` | App |
| 6b (done) | `editor/tab.py`: chapter queue, saved options, finding .cbz files | `Editor/ChapterQueue.cs` | Core |
| 6b (done) | `editor/tab.py`: unpacking, nested folders, trash, saving (+ the editor test of `test_safezip.py`) | `Editor/Workspace.cs` | Core |
| 6b (done) | `editor/tab.py`: pages, selection, delete / undo / move, texts | `Editor/EditorModel.cs` | Core |
| 6b (done) | `editor/tab.py`: the screen, keys, background work | `Editor/EditorPage.cs` | App |
| 6b (done) | `editor/panels.py` | `Editor/ChapterList.cs`, `Editor/Panels.cs` (`StatePanel`, `PreviewOverlay`, `HelpMenu`, `Snackbar`) | App |
| 7 (done) | `cbzmeta/page.py`: files, form values, fetching, series, filling, writing, import / undo | `CbzMeta/PageModel.cs` (`MetadataModel`, `MetadataSettings`) | Core |
| 7 (done) | `cbzmeta/page.py`: the screen | `CbzMeta/MetadataPage.cs`, `CbzMeta/FieldRow.cs` | App |
| 7 (done) | `cbzmeta/dialogs.py` (+ Qt's input and button-choice boxes) | `CbzMeta/Dialogs.cs` | App |

How the workers changed shape (the tabs in batch 5 build on this):

* Python's `queue.Queue` of tuples became a sink: `Action<ReportMessage>` for rename/merge, and one
  `MangaDexMessage` record per tuple kind for the Covers workers. Sinks run on the worker's thread, so
  the UI marshals to its own thread (`Dispatcher.Invoke`).
* Python's global `CANCEL` / `SCAN_STOP` events became a `CancellationToken` argument.
* `chapterlib.scan_missing` now returns a `ScanResult` instead of putting one message on a queue.
* The module-level progress counters and sink became a per-run `RunContext`.

Batch 3 design notes:

* **SQLite without a package.** `SqliteDb.cs` is a small P/Invoke wrapper over `winsqlite3.dll`, which ships with
  Windows 10/11 (on other systems it loads `libsqlite3`, which is how the tests run). The exe therefore has no
  runtime NuGet dependency and no native file to bundle. Only `SeriesDatabase` uses it, so switching to
  `Microsoft.Data.Sqlite` later means rewriting this one file. SQL avoids `ON CONFLICT` upserts so older
  Windows builds of SQLite also work.
* **`Metadata`** is a `Dictionary<string, string>` with a `Get(key)` that returns "" for a missing key. The
  nested `all_titles` value that `extract_metadata` put in its result is not produced any more (nothing read
  it); an old saved entry that has one loads it as JSON text.
* **Index cache.** `series_index.cache` is a binary file in a new format (the Python one was a pickle). An old
  cache is simply rebuilt once.
* **Saving aliases is atomic.** If one alias is rejected (a repeated one), nothing changes and `false` is
  returned. The Python version could leave a half-applied change in its open transaction.
* **ComicInfo merge** keeps the old file's content and namespace declarations but not the whitespace between
  its tags.
* **Undo log** is written with `Settings.SaveJson`, so a full disk can no longer fail a write that already succeeded.
* **Search cache.** The "last 1000 searches" cache is cleared whenever the dump is reloaded (Python's was not).
* Python's `ValueError` for empty series names is an `ArgumentException`; `DownloadCancelled` stays a class of that name.

Batch 4 design notes:

* **Qt stylesheet -> WPF styles.** `theme.qss()` became `Themes/Styles.xaml`. Every colour is a `{DynamicResource}`
  brush that `ThemeResources` fills from `Theme.Colors`, and it refills them on every theme switch, so a
  light/dark change restyles the whole window at once. The pill/round button styles are generated from one table
  (kind -> colours); `ThemeResources` creates the matching `Btn.<kind>.*` / `Ico.<kind>.*` brushes.
* **Styled so far:** buttons (6 pill kinds, 4 round kinds, segmented), switch, text box, combo box, progress bar,
  scroll bars, tool tips, the surfaces (card, panel, outlined, help card, chip, snackbar, selection bar, pill),
  text styles. **Still to style, with the screens that use them:** tab control, tree/list views, menus and
  context menus, multi-line text edits, the snackbar's buttons.
* **Names.** WPF already has `Button`, so the Python widgets are `MtButton`, `MtIconButton` and `SegmentButton`
  (`Ui/Buttons.cs`); `Switch` is the `Switch` style on a `ToggleButton`; `card()` is the `Card` class (it has
  no spacing argument: WPF panels have none, children carry their own margins).
* **Icons** are drawn as vectors from `IconShapes`, so the PNG files `ensure_assets()` wrote for the stylesheet
  are not needed. `Widgets.RefreshIcons()` redraws them after a theme switch.
* **Pages.** Each screen derives from `PageBase` (`PageSettings()` replaces `settings()`, `OnTheme()`,
  `Shutdown()`). The five screens are placeholders until their batches; `RenamePage.Running/Closing/Cancel()`
  are there so the window's close-while-merging logic is already in place.
* **Window position** is saved in the same `"WxH+X+Y"` text, but WPF counts device-independent units, not pixels:
  on a display scaled above 100% a position saved by the Python app lands in a slightly different place.
* **Error handling.** Unexpected errors still go to `error.log` and the app keeps running
  (`DispatcherUnhandledException`); the message shows in a dialog until the editor's snackbar is ported.

Batch 5 design notes:

* **Logic in Core, thin pages in WPF.** Everything the three screens decide lives in `Tabs/*Model.cs` and is
  tested: option parsing and clamping, sorting a run's messages into the OK / Problems / Skipped lists (heading once
  per folder), summary and status texts, when a preview can be applied, the Covers row rules (status, match text,
  tints, ticking, fixing, forgetting, sorting, saving `matches.json` / `unresolved.json`), language-code
  validation, and the language list with availability sorting. The pages only build controls and forward events.
* **Covers rows are bindable.** `CoverRow` raises change notifications, so the list shows a tick, a fixed match or a
  new tint without being rebuilt; the page binds straight to the model.
* **Workers talk through a pump.** `MessagePump<T>` replaces the queue + `QTimer` pair: worker threads `Post`, the UI
  thread drains the queue ten times a second. The Missing scan is a single result, delivered with `Dispatcher.InvokeAsync`.
* **Tables** are `ListView` + `GridView` (resizable columns), styled in `Themes/Styles.xaml` along with tabs,
  check boxes, list boxes and context menus.
* **Fix match** looks the pasted MangaDex ID up on a background thread, so the dialog no longer freezes while it waits.
* Python's "Cancelled" flag and `CANCEL` event are the run's `CancellationTokenSource`; closing the window during a
  merge still cancels, waits for the roll-back, then closes.

Batch 6a design notes:

* **Pillow-exact image maths.** The grey conversion, the box-filter resize, the blank/duplicate measures and the
  thumbnail sizing in `Imaging.cs` reproduce Pillow's own algorithms (including its fixed-point arithmetic and its
  rule of doing the vertical pass first when the height shrinks by more than twice as many pixels as the width), and
  were compared byte for byte with Pillow 13 on thousands of random images. Pillow's JPEG "draft" decoding is replaced
  by decoding large pages at a reduced size through Windows (`Imaging.AnalysisSize`), so numbers for big JPEGs can
  differ by a hair; the 2-bit duplicate tolerance and the blank threshold absorb that.
* **Decoding fallback.** `ImageLoader` asks Windows (WIC) first: JPEG, PNG, GIF, BMP, TIFF, WebP, and AVIF when the
  Microsoft AV1/AVIF extensions are installed. If that fails it tries **ImageMagick** (package `Magick.NET-Q8-x64`,
  `Version="14.17.2"` in `MangaToolkit.csproj`), which decodes AVIF and JPEG XL with no Windows extension. The fallback
  adds roughly 25 MB to the exe. Build with `-p:UseMagick=false` to leave it out (`ImageLoader.HasFallback` tells the
  code). The version is pinned; 15.x exists and has not been tried. `.jxl` is still not in the editor's list of page types, as in the
  original; add it to `PageRules.ImageExtensions` to show those pages.
* **The grid** keeps Qt's design: a scroll bar plus a surface that draws only the cards in view. Everything that is
  arithmetic (card sizes, which part of which card is under the pointer, the drop position, auto-scroll, what a click
  does, when a drag starts, name shortening, the 160 MB thumbnail cache) is in `GridLayout`/`ThumbCache` and was
  compared with the original code on thousands of points.
* **Thumbnails** are decoded at the exact size on worker threads (at most CPU count - 1 at a time), transparent pages
  are put on white, and results for a page list that has since been reloaded are thrown away (`Generation`).
* The grid talks to its screen through `IPageGridHost`, which the editor screen implements in the next batch.

Batch 6b design notes:

* **Screen vs rules.** `EditorPage` only builds controls, handles keys and runs background work; opening order,
  selection, undo, moving, the suspect button, unpacking and saving are in Core and unit-tested.
* **Background work.** Unpacking runs on a worker; page analysis on at most two; preview images on at most three.
  A `Generation` counter drops results that arrive after another chapter was opened, and a load token does the same
  for unpacking.
* **Keys** are handled in `OnPreviewKeyDown`, so arrow keys and Delete reach the editor even when a button has focus.
* **Entries that would escape the unpack folder** (`../`) make the chapter fail to open; Python silently renamed them.
* **Saving** still runs on the UI thread, as in the original, with a wait cursor.
* **Error dialog.** Unexpected errors now show in the editor's snackbar (only visible while the Editor screen is open;
  they are always written to `error.log`).

Batch 7 design notes:

* **Same split as the other screens.** `MetadataModel` holds the data and rules and is tested; the page builds
  controls, runs workers and shows messages.
* **Form boxes** grow with `MinLines` / `MaxLines`; the two boxes of a row share its height. AgeRating and Format use a
  new editable combo style (`EditCombo`), and multi-line boxes use `FormBox`.
* **The match drop-down** applies a match when the selection changes. Qt also re-applied when the same entry was
  picked again.
* **Intentional differences:** a match still being looked up is dropped if other files are loaded meanwhile; finding
  files shows the busy bar; a cancelled write lets the files already started finish and counts them; files whose
  pages can't be counted in "Do all" are listed.

Open decisions: none right now.
