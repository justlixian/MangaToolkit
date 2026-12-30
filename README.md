# Manga Toolkit

A Windows desktop app for tidying a manga library of `.cbz` files. One window, five screens, one shared
parent folder. Built with C#, WPF and .NET 10.

A C# port of the original Python/PySide6 app; see [PORTING.md](PORTING.md) for how the two map onto each other.

| Screen | What it does |
| --- | --- |
| **Rename & Merge** | Renames chapter files to `Chapter N.cbz` and merges chapters that were split into parts. Has a dry-run preview and rolls a merge back if it is cancelled. |
| **Find Missing** | Scans each series folder and reports chapter numbers that are missing. |
| **Covers** | Downloads missing volume covers from MangaDex into each series' `Covers` folder, without overwriting existing files. |
| **Editor** | Opens `.cbz` files as a page grid: delete, edit, reorder pages, undo, and save back. |
| **Metadata** | Looks up series info in a local Mangabaka dump and writes `ComicInfo.xml` into each `.cbz`. |

## Using the Metadata screen

1. Get the Mangabaka dump: **Settings > Download / update dump**, or put `series.jsonl` next to the exe yourself.
   The first load builds an index and takes longer than later ones.
2. Open a folder or some files (dragging them onto the screen works too).
3. **Fetch metadata**, then check or edit the fields. Choose *Same metadata for all files* for one series, or
   *Different per file* for a mixed batch.
4. **Insert into CBZs** writes `ComicInfo.xml`. **Undo last write** puts the previous one back.

Downloading the dump and looking up AniList credits need an internet connection; searching the dump does not.

## Build the exe

Needs the .NET 10 SDK. On Windows, double-click `build.bat`, or run:

```bash
dotnet publish src/MangaToolkit/MangaToolkit.csproj -c Release -o dist
```

The result is one self-contained `dist\MangaToolkit.exe` for 64-bit Windows (no .NET install needed on the target
machine). The first build downloads packages from NuGet.

The exe includes ImageMagick (about 25 MB) so the editor can show AVIF pages without the Windows codec extensions.
To leave it out, add `-p:UseMagick=false` to the command above.
GitHub Actions builds it on every push and pull request (`.github/workflows/build.yml`); pushing a tag such
as `v1.0.0` also attaches it to a release.

## Tests

```bash
dotnet test
```

## Releasing

The version lives in one place, `Directory.Build.props`. Change `<Version>`, commit, then tag and push:

```bash
git tag v1.0.1
git push origin v1.0.1
```

The build fails if the tag doesn't match `Directory.Build.props`.

## Safe writes

Every screen that changes a `.cbz` builds the new archive in a hidden temp file next to the original,
checks it (including every CRC), and only then swaps it in. The original is left untouched if the disk is
full, the file is open in another program, the app crashes, or the new archive doesn't pass the check.
The shared code is `SafeZip` in `src/MangaToolkit.Core`, covered by `tests/`.

## Files the app creates

Everything lives next to the exe. If that folder is read-only, `%APPDATA%\MangaToolkit` is used instead.

| File | Purpose |
| --- | --- |
| `config.json` | Settings for every screen |
| `series.jsonl` | The Mangabaka dump (you provide it) |
| `series_index.cache` | Index built from the dump |
| `series.db` | Saved series and their aliases |
| `undo_last.json` | What "Undo last write" restores |
| `cbz_metadata.log`, `error.log` | Logs |

## Project layout

```
MangaToolkit.sln
Directory.Build.props        the version, shared build settings
src/MangaToolkit.Core/       non-UI logic: settings, SafeZip, chapters, MangaDex, metadata
src/MangaToolkit/            the WPF app (-> MangaToolkit.exe)
tests/MangaToolkit.Tests/    xUnit tests (reference Core only)
```

## Credits

Based on:

- [its-Goose/CBZ-Editor](https://github.com/its-Goose/CBZ-Editor): the Editor screen (MIT).
- [gonssalu/mangadex-cover-scraper](https://github.com/gonssalu/mangadex-cover-scraper): the Covers screen (MIT).
- [Ark1369/CBZ-Metadata-Manager](https://github.com/Ark1369/CBZ-Metadata-Manager): the Metadata screen (MIT).

Data and services:

- [MangaBaka](https://mangabaka.org): the series database.
- [MangaDex](https://mangadex.org): cover art.
- [AniList](https://anilist.co): creator credits.

The MIT notices are in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## License

[MIT](LICENSE)
