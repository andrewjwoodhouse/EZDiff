// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

namespace EZDiff.Models;

public enum DetectedFileKind
{
    Unknown,
    Text,
    Docx,
    Xlsx,
    Csv,
    Image,
    Archive,
    Binary
}

public enum ComparisonMode
{
    Auto,
    Text,
    Docx,
    Xlsx,
    Csv,
    Image,
    Archive,
    Binary
}

public enum DiffRowKind
{
    Unchanged,
    Added,
    Removed,
    Modified
}

public readonly record struct HighlightSpan(int StartIndex, int Length);

public readonly record struct InlineSegment(string Text, bool IsChanged);

public sealed class FileMetadata
{
    public required string FullPath { get; init; }
    public required string FileName { get; init; }
    public required string DirectoryPath { get; init; }
    public required string Extension { get; init; }
    public long SizeBytes { get; init; }
    public DateTimeOffset LastModified { get; init; }
    public required string Sha256Full { get; init; }
    public string Sha256Short => Sha256Full.Length >= 12 ? Sha256Full[..12] : Sha256Full;
    public DetectedFileKind DetectedKind { get; init; }
    public string EncodingName { get; init; } = string.Empty;
    public string FormatBadge => DetectedKind switch
    {
        DetectedFileKind.Docx => "DOCX",
        DetectedFileKind.Xlsx => "XLSX",
        DetectedFileKind.Csv => Extension.Equals(".tsv", StringComparison.OrdinalIgnoreCase) ? "TSV" : "CSV",
        DetectedFileKind.Image => string.IsNullOrEmpty(Extension) ? "IMAGE" : Extension.TrimStart('.').ToUpperInvariant(),
        DetectedFileKind.Archive => string.IsNullOrEmpty(Extension) ? "ARCHIVE" : Extension.TrimStart('.').ToUpperInvariant(),
        DetectedFileKind.Text => string.IsNullOrEmpty(Extension) ? "TEXT" : Extension.TrimStart('.').ToUpperInvariant(),
        DetectedFileKind.Binary => string.IsNullOrEmpty(Extension) ? "BINARY" : $"{Extension.TrimStart('.').ToUpperInvariant()} · BIN",
        _ => "FILE"
    };
    public string SummaryDetail { get; set; } = string.Empty;

    public string FormattedSize => FormatByteSize(SizeBytes);

    public string FormattedLastModified => LastModified.LocalDateTime.ToString("yyyy-MM-dd HH:mm");

    public static string FormatByteSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Abs(bytes);
        int unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        string sign = bytes < 0 ? "-" : string.Empty;
        return unitIndex == 0
            ? $"{sign}{value:0} {units[unitIndex]}"
            : $"{sign}{value:0.##} {units[unitIndex]}";
    }
}

public sealed class DocxBlock
{
    public required string SectionTag { get; init; }
    public required string Text { get; init; }
    public bool IsHeading { get; init; }
}

public sealed class DocxDocumentContent
{
    public List<DocxBlock> Blocks { get; init; } = [];
    public Dictionary<string, string> Properties { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public int ParagraphCount { get; init; }
    public int TableCount { get; init; }
    public bool HasTrackedChanges { get; init; }
}

public sealed class MetadataDiffItem
{
    public required string PropertyName { get; init; }
    public string OriginalValue { get; init; } = string.Empty;
    public string NewValue { get; init; } = string.Empty;
    public DiffRowKind Kind { get; init; }
}

public sealed class TextDiffRow
{
    public int RowIndex { get; init; }
    public int? OriginalLineNumber { get; init; }
    public int? NewLineNumber { get; init; }
    public string OriginalText { get; init; } = string.Empty;
    public string NewText { get; init; } = string.Empty;
    public string OriginalSectionTag { get; init; } = string.Empty;
    public string NewSectionTag { get; init; } = string.Empty;
    public bool OriginalIsHeading { get; init; }
    public bool NewIsHeading { get; init; }
    public DiffRowKind Kind { get; init; }
    public IReadOnlyList<HighlightSpan> OriginalHighlights { get; init; } = Array.Empty<HighlightSpan>();
    public IReadOnlyList<HighlightSpan> NewHighlights { get; init; } = Array.Empty<HighlightSpan>();
    public bool IsChunkStart { get; init; }
    public int ChunkIndex { get; init; } = -1;
    public int? MovedPartnerLineNumber { get; set; }
    public bool IsMoved => MovedPartnerLineNumber.HasValue;

    public string OriginalLineNumberDisplay => OriginalLineNumber?.ToString() ?? string.Empty;
    public string NewLineNumberDisplay => NewLineNumber?.ToString() ?? string.Empty;

    public bool HasOriginalContent => OriginalLineNumber.HasValue;
    public bool HasNewContent => NewLineNumber.HasValue;

    public string CenterMarker => IsMoved
        ? "↕"
        : Kind switch
        {
            DiffRowKind.Added => "+",
            DiffRowKind.Removed => "−",
            DiffRowKind.Modified => "~",
            _ => string.Empty
        };
}

public sealed class BinaryDiffRow
{
    public int RowIndex { get; init; }
    public long Offset { get; init; }
    public string OffsetHex => Offset.ToString("X8");
    public string OriginalHex { get; init; } = string.Empty;
    public string NewHex { get; init; } = string.Empty;
    public string OriginalAscii { get; init; } = string.Empty;
    public string NewAscii { get; init; } = string.Empty;
    public IReadOnlyList<HighlightSpan> OriginalHexHighlights { get; init; } = Array.Empty<HighlightSpan>();
    public IReadOnlyList<HighlightSpan> NewHexHighlights { get; init; } = Array.Empty<HighlightSpan>();
    public IReadOnlyList<HighlightSpan> OriginalAsciiHighlights { get; init; } = Array.Empty<HighlightSpan>();
    public IReadOnlyList<HighlightSpan> NewAsciiHighlights { get; init; } = Array.Empty<HighlightSpan>();
    public DiffRowKind Kind { get; init; }
    public int DifferingByteCount { get; init; }
    public bool IsChunkStart { get; init; }
    public int ChunkIndex { get; init; } = -1;

    public bool HasDifferences => Kind != DiffRowKind.Unchanged;

    public string CenterMarker => Kind switch
    {
        DiffRowKind.Added => "+",
        DiffRowKind.Removed => "−",
        DiffRowKind.Modified => "≠",
        _ => string.Empty
    };
}

public sealed class DiffStatistics
{
    public int AddedCount { get; init; }
    public int RemovedCount { get; init; }
    public int ModifiedCount { get; init; }
    public int MovedCount { get; init; }
    public int UnchangedCount { get; init; }
    public long DifferingBytes { get; init; }
    public long TotalBytesCompared { get; init; }
    public int TotalChangeChunks { get; init; }
    public int TotalDifferences => AddedCount + RemovedCount + ModifiedCount + MovedCount;
}

public sealed class ImageDiffData
{
    public int OriginalWidth { get; init; }
    public int OriginalHeight { get; init; }
    public int NewWidth { get; init; }
    public int NewHeight { get; init; }
    public int CanvasWidth { get; init; }
    public int CanvasHeight { get; init; }
    public byte[] OriginalBgraPixels { get; init; } = [];
    public byte[] NewBgraPixels { get; init; } = [];
    public byte[] DiffBgraPixels { get; init; } = [];
    public long ChangedPixelCount { get; init; }
    public long TotalPixelCount { get; init; }
    public double ChangedPercentage => TotalPixelCount > 0 ? (ChangedPixelCount * 100.0) / TotalPixelCount : 0.0;
    public int PixelTolerance { get; init; }
    public bool DimensionsMatch => OriginalWidth == NewWidth && OriginalHeight == NewHeight;
}

public sealed class ComparisonOptions
{
    public ComparisonMode RequestedMode { get; init; } = ComparisonMode.Auto;
    public bool IgnoreWhitespace { get; init; }
    public bool IgnoreCase { get; init; }
    public int BinaryBytesPerRow { get; init; } = 16;
    public int ImagePixelTolerance { get; init; } = 0;
}

public sealed class ComparisonResult
{
    public required FileMetadata OriginalFile { get; init; }
    public required FileMetadata NewFile { get; init; }
    public ComparisonMode RequestedMode { get; init; }
    public ComparisonMode EffectiveMode { get; init; }
    public bool AreBytesIdentical { get; init; }
    public bool AreContentsIdentical { get; init; }
    public List<TextDiffRow> TextRows { get; init; } = [];
    public List<BinaryDiffRow> BinaryRows { get; init; } = [];
    public ImageDiffData? ImageDiff { get; init; }
    public List<MetadataDiffItem> DocxPropertyDiffs { get; init; } = [];
    public required DiffStatistics Stats { get; init; }
    public List<int> ChangeChunkRowIndices { get; init; } = [];
    public long ElapsedMilliseconds { get; init; }
    public string? InfoBannerMessage { get; init; }
    public bool IsTextTruncated { get; init; }
    public bool IsBinaryTruncated { get; init; }
    public long BinaryComparedLimitBytes { get; init; }

    public string EffectiveModeLabel => EffectiveMode switch
    {
        ComparisonMode.Docx => "Word Document (.docx)",
        ComparisonMode.Xlsx => "Excel Workbook (.xlsx)",
        ComparisonMode.Csv => "CSV / Table (.csv)",
        ComparisonMode.Image => "Image Visual Diff",
        ComparisonMode.Archive => "ZIP Archive Contents",
        ComparisonMode.Text => "Text",
        ComparisonMode.Binary => "Binary / Hex",
        _ => "Auto"
    };
}

