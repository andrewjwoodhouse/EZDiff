// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

using System.Text;
using EZDiff.Models;

namespace EZDiff.Services;

public static class CsvDiffService
{
    public const int MaxInteractiveCsvRows = 200_000;
    private const long MaxInteractiveCsvChars = 32_000_000L;
    private const int MaxColumnsPerRow = 256;
    private const int MaxFieldChars = 4_096;

    public sealed record CsvParseResult(
        List<string[]> Rows,
        char Delimiter,
        string EncodingName,
        bool IsTruncated);

    public static CsvParseResult ParseFile(string filePath, CancellationToken cancellationToken = default)
    {
        char delimiter = DetectDelimiter(filePath);

        using FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536);
        using StreamReader reader = new(fs, new UTF8Encoding(false, throwOnInvalidBytes: false), detectEncodingFromByteOrderMarks: true);

        List<string[]> rows = [];
        List<string> currentRow = [];
        StringBuilder field = new();
        bool inQuotes = false;
        bool isTruncated = false;
        long charsRead = 0;

        int ch;
        while ((ch = reader.Read()) != -1)
        {
            charsRead++;
            if ((charsRead & 0x3FFF) == 0) cancellationToken.ThrowIfCancellationRequested();

            if (charsRead > MaxInteractiveCsvChars)
            {
                isTruncated = true;
                break;
            }

            char c = (char)ch;
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (reader.Peek() == '"')
                    {
                        reader.Read();
                        field.Append('"');
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else if (c == '\r')
                {
                    if (reader.Peek() == '\n') reader.Read();
                    if (field.Length < MaxFieldChars) field.Append(" ↵ ");
                }
                else if (c == '\n')
                {
                    if (field.Length < MaxFieldChars) field.Append(" ↵ ");
                }
                else
                {
                    if (field.Length < MaxFieldChars) field.Append(c);
                }
            }
            else
            {
                if (c == '"' && field.Length == 0)
                {
                    inQuotes = true;
                }
                else if (c == delimiter)
                {
                    if (currentRow.Count < MaxColumnsPerRow)
                    {
                        currentRow.Add(field.ToString());
                    }
                    else
                    {
                        isTruncated = true;
                    }

                    field.Clear();
                }
                else if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && reader.Peek() == '\n') reader.Read();
                    if (currentRow.Count < MaxColumnsPerRow) currentRow.Add(field.ToString());
                    field.Clear();
                    rows.Add(currentRow.ToArray());
                    currentRow.Clear();

                    if (rows.Count >= MaxInteractiveCsvRows)
                    {
                        isTruncated = true;
                        break;
                    }
                }
                else
                {
                    if (field.Length < MaxFieldChars) field.Append(c);
                }
            }
        }

        if (field.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(field.ToString());
            rows.Add(currentRow.ToArray());
        }

        string encName = reader.CurrentEncoding is UTF8Encoding ? "UTF-8" : reader.CurrentEncoding.EncodingName;
        return new CsvParseResult(rows, delimiter, encName, isTruncated);
    }

    public static List<TextDiffService.DiffLineInput> BuildFormattedTableLines(CsvParseResult parsed)
    {
        List<TextDiffService.DiffLineInput> inputs = new(parsed.Rows.Count);
        if (parsed.Rows.Count == 0)
        {
            return inputs;
        }

        string[] headers = parsed.Rows[0];
        inputs.Add(new TextDiffService.DiffLineInput(
            string.Join("  |  ", headers.Select((h, idx) => string.IsNullOrWhiteSpace(h) ? $"Col {idx + 1}" : h.Trim())),
            SectionTag: "Header",
            IsHeading: true));

        StringBuilder sb = new(128);
        for (int r = 1; r < parsed.Rows.Count; r++)
        {
            string[] cols = parsed.Rows[r];
            sb.Clear();
            int colCount = Math.Max(cols.Length, headers.Length);
            for (int c = 0; c < colCount; c++)
            {
                if (c > 0) sb.Append("  |  ");
                string colName = c < headers.Length && !string.IsNullOrWhiteSpace(headers[c])
                    ? headers[c].Trim()
                    : $"Col {c + 1}";
                string val = c < cols.Length ? cols[c] : string.Empty;
                sb.Append(colName).Append(": ").Append(val);
            }

            inputs.Add(new TextDiffService.DiffLineInput(
                sb.ToString(),
                SectionTag: $"Row {r}",
                IsHeading: false));
        }

        return inputs;
    }

    private static char DetectDelimiter(string filePath)
    {
        if (Path.GetExtension(filePath).Equals(".tsv", StringComparison.OrdinalIgnoreCase))
        {
            return '\t';
        }

        try
        {
            using FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using StreamReader sr = new(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string? firstLine = sr.ReadLine();
            if (string.IsNullOrEmpty(firstLine)) return ',';

            int commas = 0, tabs = 0, semis = 0;
            bool inQ = false;
            foreach (char c in firstLine)
            {
                if (c == '"') inQ = !inQ;
                else if (!inQ)
                {
                    if (c == ',') commas++;
                    else if (c == '\t') tabs++;
                    else if (c == ';') semis++;
                }
            }

            if (tabs > commas && tabs >= semis) return '\t';
            if (semis > commas && semis > tabs) return ';';
            return ',';
        }
        catch
        {
            return ',';
        }
    }
}

