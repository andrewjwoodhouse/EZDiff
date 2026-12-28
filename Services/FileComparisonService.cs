// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Text;
using EZDiff.Models;

namespace EZDiff.Services;

public static class FileComparisonService
{
    public static async Task<ComparisonResult> CompareAsync(
        string originalPath,
        string newPath,
        ComparisonOptions options,
        FileMetadata? cachedOriginalMeta = null,
        FileMetadata? cachedNewMeta = null,
        CancellationToken cancellationToken = default)
    {
        Stopwatch sw = Stopwatch.StartNew();

        Task<FileMetadata> origTask = GetFreshMetadataAsync(originalPath, cachedOriginalMeta, cancellationToken);
        Task<FileMetadata> newTask = GetFreshMetadataAsync(newPath, cachedNewMeta, cancellationToken);
        await Task.WhenAll(origTask, newTask);

        FileMetadata originalMeta = origTask.Result;
        FileMetadata newMeta = newTask.Result;

        bool areBytesIdentical = originalMeta.SizeBytes == newMeta.SizeBytes
            && string.Equals(originalMeta.Sha256Full, newMeta.Sha256Full, StringComparison.OrdinalIgnoreCase);

        (ComparisonMode effectiveMode, string? bannerNote) = ResolveMode(options.RequestedMode, originalMeta, newMeta);

        if (effectiveMode == ComparisonMode.Docx)
        {
            return await CompareDocxAsync(originalPath, newPath, originalMeta, newMeta, options, areBytesIdentical, bannerNote, sw, cancellationToken);
        }

        if (effectiveMode == ComparisonMode.Xlsx)
        {
            return await CompareXlsxAsync(originalPath, newPath, originalMeta, newMeta, options, areBytesIdentical, bannerNote, sw, cancellationToken);
        }

        if (effectiveMode == ComparisonMode.Csv)
        {
            return await CompareCsvAsync(originalPath, newPath, originalMeta, newMeta, options, areBytesIdentical, bannerNote, sw, cancellationToken);
        }

        if (effectiveMode == ComparisonMode.Archive)
        {
            return await CompareArchiveAsync(originalPath, newPath, originalMeta, newMeta, options, areBytesIdentical, bannerNote, sw, cancellationToken);
        }

        if (effectiveMode == ComparisonMode.Image)
        {
            return await CompareImageAsync(originalPath, newPath, originalMeta, newMeta, options, areBytesIdentical, bannerNote, sw, cancellationToken);
        }

        if (effectiveMode == ComparisonMode.Text)
        {
            return await CompareTextAsync(originalPath, newPath, originalMeta, newMeta, options, areBytesIdentical, bannerNote, sw, cancellationToken);
        }

        // Binary / Hex comparison
        originalMeta.SummaryDetail = $"{originalMeta.FormattedSize} · Binary";
        newMeta.SummaryDetail = $"{newMeta.FormattedSize} · Binary";

        (List<BinaryDiffRow> binaryRows, DiffStatistics binaryStats, List<int> binaryChunks, bool isTruncated) =
            await BinaryDiffService.DiffFilesAsync(originalPath, newPath, options.BinaryBytesPerRow, cancellationToken);

        string? binaryNote = bannerNote;
        if (isTruncated)
        {
            binaryNote = CombineNotes(binaryNote,
                $"Interactive hex view shows the first {FileMetadata.FormatByteSize(BinaryDiffService.MaxInteractiveBinaryBytes)}. Full-file SHA-256 hashes are still compared across all bytes.");
        }

        sw.Stop();
        return new ComparisonResult
        {
            OriginalFile = originalMeta,
            NewFile = newMeta,
            RequestedMode = options.RequestedMode,
            EffectiveMode = ComparisonMode.Binary,
            AreBytesIdentical = areBytesIdentical,
            AreContentsIdentical = areBytesIdentical,
            BinaryRows = binaryRows,
            Stats = binaryStats,
            ChangeChunkRowIndices = binaryChunks,
            ElapsedMilliseconds = sw.ElapsedMilliseconds,
            InfoBannerMessage = binaryNote,
            IsBinaryTruncated = isTruncated,
            BinaryComparedLimitBytes = BinaryDiffService.MaxInteractiveBinaryBytes
        };
    }

    private static Task<ComparisonResult> CompareDocxAsync(
        string originalPath, string newPath,
        FileMetadata originalMeta, FileMetadata newMeta,
        ComparisonOptions options, bool areBytesIdentical, string? bannerNote,
        Stopwatch sw, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            DocxDocumentContent origDoc = DocxExtractorService.Extract(originalPath, cancellationToken);
            DocxDocumentContent newDoc = DocxExtractorService.Extract(newPath, cancellationToken);

            originalMeta.SummaryDetail = FormatDocxSummary(origDoc);
            newMeta.SummaryDetail = FormatDocxSummary(newDoc);

            List<TextDiffService.DiffLineInput> origInputs = BlocksToDiffInputs(origDoc.Blocks);
            List<TextDiffService.DiffLineInput> newInputs = BlocksToDiffInputs(newDoc.Blocks);

            (List<TextDiffRow> rows, DiffStatistics stats, List<int> chunks) =
                TextDiffService.Diff(origInputs, newInputs, options.IgnoreWhitespace, options.IgnoreCase, cancellationToken);

            List<MetadataDiffItem> propDiffs = DocxExtractorService.CompareProperties(origDoc.Properties, newDoc.Properties);

            string? infoMsg = bannerNote;
            if (origDoc.HasTrackedChanges || newDoc.HasTrackedChanges)
            {
                infoMsg = CombineNotes(infoMsg, "One or both Word documents contain tracked changes; current accepted text is displayed.");
            }

            if (!areBytesIdentical && stats.TotalDifferences == 0 && propDiffs.Count == 0)
            {
                infoMsg = CombineNotes(infoMsg, "Extracted text and properties are identical, though underlying .docx binary archive bytes differ. Switch to Archive or Binary / Hex mode to inspect raw contents.");
            }

            sw.Stop();
            return new ComparisonResult
            {
                OriginalFile = originalMeta,
                NewFile = newMeta,
                RequestedMode = options.RequestedMode,
                EffectiveMode = ComparisonMode.Docx,
                AreBytesIdentical = areBytesIdentical,
                AreContentsIdentical = stats.TotalDifferences == 0 && propDiffs.Count == 0,
                TextRows = rows,
                DocxPropertyDiffs = propDiffs,
                Stats = stats,
                ChangeChunkRowIndices = chunks,
                ElapsedMilliseconds = sw.ElapsedMilliseconds,
                InfoBannerMessage = infoMsg
            };
        }, cancellationToken);
    }

    private static Task<ComparisonResult> CompareXlsxAsync(
        string originalPath, string newPath,
        FileMetadata originalMeta, FileMetadata newMeta,
        ComparisonOptions options, bool areBytesIdentical, string? bannerNote,
        Stopwatch sw, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            XlsxWorkbookContent origWb = XlsxExtractorService.Extract(originalPath, cancellationToken);
            XlsxWorkbookContent newWb = XlsxExtractorService.Extract(newPath, cancellationToken);

            originalMeta.SummaryDetail = $"{origWb.SheetCount} {(origWb.SheetCount == 1 ? "sheet" : "sheets")}, {origWb.TotalRowCount:N0} rows · Excel (.xlsx)";
            newMeta.SummaryDetail = $"{newWb.SheetCount} {(newWb.SheetCount == 1 ? "sheet" : "sheets")}, {newWb.TotalRowCount:N0} rows · Excel (.xlsx)";

            List<TextDiffService.DiffLineInput> origInputs = BlocksToDiffInputs(origWb.Blocks);
            List<TextDiffService.DiffLineInput> newInputs = BlocksToDiffInputs(newWb.Blocks);

            (List<TextDiffRow> rows, DiffStatistics stats, List<int> chunks) =
                TextDiffService.Diff(origInputs, newInputs, options.IgnoreWhitespace, options.IgnoreCase, cancellationToken);

            List<MetadataDiffItem> propDiffs = DocxExtractorService.CompareProperties(origWb.Properties, newWb.Properties);

            string? infoMsg = bannerNote;
            if (!areBytesIdentical && stats.TotalDifferences == 0 && propDiffs.Count == 0)
            {
                infoMsg = CombineNotes(infoMsg, "Extracted sheet cells, formulas, and properties are identical, though underlying .xlsx archive bytes differ. Switch to Archive or Binary / Hex mode to inspect raw contents.");
            }

            sw.Stop();
            return new ComparisonResult
            {
                OriginalFile = originalMeta,
                NewFile = newMeta,
                RequestedMode = options.RequestedMode,
                EffectiveMode = ComparisonMode.Xlsx,
                AreBytesIdentical = areBytesIdentical,
                AreContentsIdentical = stats.TotalDifferences == 0 && propDiffs.Count == 0,
                TextRows = rows,
                DocxPropertyDiffs = propDiffs,
                Stats = stats,
                ChangeChunkRowIndices = chunks,
                ElapsedMilliseconds = sw.ElapsedMilliseconds,
                InfoBannerMessage = infoMsg
            };
        }, cancellationToken);
    }

    private static Task<ComparisonResult> CompareCsvAsync(
        string originalPath, string newPath,
        FileMetadata originalMeta, FileMetadata newMeta,
        ComparisonOptions options, bool areBytesIdentical, string? bannerNote,
        Stopwatch sw, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            CsvDiffService.CsvParseResult origCsv = CsvDiffService.ParseFile(originalPath, cancellationToken);
            CsvDiffService.CsvParseResult newCsv = CsvDiffService.ParseFile(newPath, cancellationToken);

            bool isTruncated = origCsv.IsTruncated || newCsv.IsTruncated;
            string origDelim = origCsv.Delimiter == '\t' ? "TSV" : "CSV";
            string newDelim = newCsv.Delimiter == '\t' ? "TSV" : "CSV";

            originalMeta.SummaryDetail = $"{origCsv.Rows.Count:N0} rows · {origDelim} · {origCsv.EncodingName}";
            newMeta.SummaryDetail = $"{newCsv.Rows.Count:N0} rows · {newDelim} · {newCsv.EncodingName}";

            List<TextDiffService.DiffLineInput> origInputs = CsvDiffService.BuildFormattedTableLines(origCsv);
            List<TextDiffService.DiffLineInput> newInputs = CsvDiffService.BuildFormattedTableLines(newCsv);

            (List<TextDiffRow> rows, DiffStatistics stats, List<int> chunks) =
                TextDiffService.Diff(origInputs, newInputs, options.IgnoreWhitespace, options.IgnoreCase, cancellationToken);

            string? infoMsg = bannerNote;
            if (isTruncated)
            {
                infoMsg = CombineNotes(infoMsg, $"Large CSV truncated to {CsvDiffService.MaxInteractiveCsvRows:N0} rows. Full-file SHA-256 hashes still cover all bytes.");
            }
            else if (!areBytesIdentical && stats.TotalDifferences == 0)
            {
                infoMsg = CombineNotes(infoMsg, "Table values match under current options, though raw file bytes differ (e.g., quoting, delimiter, or line endings). Switch to Text or Binary mode to inspect raw lines.");
            }

            sw.Stop();
            return new ComparisonResult
            {
                OriginalFile = originalMeta,
                NewFile = newMeta,
                RequestedMode = options.RequestedMode,
                EffectiveMode = ComparisonMode.Csv,
                AreBytesIdentical = areBytesIdentical,
                AreContentsIdentical = !isTruncated && stats.TotalDifferences == 0,
                TextRows = rows,
                Stats = stats,
                ChangeChunkRowIndices = chunks,
                ElapsedMilliseconds = sw.ElapsedMilliseconds,
                InfoBannerMessage = infoMsg,
                IsTextTruncated = isTruncated
            };
        }, cancellationToken);
    }

    private static Task<ComparisonResult> CompareArchiveAsync(
        string originalPath, string newPath,
        FileMetadata originalMeta, FileMetadata newMeta,
        ComparisonOptions options, bool areBytesIdentical, string? bannerNote,
        Stopwatch sw, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            (List<TextDiffRow> rows, DiffStatistics stats, List<int> chunks, int origCount, int newCount, bool isTruncated) =
                ArchiveDiffService.DiffArchives(originalPath, newPath, cancellationToken);

            originalMeta.SummaryDetail = $"{origCount:N0} entries · ZIP Archive";
            newMeta.SummaryDetail = $"{newCount:N0} entries · ZIP Archive";

            string? infoMsg = bannerNote;
            if (isTruncated)
            {
                infoMsg = CombineNotes(infoMsg, $"Archive listing capped at {ArchiveDiffService.MaxArchiveEntries:N0} entries.");
            }
            else if (!areBytesIdentical && stats.TotalDifferences == 0)
            {
                infoMsg = CombineNotes(infoMsg, "All archive entries have identical paths, sizes, and CRC-32 checksums, though ZIP container metadata (timestamps/compression) differs.");
            }

            sw.Stop();
            return new ComparisonResult
            {
                OriginalFile = originalMeta,
                NewFile = newMeta,
                RequestedMode = options.RequestedMode,
                EffectiveMode = ComparisonMode.Archive,
                AreBytesIdentical = areBytesIdentical,
                AreContentsIdentical = !isTruncated && stats.TotalDifferences == 0,
                TextRows = rows,
                Stats = stats,
                ChangeChunkRowIndices = chunks,
                ElapsedMilliseconds = sw.ElapsedMilliseconds,
                InfoBannerMessage = infoMsg,
                IsTextTruncated = isTruncated
            };
        }, cancellationToken);
    }

    private static async Task<ComparisonResult> CompareImageAsync(
        string originalPath, string newPath,
        FileMetadata originalMeta, FileMetadata newMeta,
        ComparisonOptions options, bool areBytesIdentical, string? bannerNote,
        Stopwatch sw, CancellationToken cancellationToken)
    {
        ImageDiffData imgData = await ImageDiffService.CompareImagesAsync(
            originalPath,
            newPath,
            options.ImagePixelTolerance,
            cancellationToken);

        originalMeta.SummaryDetail = $"{imgData.OriginalWidth}×{imgData.OriginalHeight} px · {originalMeta.FormatBadge}";
        newMeta.SummaryDetail = $"{imgData.NewWidth}×{imgData.NewHeight} px · {newMeta.FormatBadge}";

        string? infoMsg = bannerNote;
        if (!imgData.DimensionsMatch)
        {
            infoMsg = CombineNotes(infoMsg,
                $"Image dimensions differ ({imgData.OriginalWidth}×{imgData.OriginalHeight} vs. {imgData.NewWidth}×{imgData.NewHeight}). Images are aligned top-left on a {imgData.CanvasWidth}×{imgData.CanvasHeight} canvas.");
        }
        else if (!areBytesIdentical && imgData.ChangedPixelCount == 0)
        {
            infoMsg = CombineNotes(infoMsg, "Decoded image pixels are identical under the current tolerance, though encoded file bytes or metadata differ.");
        }

        sw.Stop();
        return new ComparisonResult
        {
            OriginalFile = originalMeta,
            NewFile = newMeta,
            RequestedMode = options.RequestedMode,
            EffectiveMode = ComparisonMode.Image,
            AreBytesIdentical = areBytesIdentical,
            AreContentsIdentical = imgData.ChangedPixelCount == 0 && imgData.DimensionsMatch,
            ImageDiff = imgData,
            Stats = new DiffStatistics
            {
                ModifiedCount = imgData.ChangedPixelCount > 0 ? 1 : 0,
                DifferingBytes = imgData.ChangedPixelCount,
                TotalBytesCompared = imgData.TotalPixelCount
            },
            ElapsedMilliseconds = sw.ElapsedMilliseconds,
            InfoBannerMessage = infoMsg
        };
    }

    private static Task<ComparisonResult> CompareTextAsync(
        string originalPath, string newPath,
        FileMetadata originalMeta, FileMetadata newMeta,
        ComparisonOptions options, bool areBytesIdentical, string? bannerNote,
        Stopwatch sw, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            (string[] origLines, string origEnc, bool origTruncated) = FileDetectorService.ReadAllTextLines(originalPath, cancellationToken);
            (string[] newLines, string newEnc, bool newTruncated) = FileDetectorService.ReadAllTextLines(newPath, cancellationToken);

            bool isTextTruncated = origTruncated || newTruncated;
            originalMeta.SummaryDetail = $"{origLines.Length:N0}{(origTruncated ? "+" : "")} lines · {origEnc}";
            newMeta.SummaryDetail = $"{newLines.Length:N0}{(newTruncated ? "+" : "")} lines · {newEnc}";

            List<TextDiffService.DiffLineInput> origInputs = new(origLines.Length);
            for (int i = 0; i < origLines.Length; i++) origInputs.Add(new TextDiffService.DiffLineInput(origLines[i]));

            List<TextDiffService.DiffLineInput> newInputs = new(newLines.Length);
            for (int i = 0; i < newLines.Length; i++) newInputs.Add(new TextDiffService.DiffLineInput(newLines[i]));

            (List<TextDiffRow> rows, DiffStatistics stats, List<int> chunks) =
                TextDiffService.Diff(origInputs, newInputs, options.IgnoreWhitespace, options.IgnoreCase, cancellationToken);

            string? infoMsg = bannerNote;
            if (isTextTruncated)
            {
                infoMsg = CombineNotes(infoMsg,
                    $"Large text file truncated to the interactive limit ({FileDetectorService.MaxInteractiveTextLines:N0} lines / 64 MB). Full-file SHA-256 hashes still cover all bytes.");
            }
            else if (!areBytesIdentical && stats.TotalDifferences == 0)
            {
                infoMsg = CombineNotes(infoMsg, "Text content matches under current comparison options, though raw file bytes differ (e.g., line endings, encoding, or ignored whitespace/case). Switch to Binary / Hex mode to inspect raw bytes.");
            }

            sw.Stop();
            return new ComparisonResult
            {
                OriginalFile = originalMeta,
                NewFile = newMeta,
                RequestedMode = options.RequestedMode,
                EffectiveMode = ComparisonMode.Text,
                AreBytesIdentical = areBytesIdentical,
                AreContentsIdentical = !isTextTruncated && stats.TotalDifferences == 0,
                TextRows = rows,
                Stats = stats,
                ChangeChunkRowIndices = chunks,
                ElapsedMilliseconds = sw.ElapsedMilliseconds,
                InfoBannerMessage = infoMsg,
                IsTextTruncated = isTextTruncated
            };
        }, cancellationToken);
    }

    private static List<TextDiffService.DiffLineInput> BlocksToDiffInputs(List<DocxBlock> blocks)
    {
        List<TextDiffService.DiffLineInput> inputs = new(blocks.Count);
        for (int i = 0; i < blocks.Count; i++)
        {
            DocxBlock b = blocks[i];
            inputs.Add(new TextDiffService.DiffLineInput(b.Text, b.SectionTag, b.IsHeading));
        }
        return inputs;
    }

    private static Task<FileMetadata> GetFreshMetadataAsync(
        string filePath,
        FileMetadata? cached,
        CancellationToken cancellationToken)
    {
        if (cached is not null)
        {
            FileInfo info = new(filePath);
            if (info.Exists
                && string.Equals(info.FullName, cached.FullPath, StringComparison.OrdinalIgnoreCase)
                && info.Length == cached.SizeBytes
                && info.LastWriteTimeUtc == cached.LastModified.UtcDateTime)
            {
                return Task.FromResult(cached);
            }
        }

        return FileDetectorService.InspectFileAsync(filePath, cancellationToken);
    }

    public static string BuildExportReport(ComparisonResult result)
    {
        StringBuilder sb = new(4096);
        sb.AppendLine("========================================================================");
        sb.AppendLine("EZDiff Comparison Report");
        sb.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine("Copyright (c) 2026 Andrew Woodhouse — MIT License");
        sb.AppendLine("========================================================================");
        sb.AppendLine($"Original (Left): {result.OriginalFile.FullPath}");
        sb.AppendLine($"                 {result.OriginalFile.FormattedSize} | SHA-256: {result.OriginalFile.Sha256Full}");
        sb.AppendLine($"New (Right):     {result.NewFile.FullPath}");
        sb.AppendLine($"                 {result.NewFile.FormattedSize} | SHA-256: {result.NewFile.Sha256Full}");
        sb.AppendLine($"Mode:            {result.EffectiveModeLabel}");
        sb.AppendLine($"Status:          {(result.AreContentsIdentical ? "Identical" : $"{result.Stats.TotalDifferences} differences")}");
        sb.AppendLine("------------------------------------------------------------------------");

        if (result.DocxPropertyDiffs.Count > 0)
        {
            sb.AppendLine("[Document Property Differences]");
            foreach (MetadataDiffItem prop in result.DocxPropertyDiffs)
            {
                sb.AppendLine($"  {prop.PropertyName}: \"{prop.OriginalValue}\" -> \"{prop.NewValue}\"");
            }
            sb.AppendLine("------------------------------------------------------------------------");
        }

        if (result.EffectiveMode == ComparisonMode.Image && result.ImageDiff is { } img)
        {
            sb.AppendLine($"Original dimensions: {img.OriginalWidth} x {img.OriginalHeight} px");
            sb.AppendLine($"New dimensions:      {img.NewWidth} x {img.NewHeight} px");
            sb.AppendLine($"Pixel tolerance:     {img.PixelTolerance}");
            sb.AppendLine($"Changed pixels:      {img.ChangedPixelCount:N0} / {img.TotalPixelCount:N0} ({img.ChangedPercentage:F2}%)");
        }
        else if (result.EffectiveMode == ComparisonMode.Binary)
        {
            sb.AppendLine($"Differing bytes (within compared window): {result.Stats.DifferingBytes:N0} / {result.Stats.TotalBytesCompared:N0}");
            sb.AppendLine();
            foreach (BinaryDiffRow row in result.BinaryRows.Where(r => r.HasDifferences))
            {
                sb.AppendLine($"0x{row.OffsetHex} | ORIG: {row.OriginalHex}  {row.OriginalAscii}");
                sb.AppendLine($"           |  NEW: {row.NewHex}  {row.NewAscii}");
            }
        }
        else
        {
            sb.AppendLine($"Summary: +{result.Stats.AddedCount} added, -{result.Stats.RemovedCount} removed, ~{result.Stats.ModifiedCount} modified, ↕{result.Stats.MovedCount} moved, {result.Stats.UnchangedCount} unchanged");
            sb.AppendLine();
            foreach (TextDiffRow row in result.TextRows)
            {
                switch (row.Kind)
                {
                    case DiffRowKind.Unchanged:
                        sb.AppendLine($"  {row.OriginalLineNumberDisplay,5} | {row.OriginalText}");
                        break;
                    case DiffRowKind.Removed:
                        sb.AppendLine($"- {row.OriginalLineNumberDisplay,5} | {row.OriginalText}");
                        break;
                    case DiffRowKind.Added:
                        sb.AppendLine($"+ {row.NewLineNumberDisplay,5} | {row.NewText}");
                        break;
                    case DiffRowKind.Modified:
                        sb.AppendLine($"- {row.OriginalLineNumberDisplay,5} | {row.OriginalText}");
                        sb.AppendLine($"+ {row.NewLineNumberDisplay,5} | {row.NewText}");
                        break;
                }
            }
        }

        return sb.ToString();
    }

    private static (ComparisonMode Mode, string? Note) ResolveMode(
        ComparisonMode requested,
        FileMetadata orig,
        FileMetadata newer)
    {
        if (requested == ComparisonMode.Binary) return (ComparisonMode.Binary, null);

        if (requested == ComparisonMode.Docx)
        {
            return orig.DetectedKind == DetectedFileKind.Docx && newer.DetectedKind == DetectedFileKind.Docx
                ? (ComparisonMode.Docx, null)
                : (ComparisonMode.Binary, "Word (.docx) mode requires both files to be valid .docx archives. Falling back to Binary / Hex comparison.");
        }

        if (requested == ComparisonMode.Xlsx)
        {
            return orig.DetectedKind == DetectedFileKind.Xlsx && newer.DetectedKind == DetectedFileKind.Xlsx
                ? (ComparisonMode.Xlsx, null)
                : (ComparisonMode.Binary, "Excel (.xlsx) mode requires both files to be valid .xlsx workbooks. Falling back to Binary / Hex comparison.");
        }

        if (requested == ComparisonMode.Csv)
        {
            return (ComparisonMode.Csv, null);
        }

        if (requested == ComparisonMode.Archive)
        {
            bool bothZip = FileDetectorService.IsValidZipArchive(orig.FullPath) && FileDetectorService.IsValidZipArchive(newer.FullPath);
            return bothZip
                ? (ComparisonMode.Archive, null)
                : (ComparisonMode.Binary, "Archive mode requires both files to be valid ZIP-based archives. Falling back to Binary / Hex comparison.");
        }

        if (requested == ComparisonMode.Image)
        {
            return orig.DetectedKind == DetectedFileKind.Image && newer.DetectedKind == DetectedFileKind.Image
                ? (ComparisonMode.Image, null)
                : (ComparisonMode.Binary, "Image visual mode requires both files to be supported image formats. Falling back to Binary / Hex comparison.");
        }

        if (requested == ComparisonMode.Text)
        {
            return (ComparisonMode.Text, null);
        }

        // Auto-detect
        if (orig.DetectedKind == DetectedFileKind.Docx && newer.DetectedKind == DetectedFileKind.Docx) return (ComparisonMode.Docx, null);
        if (orig.DetectedKind == DetectedFileKind.Xlsx && newer.DetectedKind == DetectedFileKind.Xlsx) return (ComparisonMode.Xlsx, null);
        if (orig.DetectedKind == DetectedFileKind.Csv && newer.DetectedKind == DetectedFileKind.Csv) return (ComparisonMode.Csv, null);
        if (orig.DetectedKind == DetectedFileKind.Image && newer.DetectedKind == DetectedFileKind.Image) return (ComparisonMode.Image, null);
        if (orig.DetectedKind == DetectedFileKind.Archive && newer.DetectedKind == DetectedFileKind.Archive) return (ComparisonMode.Archive, null);

        bool origTextLike = orig.DetectedKind is DetectedFileKind.Text or DetectedFileKind.Csv;
        bool newTextLike = newer.DetectedKind is DetectedFileKind.Text or DetectedFileKind.Csv;
        if (origTextLike && newTextLike) return (ComparisonMode.Text, null);

        if (orig.DetectedKind != newer.DetectedKind)
        {
            return (ComparisonMode.Binary,
                $"Different file formats detected ({orig.FormatBadge} vs. {newer.FormatBadge}). Showing Binary / Hex comparison.");
        }

        return (ComparisonMode.Binary, null);
    }

    private static string FormatDocxSummary(DocxDocumentContent doc)
    {
        string tablesPart = doc.TableCount > 0 ? $", {doc.TableCount} {(doc.TableCount == 1 ? "table" : "tables")}" : string.Empty;
        return $"{doc.ParagraphCount:N0} paragraphs{tablesPart} · Word (.docx)";
    }

    private static string? CombineNotes(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a)) return b;
        if (string.IsNullOrWhiteSpace(b)) return a;
        return $"{a} {b}";
    }
}
