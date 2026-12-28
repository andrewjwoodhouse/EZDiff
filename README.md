<p align="center">
  <img src="Assets/Square150x150Logo.scale-200.png" alt="EZDiff Icon" width="112" />
</p>

<h1 align="center">EZDiff</h1>

<p align="center">
  <strong>Modern Windows file comparison utility for documents, spreadsheets, tables, images, archives, text, and binary files.</strong>
</p>

<p align="center">
  <a href="LICENSE.md"><img src="https://img.shields.io/badge/License-MIT-green.svg" alt="MIT License" /></a>
  <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20(x64)-0078D4.svg" alt="Windows 10/11 x64" />
  <img src="https://img.shields.io/badge/Built%20with-WinUI%203%20%26%20.NET%2010-512BD4.svg" alt="WinUI 3 & .NET 10" />
</p>

---

## Highlights

- **Clean, Modern Windows Design** — Native Windows 11 look and feel with Light, Dark, and High Contrast themes.
- **Unmistakable Original vs. New Layout** — Displays the **Original** file on the left and the **New** file on the right by default, with color-coded `ORIGINAL` / `NEW` role badges, file metadata, size deltas, SHA-256 checksums, drag-and-drop cards, and one-click file swapping (`Ctrl+Shift+S`).
- **Zero External Format Dependencies** — Every file format parser is implemented directly on .NET 10 and Windows App SDK APIs with strict security bounds (XXE/DTD prohibition, ZIP-bomb decompression caps, and depth/memory limits).

## Supported File Formats

| Format | Extensions | Capabilities |
| :--- | :--- | :--- |
| **Word Documents** | `.docx` | Headings, paragraphs, lists, tables (`Table N · R#`), headers, footers, footnotes, endnotes, comments, tracked-change awareness, and expandable document property diffs. |
| **Excel Workbooks** | `.xlsx` | Multi-sheet extraction, cell coordinates, values, formulas (`[=SUM(...)]`), shared/inline strings, and workbook property diffs. |
| **CSV / TSV Tables** | `.csv`, `.tsv` | RFC 4180 streaming parser with automatic delimiter detection (`,`, `\t`, `;`) and column-header labeled cell diffs. |
| **Visual Images** | `.png`, `.jpg`, `.jpeg`, `.webp`, `.bmp`, `.gif`, `.tif`, `.ico` | **Side by Side**, **3-Pane Pixel Difference Map** (magenta highlights + adjustable tolerance), **Swipe Slider** curtain, and **Overlay (Onion Skin)** opacity blend. |
| **ZIP Archives** | `.zip`, `.msix`, `.nupkg`, `.jar`, `.whl`, `.epub`, `.vsix` | Compares archive central directory entries by path, uncompressed size delta, and CRC-32 checksum without full extraction. |
| **Text & Code** | `.txt`, `.md`, `.json`, `.xml`, `.cs`, `.py`, `.js`, etc. | Integer-interned Myers diff, inline word/token highlighting, move detection (`↕`), ignore whitespace (including blank lines) & case toggles, word wrap, debounced live filter, clickable diff minimap, and `.txt`/`.diff` export. |
| **Binary / Hex** | Any file | Synchronized side-by-side Hex + ASCII byte diffing with offset gutter, per-byte highlights, 8/16-byte rows, changes-only view, and full-file SHA-256 verification. |

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Ctrl + O` | Browse for the **Original** file |
| `Ctrl + Shift + O` | Browse for the **New** file |
| `Ctrl + Shift + S` | Swap Original and New files |
| `Alt + Down` / `F7` | Jump to next difference |
| `Alt + Up` / `Shift + F7` | Jump to previous difference |

## Command-Line Usage

Launch EZDiff directly with one or two file paths from PowerShell or Command Prompt:

```powershell
EZDiff.exe "path\to\original.docx" "path\to\new.docx"
```

## Building from Source

### Prerequisites
- Windows 10 (1809 / 17763+) or Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download) with Windows App SDK support

### Build Commands

```powershell
# Debug build (x64)
dotnet build EZDiff.csproj -c Debug -p:Platform=x64

# Publish release artifacts into publish\:
#   - publish\EZDiff.exe                  (standalone single-file executable)
#   - publish\EZDiff-Setup-1.0.0-x64.exe  (Windows Setup installer)
#   - publish\Samples\                    (sample pairs for all 7 formats)
.\scripts\publish-release.ps1
```

*(Pass `-IncludeMsix` to `scripts/publish-release.ps1` if you also want to generate an `.msix` package. An Inno Setup 6 script is also available in `installer/EZDiff.iss`.)*

## Contributing & Security

- Please read [CONTRIBUTING.md](CONTRIBUTING.md) and our [Code of Conduct](CODE_OF_CONDUCT.md) before opening a pull request.
- To report a security issue privately, see [SECURITY.md](SECURITY.md).
- Release history is tracked in [CHANGELOG.md](CHANGELOG.md).

## License

Copyright (c) 2026 Andrew Woodhouse.

Licensed under the [MIT License](LICENSE.md).
