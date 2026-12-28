// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

using System.IO.Compression;
using EZDiff.Models;

namespace EZDiff.Services;

public static class ArchiveDiffService
{
    public const int MaxArchiveEntries = 100_000;

    private sealed record ArchiveEntryInfo(
        string Path,
        long UncompressedSize,
        long CompressedSize,
        uint Crc32,
        bool IsDirectory);

    public static (List<TextDiffRow> Rows, DiffStatistics Stats, List<int> ChunkIndices, int OrigCount, int NewCount, bool IsTruncated) DiffArchives(
        string originalPath,
        string newPath,
        CancellationToken cancellationToken = default)
    {
        (Dictionary<string, ArchiveEntryInfo> origEntries, bool origTrunc) = ReadArchiveIndex(originalPath, cancellationToken);
        (Dictionary<string, ArchiveEntryInfo> newEntries, bool newTrunc) = ReadArchiveIndex(newPath, cancellationToken);

        HashSet<string> allPaths = new(origEntries.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (string key in newEntries.Keys) allPaths.Add(key);

        List<string> sortedPaths = allPaths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();

        List<TextDiffRow> rows = new(sortedPaths.Count);
        List<int> chunkIndices = [];

        int added = 0, removed = 0, modified = 0, unchanged = 0;
        int origLine = 0, newLine = 0;
        bool inChunk = false;
        int currentChunk = -1;

        foreach (string path in sortedPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            bool hasOrig = origEntries.TryGetValue(path, out ArchiveEntryInfo? orig);
            bool hasNew = newEntries.TryGetValue(path, out ArchiveEntryInfo? newer);

            if (hasOrig && hasNew && orig is not null && newer is not null)
            {
                origLine++;
                newLine++;

                bool same = orig.IsDirectory && newer.IsDirectory
                    || (orig.UncompressedSize == newer.UncompressedSize && orig.Crc32 == newer.Crc32);

                string origDisplay = FormatEntryDisplay(orig);
                string newDisplay = FormatEntryDisplay(newer);

                if (same)
                {
                    inChunk = false;
                    unchanged++;
                    rows.Add(new TextDiffRow
                    {
                        RowIndex = rows.Count,
                        OriginalLineNumber = origLine,
                        NewLineNumber = newLine,
                        OriginalText = origDisplay,
                        NewText = newDisplay,
                        OriginalSectionTag = orig.IsDirectory ? "Folder" : "File",
                        NewSectionTag = newer.IsDirectory ? "Folder" : "File",
                        Kind = DiffRowKind.Unchanged,
                        IsChunkStart = false,
                        ChunkIndex = -1
                    });
                }
                else
                {
                    bool isChunkStart = !inChunk;
                    if (isChunkStart)
                    {
                        currentChunk++;
                        chunkIndices.Add(rows.Count);
                        inChunk = true;
                    }

                    long sizeDelta = newer.UncompressedSize - orig.UncompressedSize;
                    string deltaTag = sizeDelta == 0
                        ? "CRC changed"
                        : sizeDelta > 0
                            ? $"+{FileMetadata.FormatByteSize(sizeDelta)}"
                            : FileMetadata.FormatByteSize(sizeDelta);

                    (IReadOnlyList<HighlightSpan> origHi, IReadOnlyList<HighlightSpan> newHi) =
                        TextDiffService.ComputeInlineHighlights(origDisplay, newDisplay, ignoreWhitespace: false, ignoreCase: false);

                    modified++;
                    rows.Add(new TextDiffRow
                    {
                        RowIndex = rows.Count,
                        OriginalLineNumber = origLine,
                        NewLineNumber = newLine,
                        OriginalText = origDisplay,
                        NewText = newDisplay,
                        OriginalSectionTag = "Modified",
                        NewSectionTag = deltaTag,
                        Kind = DiffRowKind.Modified,
                        OriginalHighlights = origHi,
                        NewHighlights = newHi,
                        IsChunkStart = isChunkStart,
                        ChunkIndex = currentChunk
                    });
                }
            }
            else if (hasOrig && orig is not null)
            {
                origLine++;
                bool isChunkStart = !inChunk;
                if (isChunkStart)
                {
                    currentChunk++;
                    chunkIndices.Add(rows.Count);
                    inChunk = true;
                }

                removed++;
                rows.Add(new TextDiffRow
                {
                    RowIndex = rows.Count,
                    OriginalLineNumber = origLine,
                    NewLineNumber = null,
                    OriginalText = FormatEntryDisplay(orig),
                    NewText = string.Empty,
                    OriginalSectionTag = orig.IsDirectory ? "Folder" : "Removed",
                    NewSectionTag = string.Empty,
                    Kind = DiffRowKind.Removed,
                    IsChunkStart = isChunkStart,
                    ChunkIndex = currentChunk
                });
            }
            else if (hasNew && newer is not null)
            {
                newLine++;
                bool isChunkStart = !inChunk;
                if (isChunkStart)
                {
                    currentChunk++;
                    chunkIndices.Add(rows.Count);
                    inChunk = true;
                }

                added++;
                rows.Add(new TextDiffRow
                {
                    RowIndex = rows.Count,
                    OriginalLineNumber = null,
                    NewLineNumber = newLine,
                    OriginalText = string.Empty,
                    NewText = FormatEntryDisplay(newer),
                    OriginalSectionTag = string.Empty,
                    NewSectionTag = newer.IsDirectory ? "Folder" : "Added",
                    Kind = DiffRowKind.Added,
                    IsChunkStart = isChunkStart,
                    ChunkIndex = currentChunk
                });
            }
        }

        DiffStatistics stats = new()
        {
            AddedCount = added,
            RemovedCount = removed,
            ModifiedCount = modified,
            UnchangedCount = unchanged,
            TotalChangeChunks = chunkIndices.Count
        };

        return (rows, stats, chunkIndices, origEntries.Count, newEntries.Count, origTrunc || newTrunc);
    }

    private static (Dictionary<string, ArchiveEntryInfo> Entries, bool IsTruncated) ReadArchiveIndex(
        string filePath,
        CancellationToken cancellationToken)
    {
        Dictionary<string, ArchiveEntryInfo> map = new(StringComparer.OrdinalIgnoreCase);
        bool isTruncated = false;

        using FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using ZipArchive archive = new(fs, ZipArchiveMode.Read);

        int count = 0;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if ((count & 0xFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (++count > MaxArchiveEntries)
            {
                isTruncated = true;
                break;
            }

            string normPath = entry.FullName.Replace('\\', '/');
            bool isDir = normPath.EndsWith('/') && entry.Length == 0;
            map[normPath] = new ArchiveEntryInfo(normPath, entry.Length, entry.CompressedLength, entry.Crc32, isDir);
        }

        return (map, isTruncated);
    }

    private static string FormatEntryDisplay(ArchiveEntryInfo entry)
    {
        if (entry.IsDirectory)
        {
            return entry.Path;
        }

        return $"{entry.Path}   ({FileMetadata.FormatByteSize(entry.UncompressedSize)} · CRC {entry.Crc32:X8})";
    }
}

