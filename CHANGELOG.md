# Changelog

All notable changes to **EZDiff** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.0] - 2026-12-28

### Added
- Modern Windows 11 **Fluent 2** WinUI 3 interface with Mica backdrop, Light/Dark/High Contrast themes, custom Fluent 2 app icon, drag-and-drop file cards, and clear **Original (Left)** vs. **New (Right)** role badges.
- **Word Document (`.docx`)** comparison: headings, paragraphs, lists, tables, headers, footers, footnotes, endnotes, comments, and expandable document property differences.
- **Excel Workbook (`.xlsx`)** comparison: sheets, cell coordinates, values, formulas, and workbook property differences.
- **CSV / TSV Table** comparison: RFC 4180 parser with automatic delimiter detection and column-header labeled diffs.
- **Visual Image** comparison (`.png`, `.jpg`, `.webp`, `.bmp`, `.gif`, `.tif`, `.ico`): Side-by-Side, 3-Pane Pixel Difference Map with adjustable tolerance, interactive Swipe Slider curtain, and Onion-Skin Overlay.
- **ZIP Archive** comparison (`.zip`, `.msix`, `.nupkg`, `.jar`, `.whl`, `.epub`, `.vsix`): entry paths, uncompressed size deltas, and CRC-32 checksums.
- **Text & Code** comparison: integer-interned Myers diff, inline word/token highlighting, move detection (`↕`), ignore whitespace (including blank lines) and ignore case toggles, changes-only filter, debounced search, clickable diff minimap, and report export.
- **Binary / Hex** comparison: synchronized side-by-side Hex + ASCII byte diffing with offset gutter, per-byte highlights, 8/16-byte rows, and full-file SHA-256 verification.
- Standalone single-file executable (`EZDiff.exe`) and Windows Setup installer (`EZDiff-Setup-1.0.0-x64.exe`) with sample files across all 7 formats.
- Open-source release under the MIT License (`Copyright (c) 2026 Andrew Woodhouse`).

