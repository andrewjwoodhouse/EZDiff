// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using EZDiff.Models;

namespace EZDiff.Services;

public static class FileDetectorService
{
    private static readonly HashSet<string> KnownTextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".csv", ".tsv", ".log", ".ini", ".cfg", ".conf",
        ".json", ".jsonc", ".xml", ".xaml", ".csproj", ".vbproj", ".fsproj", ".slnx", ".sln",
        ".props", ".targets", ".config", ".manifest", ".appxmanifest",
        ".html", ".htm", ".css", ".scss", ".less", ".svg",
        ".js", ".mjs", ".cjs", ".ts", ".tsx", ".jsx",
        ".cs", ".vb", ".fs", ".c", ".h", ".cpp", ".hpp", ".cc", ".cxx",
        ".py", ".java", ".kt", ".go", ".rs", ".rb", ".php", ".swift", ".dart",
        ".sql", ".yaml", ".yml", ".toml", ".ps1", ".psm1", ".psd1", ".bat", ".cmd", ".sh", ".zsh",
        ".gitignore", ".gitattributes", ".editorconfig", ".env", ".rtf", ".diff", ".patch"
    };

    private static readonly HashSet<string> KnownImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".ico"
    };

    private static readonly HashSet<string> KnownArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".msix", ".appx", ".nupkg", ".jar", ".war", ".whl", ".epub", ".vsix"
    };

    private static readonly HashSet<string> KnownCsvExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".csv", ".tsv"
    };

    private static readonly HashSet<string> KnownBinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bin", ".exe", ".dll", ".pdb", ".lib", ".obj", ".so", ".dylib",
        ".psd", ".mp3", ".wav", ".flac", ".ogg", ".mp4", ".mkv", ".avi", ".mov",
        ".7z", ".rar", ".gz", ".tar", ".xz", ".iso", ".msi",
        ".pdf", ".doc", ".xls", ".ppt", ".sqlite", ".db", ".dat", ".wasm", ".class", ".pyc"
    };

    public static async Task<FileMetadata> InspectFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        FileInfo info = new(filePath);
        if (!info.Exists)
        {
            throw new FileNotFoundException($"File not found: {filePath}", filePath);
        }

        string sha256 = await ComputeSha256Async(filePath, cancellationToken);
        (DetectedFileKind kind, string encodingName) = DetectKindAndEncoding(filePath, info.Extension);

        return new FileMetadata
        {
            FullPath = info.FullName,
            FileName = info.Name,
            DirectoryPath = info.DirectoryName ?? string.Empty,
            Extension = info.Extension,
            SizeBytes = info.Length,
            LastModified = info.LastWriteTimeUtc,
            Sha256Full = sha256,
            DetectedKind = kind,
            EncodingName = encodingName
        };
    }

    public static (DetectedFileKind Kind, string EncodingName) DetectKindAndEncoding(string filePath, string extension)
    {
        if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
        {
            return IsValidOpenXmlArchive(filePath, "word/document.xml")
                ? (DetectedFileKind.Docx, "OpenXML (.docx)")
                : (DetectedFileKind.Binary, "Binary (Invalid .docx)");
        }

        if (extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            return IsValidOpenXmlArchive(filePath, "xl/workbook.xml")
                ? (DetectedFileKind.Xlsx, "OpenXML (.xlsx)")
                : (DetectedFileKind.Binary, "Binary (Invalid .xlsx)");
        }

        if (KnownImageExtensions.Contains(extension))
        {
            return IsLikelyValidImageHeader(filePath, extension)
                ? (DetectedFileKind.Image, $"Image ({extension.TrimStart('.').ToUpperInvariant()})")
                : (DetectedFileKind.Binary, $"Binary (Invalid {extension.ToLowerInvariant()})");
        }

        if (KnownArchiveExtensions.Contains(extension))
        {
            return IsValidZipArchive(filePath)
                ? (DetectedFileKind.Archive, $"ZIP Archive ({extension.TrimStart('.').ToUpperInvariant()})")
                : (DetectedFileKind.Binary, "Binary");
        }

        if (KnownCsvExtensions.Contains(extension))
        {
            return (DetectedFileKind.Csv, extension.Equals(".tsv", StringComparison.OrdinalIgnoreCase) ? "TSV Table" : "CSV Table");
        }

        byte[] sample = ReadSampleBytes(filePath, 8192);

        if (sample.Length == 0)
        {
            return KnownBinaryExtensions.Contains(extension)
                ? (DetectedFileKind.Binary, "Binary")
                : (DetectedFileKind.Text, "UTF-8 (Empty)");
        }

        // Check Unicode BOMs first
        if (sample.Length >= 3 && sample[0] == 0xEF && sample[1] == 0xBB && sample[2] == 0xBF)
        {
            return (DetectedFileKind.Text, "UTF-8 (BOM)");
        }

        if (sample.Length >= 2 && sample[0] == 0xFF && sample[1] == 0xFE)
        {
            if (sample.Length >= 4 && sample[2] == 0x00 && sample[3] == 0x00)
            {
                return (DetectedFileKind.Text, "UTF-32 LE");
            }

            return (DetectedFileKind.Text, "UTF-16 LE");
        }

        if (sample.Length >= 2 && sample[0] == 0xFE && sample[1] == 0xFF)
        {
            return (DetectedFileKind.Text, "UTF-16 BE");
        }

        // Known binary extension overrides heuristic sniffing
        if (KnownBinaryExtensions.Contains(extension))
        {
            return (DetectedFileKind.Binary, "Binary");
        }

        // Content inspection: null bytes or high ratio of control bytes indicate binary
        int controlBytes = 0;
        bool hasNullByte = false;
        foreach (byte b in sample)
        {
            if (b == 0x00)
            {
                hasNullByte = true;
                break;
            }

            if (b < 0x20 && b != 0x09 && b != 0x0A && b != 0x0D && b != 0x0C && b != 0x0B)
            {
                controlBytes++;
            }
        }

        if (hasNullByte)
        {
            return (DetectedFileKind.Binary, "Binary");
        }

        double controlRatio = (double)controlBytes / sample.Length;
        if (controlRatio > 0.05 && !KnownTextExtensions.Contains(extension))
        {
            return (DetectedFileKind.Binary, "Binary");
        }

        if (KnownTextExtensions.Contains(extension) || controlRatio <= 0.02)
        {
            bool validUtf8 = IsValidUtf8(sample);
            return (DetectedFileKind.Text, validUtf8 ? "UTF-8" : "ANSI / Extended");
        }

        return (DetectedFileKind.Binary, "Binary");
    }

    public static bool IsValidDocxArchive(string filePath) =>
        IsValidOpenXmlArchive(filePath, "word/document.xml");

    public static bool IsValidXlsxArchive(string filePath) =>
        IsValidOpenXmlArchive(filePath, "xl/workbook.xml");

    public static bool IsValidZipArchive(string filePath)
    {
        try
        {
            using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length < 4) return false;
            Span<byte> header = stackalloc byte[4];
            if (stream.Read(header) < 4 || header[0] != 0x50 || header[1] != 0x4B) return false;
            stream.Position = 0;
            using ZipArchive archive = new(stream, ZipArchiveMode.Read, leaveOpen: false);
            _ = archive.Entries.Count;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static ZipArchiveEntry? FindArchiveEntryIgnoreCase(ZipArchive archive, string normalizedPath)
    {
        ZipArchiveEntry? exact = archive.GetEntry(normalizedPath);
        if (exact is not null) return exact;

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string candidate = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (string.Equals(candidate, normalizedPath, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return null;
    }

    private static bool IsLikelyValidImageHeader(string filePath, string extension)
    {
        try
        {
            byte[] header = ReadSampleBytes(filePath, 16);
            if (header.Length < 4) return false;

            // PNG: 89 50 4E 47
            if (header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47) return true;
            // JPEG: FF D8 FF
            if (header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF) return true;
            // GIF: GIF8
            if (header[0] == 0x47 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x38) return true;
            // BMP: BM
            if (header[0] == 0x42 && header[1] == 0x4D) return true;
            // WebP: RIFF....WEBP
            if (header.Length >= 12 && header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46
                && header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50) return true;
            // TIFF: II*\0 or MM\0*
            if ((header[0] == 0x49 && header[1] == 0x49 && header[2] == 0x2A && header[3] == 0x00)
                || (header[0] == 0x4D && header[1] == 0x4D && header[2] == 0x00 && header[3] == 0x2A)) return true;
            // ICO / CUR: 00 00 01 00 or 00 00 02 00
            if (header[0] == 0x00 && header[1] == 0x00 && (header[2] == 0x01 || header[2] == 0x02) && header[3] == 0x00) return true;

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsValidOpenXmlArchive(string filePath, string requiredEntry)
    {
        try
        {
            using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length < 4)
            {
                return false;
            }

            Span<byte> header = stackalloc byte[4];
            if (stream.Read(header) < 4 || header[0] != 0x50 || header[1] != 0x4B)
            {
                return false;
            }

            stream.Position = 0;
            using ZipArchive archive = new(stream, ZipArchiveMode.Read, leaveOpen: false);
            return FindArchiveEntryIgnoreCase(archive, requiredEntry) is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Maximum lines loaded in interactive text mode to prevent OOM on multi-GB logs.</summary>
    public const int MaxInteractiveTextLines = 500_000;

    /// <summary>Maximum characters loaded in interactive text mode (~32M chars / ~64 MB in UTF-16).</summary>
    public const long MaxInteractiveTextChars = 32_000_000L;

    /// <summary>Maximum characters kept per individual line so DirectWrite/WinUI TextBlock never stalls on minified single-line files.</summary>
    public const int MaxCharsPerLine = 16_384;

    public static (string[] Lines, string EncodingName, bool IsTruncated) ReadAllTextLines(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536);
        using StreamReader reader = new(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false), detectEncodingFromByteOrderMarks: true);
        List<string> lines = [];
        long totalChars = 0;
        bool isTruncated = false;

        StringBuilder lineBuf = new(256);
        int ch;
        bool lineOverflowed = false;

        while ((ch = reader.Read()) != -1)
        {
            if ((totalChars & 0x3FFF) == 0) cancellationToken.ThrowIfCancellationRequested();

            char c = (char)ch;
            if (c == '\r' || c == '\n')
            {
                if (c == '\r' && reader.Peek() == '\n') reader.Read();

                if (lineOverflowed)
                {
                    lineBuf.Append(" … [line truncated]");
                    isTruncated = true;
                }

                lines.Add(lineBuf.ToString());
                lineBuf.Clear();
                lineOverflowed = false;
                totalChars += 2;

                if (lines.Count >= MaxInteractiveTextLines || totalChars >= MaxInteractiveTextChars)
                {
                    if (reader.Peek() != -1) isTruncated = true;
                    break;
                }
            }
            else if (lineBuf.Length < MaxCharsPerLine)
            {
                lineBuf.Append(c);
                totalChars++;
                if (totalChars >= MaxInteractiveTextChars)
                {
                    isTruncated = true;
                    break;
                }
            }
            else
            {
                lineOverflowed = true;
                totalChars++;
                if (totalChars >= MaxInteractiveTextChars * 2)
                {
                    isTruncated = true;
                    break;
                }
            }
        }

        if (lineBuf.Length > 0 || lineOverflowed)
        {
            if (lineOverflowed)
            {
                lineBuf.Append(" … [line truncated]");
                isTruncated = true;
            }

            lines.Add(lineBuf.ToString());
        }

        string encodingName = reader.CurrentEncoding.EncodingName;
        if (reader.CurrentEncoding is UTF8Encoding)
        {
            encodingName = "UTF-8";
        }

        return (lines.ToArray(), encodingName, isTruncated);
    }

    private static byte[] ReadSampleBytes(string filePath, int maxBytes)
    {
        using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        int toRead = (int)Math.Min(maxBytes, stream.Length);
        byte[] buffer = new byte[toRead];
        int totalRead = 0;
        while (totalRead < toRead)
        {
            int read = stream.Read(buffer, totalRead, toRead - totalRead);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
        }

        if (totalRead < toRead)
        {
            Array.Resize(ref buffer, totalRead);
        }

        return buffer;
    }

    private static bool IsValidUtf8(byte[] data)
    {
        try
        {
            UTF8Encoding strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            _ = strictUtf8.GetString(data);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

