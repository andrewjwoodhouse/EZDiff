// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

using System.Text;
using EZDiff.Models;

namespace EZDiff.Services;

public static class TextDiffService
{
    public sealed record DiffLineInput(string Text, string SectionTag = "", bool IsHeading = false);

    private enum EditOp
    {
        Equal,
        Delete,
        Insert
    }

    private readonly record struct EditStep(EditOp Op, int OriginalIndex, int NewIndex);

    /// <summary>
    /// Computes side-by-side diff rows with integer-interned Myers diff, intra-line word highlighting,
    /// move detection, and optional blank-line/whitespace ignoring.
    /// </summary>
    public static (List<TextDiffRow> Rows, DiffStatistics Stats, List<int> ChunkStartIndices) Diff(
        IReadOnlyList<DiffLineInput> originalLines,
        IReadOnlyList<DiffLineInput> newLines,
        bool ignoreWhitespace,
        bool ignoreCase,
        CancellationToken cancellationToken = default)
    {
        StringComparer comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        List<EditStep> edits;
        if (ignoreWhitespace)
        {
            edits = ComputeEditScriptIgnoringBlankLines(originalLines, newLines, ignoreCase, comparer, cancellationToken);
        }
        else
        {
            Dictionary<string, int> internTable = new(Math.Max(originalLines.Count, newLines.Count), comparer);
            int[] origIds = new int[originalLines.Count];
            int[] newIds = new int[newLines.Count];
            int nextId = 1;

            for (int i = 0; i < originalLines.Count; i++)
            {
                origIds[i] = InternString(originalLines[i].Text, internTable, ref nextId);
            }

            for (int i = 0; i < newLines.Count; i++)
            {
                newIds[i] = InternString(newLines[i].Text, internTable, ref nextId);
            }

            edits = ComputeEditScript(origIds, newIds, cancellationToken: cancellationToken);
        }

        List<TextDiffRow> rows = new(edits.Count);
        List<int> chunkStartIndices = [];

        int addedCount = 0;
        int removedCount = 0;
        int modifiedCount = 0;
        int unchangedCount = 0;

        int idx = 0;
        bool inChangeChunk = false;
        int currentChunk = -1;

        while (idx < edits.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (edits[idx].Op == EditOp.Equal)
            {
                inChangeChunk = false;
                EditStep step = edits[idx];
                bool hasOrig = step.OriginalIndex >= 0;
                bool hasNew = step.NewIndex >= 0;
                DiffLineInput? origLine = hasOrig ? originalLines[step.OriginalIndex] : null;
                DiffLineInput? newLine = hasNew ? newLines[step.NewIndex] : null;

                rows.Add(new TextDiffRow
                {
                    RowIndex = rows.Count,
                    OriginalLineNumber = hasOrig ? step.OriginalIndex + 1 : null,
                    NewLineNumber = hasNew ? step.NewIndex + 1 : null,
                    OriginalText = origLine?.Text ?? string.Empty,
                    NewText = newLine?.Text ?? string.Empty,
                    OriginalSectionTag = origLine?.SectionTag ?? string.Empty,
                    NewSectionTag = newLine?.SectionTag ?? string.Empty,
                    OriginalIsHeading = origLine?.IsHeading ?? false,
                    NewIsHeading = newLine?.IsHeading ?? false,
                    Kind = DiffRowKind.Unchanged,
                    IsChunkStart = false,
                    ChunkIndex = -1
                });
                unchangedCount++;
                idx++;
                continue;
            }

            List<int> deletedIndices = [];
            List<int> insertedIndices = [];
            while (idx < edits.Count && edits[idx].Op != EditOp.Equal)
            {
                if (edits[idx].Op == EditOp.Delete)
                {
                    deletedIndices.Add(edits[idx].OriginalIndex);
                }
                else
                {
                    insertedIndices.Add(edits[idx].NewIndex);
                }

                idx++;
            }

            int pairedCount = Math.Min(deletedIndices.Count, insertedIndices.Count);
            int maxCount = Math.Max(deletedIndices.Count, insertedIndices.Count);

            for (int k = 0; k < maxCount; k++)
            {
                bool isChunkStart = !inChangeChunk;
                if (isChunkStart)
                {
                    currentChunk++;
                    chunkStartIndices.Add(rows.Count);
                    inChangeChunk = true;
                }

                if (k < pairedCount)
                {
                    int origIdx = deletedIndices[k];
                    int newIdx = insertedIndices[k];
                    DiffLineInput origLine = originalLines[origIdx];
                    DiffLineInput newLine = newLines[newIdx];

                    (IReadOnlyList<HighlightSpan> origSpans, IReadOnlyList<HighlightSpan> newSpans) =
                        ComputeInlineHighlights(origLine.Text, newLine.Text, ignoreWhitespace, ignoreCase);

                    rows.Add(new TextDiffRow
                    {
                        RowIndex = rows.Count,
                        OriginalLineNumber = origIdx + 1,
                        NewLineNumber = newIdx + 1,
                        OriginalText = origLine.Text,
                        NewText = newLine.Text,
                        OriginalSectionTag = origLine.SectionTag,
                        NewSectionTag = newLine.SectionTag,
                        OriginalIsHeading = origLine.IsHeading,
                        NewIsHeading = newLine.IsHeading,
                        Kind = DiffRowKind.Modified,
                        OriginalHighlights = origSpans,
                        NewHighlights = newSpans,
                        IsChunkStart = isChunkStart,
                        ChunkIndex = currentChunk
                    });
                    modifiedCount++;
                }
                else if (k < deletedIndices.Count)
                {
                    int origIdx = deletedIndices[k];
                    DiffLineInput origLine = originalLines[origIdx];
                    rows.Add(new TextDiffRow
                    {
                        RowIndex = rows.Count,
                        OriginalLineNumber = origIdx + 1,
                        NewLineNumber = null,
                        OriginalText = origLine.Text,
                        NewText = string.Empty,
                        OriginalSectionTag = origLine.SectionTag,
                        NewSectionTag = string.Empty,
                        OriginalIsHeading = origLine.IsHeading,
                        NewIsHeading = false,
                        Kind = DiffRowKind.Removed,
                        IsChunkStart = isChunkStart,
                        ChunkIndex = currentChunk
                    });
                    removedCount++;
                }
                else
                {
                    int newIdx = insertedIndices[k];
                    DiffLineInput newLine = newLines[newIdx];
                    rows.Add(new TextDiffRow
                    {
                        RowIndex = rows.Count,
                        OriginalLineNumber = null,
                        NewLineNumber = newIdx + 1,
                        OriginalText = string.Empty,
                        NewText = newLine.Text,
                        OriginalSectionTag = string.Empty,
                        NewSectionTag = newLine.SectionTag,
                        OriginalIsHeading = false,
                        NewIsHeading = newLine.IsHeading,
                        Kind = DiffRowKind.Added,
                        IsChunkStart = isChunkStart,
                        ChunkIndex = currentChunk
                    });
                    addedCount++;
                }
            }
        }

        // Detect moved lines using binary search over sorted candidate buckets (O(K log K) worst case)
        int movedPairs = DetectMovedLines(rows, ignoreWhitespace, ignoreCase, cancellationToken);
        removedCount -= movedPairs;
        addedCount -= movedPairs;

        DiffStatistics stats = new()
        {
            AddedCount = addedCount,
            RemovedCount = removedCount,
            ModifiedCount = modifiedCount,
            MovedCount = movedPairs,
            UnchangedCount = unchangedCount,
            TotalChangeChunks = chunkStartIndices.Count
        };

        return (rows, stats, chunkStartIndices);
    }

    private static int DetectMovedLines(
        List<TextDiffRow> rows,
        bool ignoreWhitespace,
        bool ignoreCase,
        CancellationToken cancellationToken)
    {
        StringComparer comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        Dictionary<string, List<TextDiffRow>> addedByKey = new(comparer);

        for (int i = 0; i < rows.Count; i++)
        {
            TextDiffRow row = rows[i];
            if (row.Kind != DiffRowKind.Added || string.IsNullOrWhiteSpace(row.NewText))
            {
                continue;
            }

            string key = NormalizeForComparison(row.NewText, ignoreWhitespace, ignoreCase: false);
            if (!addedByKey.TryGetValue(key, out List<TextDiffRow>? bucket))
            {
                bucket = [];
                addedByKey[key] = bucket;
            }

            bucket.Add(row);
        }

        if (addedByKey.Count == 0)
        {
            return 0;
        }

        int movedCount = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            if ((i & 0xFF) == 0) cancellationToken.ThrowIfCancellationRequested();

            TextDiffRow removedRow = rows[i];
            if (removedRow.Kind != DiffRowKind.Removed || string.IsNullOrWhiteSpace(removedRow.OriginalText))
            {
                continue;
            }

            string key = NormalizeForComparison(removedRow.OriginalText, ignoreWhitespace, ignoreCase: false);
            if (!addedByKey.TryGetValue(key, out List<TextDiffRow>? candidates) || candidates.Count == 0)
            {
                continue;
            }

            // Binary search for the closest candidate by RowIndex (bucket is strictly sorted by RowIndex)
            int pos = LowerBoundByRowIndex(candidates, removedRow.RowIndex);
            int chosenIdx = -1;
            int bestDist = int.MaxValue;

            if (pos < candidates.Count)
            {
                int d = Math.Abs(candidates[pos].RowIndex - removedRow.RowIndex);
                if (d < bestDist)
                {
                    bestDist = d;
                    chosenIdx = pos;
                }
            }

            if (pos - 1 >= 0)
            {
                int d = Math.Abs(candidates[pos - 1].RowIndex - removedRow.RowIndex);
                if (d < bestDist)
                {
                    chosenIdx = pos - 1;
                }
            }

            if (chosenIdx >= 0)
            {
                TextDiffRow best = candidates[chosenIdx];
                candidates.RemoveAt(chosenIdx);
                removedRow.MovedPartnerLineNumber = best.NewLineNumber;
                best.MovedPartnerLineNumber = removedRow.OriginalLineNumber;
                movedCount++;
            }
        }

        return movedCount;
    }

    private static int LowerBoundByRowIndex(List<TextDiffRow> sortedRows, int targetRowIndex)
    {
        int lo = 0;
        int hi = sortedRows.Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (sortedRows[mid].RowIndex < targetRowIndex)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private static List<EditStep> ComputeEditScriptIgnoringBlankLines(
        IReadOnlyList<DiffLineInput> originalLines,
        IReadOnlyList<DiffLineInput> newLines,
        bool ignoreCase,
        StringComparer comparer,
        CancellationToken cancellationToken)
    {
        Dictionary<string, int> internTable = new(Math.Max(originalLines.Count, newLines.Count), comparer);
        int nextId = 1;

        List<int> origNonBlankMap = new(originalLines.Count);
        List<int> origIds = new(originalLines.Count);
        for (int i = 0; i < originalLines.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(originalLines[i].Text))
            {
                origNonBlankMap.Add(i);
                string norm = NormalizeForComparison(originalLines[i].Text, ignoreWhitespace: true, ignoreCase: false);
                origIds.Add(InternString(norm, internTable, ref nextId));
            }
        }

        List<int> newNonBlankMap = new(newLines.Count);
        List<int> newIds = new(newLines.Count);
        for (int j = 0; j < newLines.Count; j++)
        {
            if (!string.IsNullOrWhiteSpace(newLines[j].Text))
            {
                newNonBlankMap.Add(j);
                string norm = NormalizeForComparison(newLines[j].Text, ignoreWhitespace: true, ignoreCase: false);
                newIds.Add(InternString(norm, internTable, ref nextId));
            }
        }

        List<EditStep> coreEdits = ComputeEditScript(origIds.ToArray(), newIds.ToArray(), cancellationToken: cancellationToken);

        List<EditStep> merged = new(originalLines.Count + newLines.Count);
        int origCursor = 0;
        int newCursor = 0;

        void FlushIgnoredBlankLines(int upToOrig, int upToNew)
        {
            while (origCursor < upToOrig && newCursor < upToNew)
            {
                merged.Add(new EditStep(EditOp.Equal, origCursor++, newCursor++));
            }

            while (origCursor < upToOrig)
            {
                merged.Add(new EditStep(EditOp.Equal, origCursor++, -1));
            }

            while (newCursor < upToNew)
            {
                merged.Add(new EditStep(EditOp.Equal, -1, newCursor++));
            }
        }

        foreach (EditStep step in coreEdits)
        {
            int actualOrig = step.OriginalIndex >= 0 ? origNonBlankMap[step.OriginalIndex] : -1;
            int actualNew = step.NewIndex >= 0 ? newNonBlankMap[step.NewIndex] : -1;

            if (step.Op == EditOp.Equal)
            {
                FlushIgnoredBlankLines(actualOrig, actualNew);
                merged.Add(new EditStep(EditOp.Equal, actualOrig, actualNew));
                origCursor = actualOrig + 1;
                newCursor = actualNew + 1;
            }
            else if (step.Op == EditOp.Delete)
            {
                FlushIgnoredBlankLines(actualOrig, newCursor);
                merged.Add(new EditStep(EditOp.Delete, actualOrig, -1));
                origCursor = actualOrig + 1;
            }
            else
            {
                FlushIgnoredBlankLines(origCursor, actualNew);
                merged.Add(new EditStep(EditOp.Insert, -1, actualNew));
                newCursor = actualNew + 1;
            }
        }

        FlushIgnoredBlankLines(originalLines.Count, newLines.Count);
        return merged;
    }

    public static (IReadOnlyList<HighlightSpan> OriginalSpans, IReadOnlyList<HighlightSpan> NewSpans) ComputeInlineHighlights(
        string originalText,
        string newText,
        bool ignoreWhitespace,
        bool ignoreCase)
    {
        if (string.IsNullOrEmpty(originalText) && string.IsNullOrEmpty(newText))
        {
            return (Array.Empty<HighlightSpan>(), Array.Empty<HighlightSpan>());
        }

        if (string.IsNullOrEmpty(originalText))
        {
            return (Array.Empty<HighlightSpan>(), new[] { new HighlightSpan(0, newText.Length) });
        }

        if (string.IsNullOrEmpty(newText))
        {
            return (new[] { new HighlightSpan(0, originalText.Length) }, Array.Empty<HighlightSpan>());
        }

        List<(int Start, int Length, string Token, bool IsWhitespace)> origTokens = Tokenize(originalText);
        List<(int Start, int Length, string Token, bool IsWhitespace)> newTokens = Tokenize(newText);

        if (origTokens.Count + newTokens.Count > 2500)
        {
            return ComputeSimplePrefixSuffixSpans(originalText, newText, ignoreCase);
        }

        StringComparer comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        Dictionary<string, int> tokenIds = new(origTokens.Count + newTokens.Count, comparer);
        int nextId = 1;

        int[] origArr = new int[origTokens.Count];
        int[] newArr = new int[newTokens.Count];
        for (int i = 0; i < origTokens.Count; i++)
        {
            string key = ignoreWhitespace && origTokens[i].IsWhitespace ? " " : origTokens[i].Token;
            origArr[i] = InternString(key, tokenIds, ref nextId);
        }

        for (int i = 0; i < newTokens.Count; i++)
        {
            string key = ignoreWhitespace && newTokens[i].IsWhitespace ? " " : newTokens[i].Token;
            newArr[i] = InternString(key, tokenIds, ref nextId);
        }

        List<EditStep> edits = ComputeEditScript(origArr, newArr, maxD: 600);

        List<HighlightSpan>? origSpans = null;
        List<HighlightSpan>? newSpans = null;

        foreach (EditStep step in edits)
        {
            if (step.Op == EditOp.Delete)
            {
                var tok = origTokens[step.OriginalIndex];
                if (ignoreWhitespace && tok.IsWhitespace) continue;
                origSpans ??= [];
                AddMergedSpan(origSpans, tok.Start, tok.Length);
            }
            else if (step.Op == EditOp.Insert)
            {
                var tok = newTokens[step.NewIndex];
                if (ignoreWhitespace && tok.IsWhitespace) continue;
                newSpans ??= [];
                AddMergedSpan(newSpans, tok.Start, tok.Length);
            }
        }

        return (
            origSpans is { Count: > 0 } ? origSpans : Array.Empty<HighlightSpan>(),
            newSpans is { Count: > 0 } ? newSpans : Array.Empty<HighlightSpan>());
    }

    private static int InternString(string value, Dictionary<string, int> table, ref int nextId)
    {
        if (table.TryGetValue(value, out int existing))
        {
            return existing;
        }

        int id = nextId++;
        table[value] = id;
        return id;
    }

    private static (IReadOnlyList<HighlightSpan>, IReadOnlyList<HighlightSpan>) ComputeSimplePrefixSuffixSpans(
        string a,
        string b,
        bool ignoreCase)
    {
        int prefix = 0;
        int minLen = Math.Min(a.Length, b.Length);
        while (prefix < minLen && CharsEqual(a[prefix], b[prefix], ignoreCase))
        {
            prefix++;
        }

        int suffix = 0;
        while (suffix < minLen - prefix && CharsEqual(a[a.Length - 1 - suffix], b[b.Length - 1 - suffix], ignoreCase))
        {
            suffix++;
        }

        int aLen = a.Length - prefix - suffix;
        int bLen = b.Length - prefix - suffix;

        IReadOnlyList<HighlightSpan> aSpans = aLen > 0 ? new[] { new HighlightSpan(prefix, aLen) } : Array.Empty<HighlightSpan>();
        IReadOnlyList<HighlightSpan> bSpans = bLen > 0 ? new[] { new HighlightSpan(prefix, bLen) } : Array.Empty<HighlightSpan>();

        return (aSpans, bSpans);
    }

    private static bool CharsEqual(char x, char y, bool ignoreCase) =>
        ignoreCase ? char.ToUpperInvariant(x) == char.ToUpperInvariant(y) : x == y;

    private static void AddMergedSpan(List<HighlightSpan> spans, int start, int length)
    {
        if (length <= 0) return;

        if (spans.Count > 0)
        {
            HighlightSpan last = spans[^1];
            if (last.StartIndex + last.Length == start)
            {
                spans[^1] = new HighlightSpan(last.StartIndex, last.Length + length);
                return;
            }
        }

        spans.Add(new HighlightSpan(start, length));
    }

    private static List<(int Start, int Length, string Token, bool IsWhitespace)> Tokenize(string text)
    {
        List<(int Start, int Length, string Token, bool IsWhitespace)> tokens = new(Math.Min(text.Length / 3 + 4, 256));
        int i = 0;
        while (i < text.Length)
        {
            int start = i;
            bool isWs = false;
            if (char.IsLetterOrDigit(text[i]) || text[i] == '_')
            {
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                {
                    i++;
                }
            }
            else if (char.IsWhiteSpace(text[i]))
            {
                isWs = true;
                while (i < text.Length && char.IsWhiteSpace(text[i]))
                {
                    i++;
                }
            }
            else
            {
                i++;
            }

            tokens.Add((start, i - start, text.Substring(start, i - start), isWs));
        }

        return tokens;
    }

    private static string NormalizeForComparison(string text, bool ignoreWhitespace, bool ignoreCase)
    {
        string result = text;
        if (ignoreWhitespace && text.Length > 0)
        {
            // Fast path: check if text already has no leading/trailing/non-space/consecutive whitespace
            bool needsRebuild = char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1]);
            if (!needsRebuild)
            {
                bool prevSpace = false;
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (char.IsWhiteSpace(c))
                    {
                        if (c != ' ' || prevSpace)
                        {
                            needsRebuild = true;
                            break;
                        }

                        prevSpace = true;
                    }
                    else
                    {
                        prevSpace = false;
                    }
                }
            }

            if (needsRebuild)
            {
                ReadOnlySpan<char> trimmed = text.AsSpan().Trim();
                StringBuilder sb = new(trimmed.Length);
                bool inSpace = false;
                for (int i = 0; i < trimmed.Length; i++)
                {
                    char c = trimmed[i];
                    if (char.IsWhiteSpace(c))
                    {
                        if (!inSpace)
                        {
                            sb.Append(' ');
                            inSpace = true;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                        inSpace = false;
                    }
                }

                result = sb.ToString();
            }
        }

        if (ignoreCase)
        {
            result = result.ToLowerInvariant();
        }

        return result;
    }

    /// <summary>
    /// Myers O(ND) diff operating on interned integer line IDs with common prefix/suffix trimming.
    /// </summary>
    private static List<EditStep> ComputeEditScript(
        int[] a,
        int[] b,
        int maxD = 4000,
        CancellationToken cancellationToken = default)
    {
        int n = a.Length;
        int m = b.Length;

        int prefix = 0;
        while (prefix < n && prefix < m && a[prefix] == b[prefix])
        {
            prefix++;
        }

        int suffix = 0;
        while (suffix < (n - prefix) && suffix < (m - prefix) &&
               a[n - 1 - suffix] == b[m - 1 - suffix])
        {
            suffix++;
        }

        List<EditStep> result = new(Math.Max(n, m));
        for (int i = 0; i < prefix; i++)
        {
            result.Add(new EditStep(EditOp.Equal, i, i));
        }

        int midN = n - prefix - suffix;
        int midM = m - prefix - suffix;

        if (midN == 0 && midM > 0)
        {
            for (int j = 0; j < midM; j++)
            {
                result.Add(new EditStep(EditOp.Insert, -1, prefix + j));
            }
        }
        else if (midM == 0 && midN > 0)
        {
            for (int i = 0; i < midN; i++)
            {
                result.Add(new EditStep(EditOp.Delete, prefix + i, -1));
            }
        }
        else if (midN > 0 && midM > 0)
        {
            List<EditStep>? myers = RunMyersCore(a, b, prefix, midN, midM, maxD, cancellationToken);
            if (myers is not null)
            {
                result.AddRange(myers);
            }
            else
            {
                for (int i = 0; i < midN; i++)
                {
                    result.Add(new EditStep(EditOp.Delete, prefix + i, -1));
                }

                for (int j = 0; j < midM; j++)
                {
                    result.Add(new EditStep(EditOp.Insert, -1, prefix + j));
                }
            }
        }

        for (int s = 0; s < suffix; s++)
        {
            int origIdx = n - suffix + s;
            int newIdx = m - suffix + s;
            result.Add(new EditStep(EditOp.Equal, origIdx, newIdx));
        }

        return result;
    }

    private static List<EditStep>? RunMyersCore(
        int[] a,
        int[] b,
        int offset,
        int n,
        int m,
        int maxD,
        CancellationToken cancellationToken)
    {
        int limit = Math.Min(n + m, maxD);
        int vOffset = limit;
        int[] v = new int[2 * limit + 1];
        List<int[]> trace = new(Math.Min(limit + 1, 256));

        for (int d = 0; d <= limit; d++)
        {
            if ((d & 0x3F) == 0) cancellationToken.ThrowIfCancellationRequested();

            int[] snapshot = new int[2 * d + 1];
            for (int k = -d; k <= d; k += 2)
            {
                int x;
                if (k == -d || (k != d && v[vOffset + k - 1] < v[vOffset + k + 1]))
                {
                    x = v[vOffset + k + 1];
                }
                else
                {
                    x = v[vOffset + k - 1] + 1;
                }

                int y = x - k;
                while (x < n && y < m && a[offset + x] == b[offset + y])
                {
                    x++;
                    y++;
                }

                v[vOffset + k] = x;
                snapshot[k + d] = x;

                if (x >= n && y >= m)
                {
                    trace.Add(snapshot);
                    return BacktrackMyers(trace, offset, n, m);
                }
            }

            trace.Add(snapshot);
        }

        return null;
    }

    private static List<EditStep> BacktrackMyers(List<int[]> trace, int offset, int n, int m)
    {
        List<EditStep> reversed = new(Math.Max(n, m));
        int x = n;
        int y = m;

        for (int d = trace.Count - 1; d > 0; d--)
        {
            int[] prevV = trace[d - 1];
            int prevOffset = d - 1;
            int k = x - y;

            int prevK;
            if (k == -d || (k != d && prevV[prevOffset + k - 1] < prevV[prevOffset + k + 1]))
            {
                prevK = k + 1;
            }
            else
            {
                prevK = k - 1;
            }

            int prevX = prevV[prevOffset + prevK];
            int prevY = prevX - prevK;

            while (x > prevX && y > prevY)
            {
                reversed.Add(new EditStep(EditOp.Equal, offset + x - 1, offset + y - 1));
                x--;
                y--;
            }

            if (x == prevX)
            {
                reversed.Add(new EditStep(EditOp.Insert, -1, offset + y - 1));
                y--;
            }
            else
            {
                reversed.Add(new EditStep(EditOp.Delete, offset + x - 1, -1));
                x--;
            }
        }

        while (x > 0 && y > 0)
        {
            reversed.Add(new EditStep(EditOp.Equal, offset + x - 1, offset + y - 1));
            x--;
            y--;
        }

        reversed.Reverse();
        return reversed;
    }
}
