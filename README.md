# Vidya Book Transfer

A small Windows desktop tool that moves **one book** from one `.vidya` library to another.
It never edits either file in place by default: the export is a standalone single-book
`.vidya`, and the import writes a new `<target>_merged.vidya`.

This is a C# port of the `vidya_transfer.py` reference tool. Exports and merges are
byte-for-byte compatible with it, including book records, entity columns, BLOBs
(covers, images), URL paths, the FTS search index and the `db_meta` values.

* Windows 10/11, 64-bit
* No telemetry, no network access. Your files stay on this PC.
* English UI, high-DPI aware, drag & drop, progress bar, log window and Cancel.

## Requirements

* [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) to build.
* Windows 10 or 11 to run the app.

## Build and test

```powershell
dotnet restore VidyaBookTransfer.sln
dotnet build VidyaBookTransfer.sln -c Release
dotnet test  VidyaBookTransfer.sln -c Release
```

The tests use the fixture files in `tests\VidyaTransfer.Tests\TestData`. Tests that need
the full 40 MB library are skipped automatically when the file
`C:\Books\_db_good\Lila_Smarana.vidya` is not present. Set `VIDYA_TEST_LIB` to use a
different copy.

## Run the desktop app

```powershell
dotnet run --project src\VidyaTransfer.App
```

Or run the built executable:

```powershell
.\src\VidyaTransfer.App\bin\Release\net8.0-windows\VidyaTransfer.exe
```

### Export tab

1. Choose a `.vidya` library (Browse… or drag the file onto the box).
2. Select the book in the list. The entry count is the whole book subtree.
3. Choose where to save the single-book `.vidya`.

### Import tab

1. Choose the single-book `.vidya` to import.
2. Choose the target library.
3. Select either:
   * **Fill the selected empty placeholder book** – keeps the placeholder's title, slug
     and cover, copies the source short/medium titles only where they are empty, and adds
     a search-index row if the placeholder had none. Tick
     *The placeholder contains a few stub entries* to remove up to 40 stub entries first.
   * **Add as a new book under the selected book** – inserts a brand-new book using the
     source title and slug. A duplicate slug gets `_1`, `_2`, … appended.
4. The result is written to `<target>_merged.vidya` by default. Tick *Overwrite the target*
   to update the target itself; a `target.vidya.bak-YYYYMMDD-HHMMSS` backup is written
   first.

The target library is only read. An existing result file is never replaced unless you
chose overwrite-in-place.

## Command line

The same executable is also a CLI:

```text
VidyaTransfer list   LIB.vidya
VidyaTransfer export LIB.vidya BOOK OUT.vidya
VidyaTransfer import SRC.vidya TARGET.vidya (--into BOOK | --parent ITEM | --after BOOK)
                     [--book BOOK] [-o OUT.vidya] [--replace-stub] [--inplace]
VidyaTransfer gui
```

`BOOK` / `ITEM` is an item id (`41425`) or a url path (`radha-krsna/vk`).

Examples:

```powershell
VidyaTransfer list "C:\Books\Lila_Smarana.vidya"
VidyaTransfer export "C:\Books\Lila_Smarana.vidya" 41425 "C:\Books\vk.vidya"
VidyaTransfer import "C:\Books\vk.vidya" "C:\Books\Lila_Smarana.vidya" `
    --into manjari-seva/vk -o "C:\Books\Lila_Smarana_merged.vidya"
```

Exit codes: `0` success, `1` error (file not found, bad selector, …), `2` usage error
or validation problems.

## Publish a single executable

```powershell
dotnet publish src\VidyaTransfer.App\VidyaTransfer.App.csproj -p:PublishProfile=win-x64
```

The self-contained single file is written to `publish\win-x64\VidyaTransfer.exe`.
Trimming is deliberately disabled; WPF and SQLite reflection are not trim-safe.

## Installer

`installer\VidyaBookTransfer.iss` is an [Inno Setup](https://jrsoftware.org/isinfo.php)
script. Publish first, then compile the script with Inno Setup 7 (or 6.3+):

```powershell
& "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe" installer\VidyaBookTransfer.iss
```

The compiled installer is written to
`publish\installer\VidyaBookTransfer-1.0.0-Setup.exe`. It installs
`VidyaTransfer.exe` under `Program Files\Vidya Book Transfer`, creates a Start-menu
shortcut, and registers an uninstaller. No services, startup entries or telemetry are
added.

## Notes on format compatibility

* Output uses `.vidya` format version 2 and `editor_version=vidya-transfer/1.0`.
* New database rows get fresh ids from `editor_next_item_id`.
* Record types `devanagari`, `bengali`, `wfw-pairs` and `table` keep their own
  `content_tree.type`; everything else becomes `record`.
* BLOBs are copied byte-for-byte.
* The target is copied with SQLite's online backup API, so uncheckpointed WAL content is
  included. Validation checks schema integrity, orphan parents, entity rows, duplicate
  sibling slugs, wfw-pairs JSON, the id counter, FTS integrity and search-index rows for
  the nodes created by the import.
