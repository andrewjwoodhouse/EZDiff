// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

using EZDiff.Models;

namespace EZDiff.Services;

public static class BinaryDiffService
{
    private const string HexAlphabet = "0123456789ABCDEF";

    /// <summary>
    /// Maximum number of bytes loaded into the interactive hex viewer at once (4 MB).
    /// Larger files are cleanly windowed with a notice while SHA-256 compares the entire file.
    /// </summary>
    public const long MaxInteractiveBinaryBytes = 4L * 1024L * 1024L;

    public static async Task<(List<BinaryDiffRow> Rows, DiffStatistics Stats, List<int> ChunkStartIndices, bool IsTruncated)> DiffFilesAsync(
        string originalPath,
        string newPath,
        int bytesPerRow = 16,
        CancellationToken cancellationToken = default)
    {
        bytesPerRow = bytesPerRow == 8 ? 8 : 16;

        FileInfo origInfo = new(originalPath);
        FileInfo newInfo = new(newPath);

        long maxFileLength = Math.Max(origInfo.Length, newInfo.Length);
        bool isTruncated = maxFileLength > MaxInteractiveBinaryBytes;
        int compareLength = (int)Math.Min(maxFileLength, MaxInteractiveBinaryBytes);

        // Read both files concurrently
        Task<byte[]> origTask = ReadPrefixAsync(originalPath, compareLength, cancellationToken);
        Task<byte[]> newTask = ReadPrefixAsync(newPath, compareLength, cancellationToken);
        await Task.WhenAll(origTask, newTask);

        byte[] origBytes = origTask.Result;
        byte[] newBytes = newTask.Result;

        return await Task.Run(
            () => DiffByteArrays(origBytes, newBytes, bytesPerRow, isTruncated, cancellationToken),
            cancellationToken);
    }

    public static (List<BinaryDiffRow> Rows, DiffStatistics Stats, List<int> ChunkStartIndices, bool IsTruncated) DiffByteArrays(
        byte[] origBytes,
        byte[] newBytes,
        int bytesPerRow = 16,
        bool isTruncated = false,
        CancellationToken cancellationToken = default)
    {
        bytesPerRow = bytesPerRow == 8 ? 8 : 16;
        int totalBytes = Math.Max(origBytes.Length, newBytes.Length);
        int rowCount = totalBytes == 0 ? 0 : (totalBytes + bytesPerRow - 1) / bytesPerRow;

        List<BinaryDiffRow> rows = new(rowCount);
        List<int> chunkStartIndices = [];

        int addedRows = 0;
        int removedRows = 0;
        int modifiedRows = 0;
        int unchangedRows = 0;
        long differingBytes = 0;

        bool inChangeChunk = false;
        int currentChunk = -1;

        int hexCharsLen = bytesPerRow == 16 ? 48 : 23;
        Span<char> origHexBuf = stackalloc char[hexCharsLen];
        Span<char> newHexBuf = stackalloc char[hexCharsLen];
        Span<char> origAsciiBuf = stackalloc char[bytesPerRow];
        Span<char> newAsciiBuf = stackalloc char[bytesPerRow];

        for (int r = 0; r < rowCount; r++)
        {
            if ((r & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();

            long offset = (long)r * bytesPerRow;
            int hexPos = 0;

            List<HighlightSpan>? origHexHighlights = null;
            List<HighlightSpan>? newHexHighlights = null;
            List<HighlightSpan>? origAsciiHighlights = null;
            List<HighlightSpan>? newAsciiHighlights = null;

            bool hasOrigAny = false;
            bool hasNewAny = false;
            int rowDiffBytes = 0;

            for (int c = 0; c < bytesPerRow; c++)
            {
                if (c > 0)
                {
                    origHexBuf[hexPos] = ' ';
                    newHexBuf[hexPos] = ' ';
                    hexPos++;

                    if (bytesPerRow == 16 && c == 8)
                    {
                        origHexBuf[hexPos] = ' ';
                        newHexBuf[hexPos] = ' ';
                        hexPos++;
                    }
                }

                int byteIndex = (int)offset + c;
                bool hasOrig = byteIndex < origBytes.Length;
                bool hasNew = byteIndex < newBytes.Length;

                int hexStart = hexPos;

                if (hasOrig)
                {
                    hasOrigAny = true;
                    byte b = origBytes[byteIndex];
                    origHexBuf[hexPos] = HexAlphabet[b >> 4];
                    origHexBuf[hexPos + 1] = HexAlphabet[b & 0x0F];
                    origAsciiBuf[c] = ToPrintableAscii(b);
                }
                else
                {
                    origHexBuf[hexPos] = ' ';
                    origHexBuf[hexPos + 1] = ' ';
                    origAsciiBuf[c] = ' ';
                }

                if (hasNew)
                {
                    hasNewAny = true;
                    byte b = newBytes[byteIndex];
                    newHexBuf[hexPos] = HexAlphabet[b >> 4];
                    newHexBuf[hexPos + 1] = HexAlphabet[b & 0x0F];
                    newAsciiBuf[c] = ToPrintableAscii(b);
                }
                else
                {
                    newHexBuf[hexPos] = ' ';
                    newHexBuf[hexPos + 1] = ' ';
                    newAsciiBuf[c] = ' ';
                }

                hexPos += 2;

                bool differs = (hasOrig != hasNew) || (hasOrig && hasNew && origBytes[byteIndex] != newBytes[byteIndex]);
                if (differs)
                {
                    rowDiffBytes++;
                    differingBytes++;

                    if (hasOrig)
                    {
                        origHexHighlights ??= [];
                        origAsciiHighlights ??= [];
                        origHexHighlights.Add(new HighlightSpan(hexStart, 2));
                        origAsciiHighlights.Add(new HighlightSpan(c, 1));
                    }

                    if (hasNew)
                    {
                        newHexHighlights ??= [];
                        newAsciiHighlights ??= [];
                        newHexHighlights.Add(new HighlightSpan(hexStart, 2));
                        newAsciiHighlights.Add(new HighlightSpan(c, 1));
                    }
                }
            }

            DiffRowKind kind;
            if (rowDiffBytes == 0)
            {
                kind = DiffRowKind.Unchanged;
                unchangedRows++;
                inChangeChunk = false;
            }
            else if (!hasOrigAny && hasNewAny)
            {
                kind = DiffRowKind.Added;
                addedRows++;
            }
            else if (hasOrigAny && !hasNewAny)
            {
                kind = DiffRowKind.Removed;
                removedRows++;
            }
            else
            {
                kind = DiffRowKind.Modified;
                modifiedRows++;
            }

            bool isChunkStart = false;
            int chunkIdx = -1;
            if (kind != DiffRowKind.Unchanged)
            {
                if (!inChangeChunk)
                {
                    currentChunk++;
                    chunkStartIndices.Add(r);
                    isChunkStart = true;
                    inChangeChunk = true;
                }

                chunkIdx = currentChunk;
            }

            rows.Add(new BinaryDiffRow
            {
                RowIndex = r,
                Offset = offset,
                OriginalHex = new string(origHexBuf),
                NewHex = new string(newHexBuf),
                OriginalAscii = new string(origAsciiBuf),
                NewAscii = new string(newAsciiBuf),
                OriginalHexHighlights = (IReadOnlyList<HighlightSpan>?)origHexHighlights ?? Array.Empty<HighlightSpan>(),
                NewHexHighlights = (IReadOnlyList<HighlightSpan>?)newHexHighlights ?? Array.Empty<HighlightSpan>(),
                OriginalAsciiHighlights = (IReadOnlyList<HighlightSpan>?)origAsciiHighlights ?? Array.Empty<HighlightSpan>(),
                NewAsciiHighlights = (IReadOnlyList<HighlightSpan>?)newAsciiHighlights ?? Array.Empty<HighlightSpan>(),
                Kind = kind,
                DifferingByteCount = rowDiffBytes,
                IsChunkStart = isChunkStart,
                ChunkIndex = chunkIdx
            });
        }

        DiffStatistics stats = new()
        {
            AddedCount = addedRows,
            RemovedCount = removedRows,
            ModifiedCount = modifiedRows,
            UnchangedCount = unchangedRows,
            DifferingBytes = differingBytes,
            TotalBytesCompared = totalBytes,
            TotalChangeChunks = chunkStartIndices.Count
        };

        return (rows, stats, chunkStartIndices, isTruncated);
    }

    private static char ToPrintableAscii(byte b) =>
        b is >= 0x20 and <= 0x7E ? (char)b : '.';

    private static async Task<byte[]> ReadPrefixAsync(string filePath, int maxBytes, CancellationToken cancellationToken)
    {
        await using FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, useAsync: true);
        int length = (int)Math.Min(fs.Length, maxBytes);
        byte[] buffer = new byte[length];
        int offset = 0;
        while (offset < length)
        {
            int read = await fs.ReadAsync(buffer.AsMemory(offset, length - offset), cancellationToken);
            if (read == 0)
            {
                break;
            }

            offset += read;
        }

        if (offset < length)
        {
            Array.Resize(ref buffer, offset);
        }

        return buffer;
    }
}
