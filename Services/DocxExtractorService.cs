// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using EZDiff.Models;

namespace EZDiff.Services;

public static partial class DocxExtractorService
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
    private static readonly XNamespace DcTerms = "http://purl.org/dc/terms/";

    /// <summary>Maximum decompressed bytes permitted for any single XML part (32 MB).</summary>
    public const long MaxEntryDecompressedBytes = 32L * 1024L * 1024L;

    /// <summary>Maximum total decompressed bytes permitted across an entire .docx archive (64 MB).</summary>
    public const long MaxArchiveDecompressedBytes = 64L * 1024L * 1024L;

    private const int MaxOptionalPartCount = 64;
    private const int MaxElementDepth = 128;

    private static readonly XmlReaderSettings SafeXmlSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = 32_000_000,
        MaxCharactersFromEntities = 0,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        CloseInput = false
    };

    public static DocxDocumentContent Extract(string filePath, CancellationToken cancellationToken = default)
    {
        using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using ZipArchive archive = new(stream, ZipArchiveMode.Read);

        List<DocxBlock> blocks = [];
        Dictionary<string, string> properties = new(StringComparer.OrdinalIgnoreCase);
        int paragraphCount = 0;
        int tableCount = 0;
        bool hasTrackedChanges = false;
        long totalBytesRead = 0;

        ExtractCoreProperties(archive, properties, ref totalBytesRead);

        // Headers (sorted deterministically, bounded part count)
        foreach (ZipArchiveEntry headerEntry in archive.Entries
            .Where(e => e.FullName.StartsWith("word/header", StringComparison.OrdinalIgnoreCase)
                     && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
            .Take(MaxOptionalPartCount))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ExtractPartParagraphs(headerEntry, "Header", blocks, ref hasTrackedChanges, ref totalBytesRead);
        }

        // Main document body
        ZipArchiveEntry? docEntry = FileDetectorService.FindArchiveEntryIgnoreCase(archive, "word/document.xml");
        if (docEntry is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            XDocument xdoc = LoadXmlSafe(docEntry, ref totalBytesRead);
            XElement? body = xdoc.Root?.Element(W + "body");
            if (body is not null)
            {
                foreach (XElement child in body.Elements())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (child.Name == W + "p")
                    {
                        string text = ExtractParagraphText(child, ref hasTrackedChanges);
                        (string tag, bool isHeading) = GetParagraphStyleTag(child);
                        paragraphCount++;
                        blocks.Add(new DocxBlock
                        {
                            SectionTag = tag,
                            Text = text,
                            IsHeading = isHeading
                        });
                    }
                    else if (child.Name == W + "tbl")
                    {
                        tableCount++;
                        int rowNumber = 0;
                        foreach (XElement row in child.Elements(W + "tr"))
                        {
                            rowNumber++;
                            List<string> cellTexts = [];
                            foreach (XElement cell in row.Elements(W + "tc"))
                            {
                                List<string> cellParagraphs = [];
                                foreach (XElement p in cell.Elements(W + "p"))
                                {
                                    string pt = ExtractParagraphText(p, ref hasTrackedChanges);
                                    if (!string.IsNullOrEmpty(pt))
                                    {
                                        cellParagraphs.Add(pt);
                                    }
                                }

                                cellTexts.Add(string.Join(" / ", cellParagraphs));
                            }

                            blocks.Add(new DocxBlock
                            {
                                SectionTag = $"Table {tableCount} · R{rowNumber}",
                                Text = string.Join("  |  ", cellTexts),
                                IsHeading = rowNumber == 1
                            });
                        }
                    }
                }
            }
        }

        // Footnotes
        ZipArchiveEntry? footnotesEntry = FileDetectorService.FindArchiveEntryIgnoreCase(archive, "word/footnotes.xml");
        if (footnotesEntry is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ExtractNotes(footnotesEntry, "footnote", "Footnote", blocks, ref hasTrackedChanges, ref totalBytesRead);
        }

        // Endnotes
        ZipArchiveEntry? endnotesEntry = FileDetectorService.FindArchiveEntryIgnoreCase(archive, "word/endnotes.xml");
        if (endnotesEntry is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ExtractNotes(endnotesEntry, "endnote", "Endnote", blocks, ref hasTrackedChanges, ref totalBytesRead);
        }

        // Comments
        ZipArchiveEntry? commentsEntry = FileDetectorService.FindArchiveEntryIgnoreCase(archive, "word/comments.xml");
        if (commentsEntry is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ExtractComments(commentsEntry, blocks, ref hasTrackedChanges, ref totalBytesRead);
        }

        // Footers (bounded part count)
        foreach (ZipArchiveEntry footerEntry in archive.Entries
            .Where(e => e.FullName.StartsWith("word/footer", StringComparison.OrdinalIgnoreCase)
                     && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
            .Take(MaxOptionalPartCount))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ExtractPartParagraphs(footerEntry, "Footer", blocks, ref hasTrackedChanges, ref totalBytesRead);
        }

        return new DocxDocumentContent
        {
            Blocks = blocks,
            Properties = properties,
            ParagraphCount = paragraphCount,
            TableCount = tableCount,
            HasTrackedChanges = hasTrackedChanges
        };
    }

    public static List<MetadataDiffItem> CompareProperties(
        Dictionary<string, string> originalProps,
        Dictionary<string, string> newProps)
    {
        string[] orderedKeys = ["Title", "Subject", "Author", "Last Modified By", "Revision", "Created", "Modified"];
        HashSet<string> allKeys = new(orderedKeys, StringComparer.OrdinalIgnoreCase);
        foreach (string key in originalProps.Keys) allKeys.Add(key);
        foreach (string key in newProps.Keys) allKeys.Add(key);

        List<MetadataDiffItem> diffs = [];
        foreach (string key in allKeys)
        {
            originalProps.TryGetValue(key, out string? origVal);
            newProps.TryGetValue(key, out string? newVal);
            origVal ??= string.Empty;
            newVal ??= string.Empty;

            if (string.IsNullOrEmpty(origVal) && string.IsNullOrEmpty(newVal))
            {
                continue;
            }

            if (string.Equals(origVal, newVal, StringComparison.Ordinal))
            {
                continue;
            }

            DiffRowKind kind = string.IsNullOrEmpty(origVal)
                ? DiffRowKind.Added
                : string.IsNullOrEmpty(newVal)
                    ? DiffRowKind.Removed
                    : DiffRowKind.Modified;

            diffs.Add(new MetadataDiffItem
            {
                PropertyName = key,
                OriginalValue = origVal,
                NewValue = newVal,
                Kind = kind
            });
        }

        return diffs;
    }

    /// <summary>
    /// Creates a valid minimal OpenXML .docx file from structured paragraphs and tables.
    /// Useful for sample documents and testing.
    /// </summary>
    public static void CreateSampleDocx(
        string outputPath,
        string title,
        string author,
        string revision,
        List<(string Style, string Text)> paragraphs,
        List<string[]>? tableRows = null,
        string? headerText = null,
        string? footerText = null)
    {
        string? directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using FileStream fs = new(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using ZipArchive archive = new(fs, ZipArchiveMode.Create);

        WriteZipEntry(archive, "[Content_Types].xml", BuildContentTypesXml(headerText is not null, footerText is not null));
        WriteZipEntry(archive, "_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
              <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/>
            </Relationships>
            """);

        WriteZipEntry(archive, "word/_rels/document.xml.rels", BuildDocumentRelsXml(headerText is not null, footerText is not null));

        XElement coreProps = new(Cp + "coreProperties",
            new XAttribute(XNamespace.Xmlns + "cp", Cp),
            new XAttribute(XNamespace.Xmlns + "dc", Dc),
            new XAttribute(XNamespace.Xmlns + "dcterms", DcTerms),
            new XElement(Dc + "title", title),
            new XElement(Dc + "creator", author),
            new XElement(Cp + "lastModifiedBy", author),
            new XElement(Cp + "revision", revision));
        WriteZipEntry(archive, "docProps/core.xml", new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), coreProps).ToString());

        XElement body = new(W + "body");
        foreach ((string style, string text) in paragraphs)
        {
            XElement p = new(W + "p");
            if (!string.IsNullOrEmpty(style))
            {
                p.Add(new XElement(W + "pPr", new XElement(W + "pStyle", new XAttribute(W + "val", style))));
            }

            p.Add(new XElement(W + "r", new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text)));
            body.Add(p);
        }

        if (tableRows is { Count: > 0 })
        {
            XElement tbl = new(W + "tbl");
            foreach (string[] rowCells in tableRows)
            {
                XElement tr = new(W + "tr");
                foreach (string cellText in rowCells)
                {
                    tr.Add(new XElement(W + "tc",
                        new XElement(W + "p",
                            new XElement(W + "r",
                                new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), cellText)))));
                }

                tbl.Add(tr);
            }

            body.Add(tbl);
        }

        body.Add(new XElement(W + "sectPr"));

        XDocument documentXml = new(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(W + "document", new XAttribute(XNamespace.Xmlns + "w", W), body));
        WriteZipEntry(archive, "word/document.xml", documentXml.ToString());

        if (headerText is not null)
        {
            XDocument hdr = new(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(W + "hdr", new XAttribute(XNamespace.Xmlns + "w", W),
                    new XElement(W + "p",
                        new XElement(W + "r",
                            new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), headerText)))));
            WriteZipEntry(archive, "word/header1.xml", hdr.ToString());
        }

        if (footerText is not null)
        {
            XDocument ftr = new(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(W + "ftr", new XAttribute(XNamespace.Xmlns + "w", W),
                    new XElement(W + "p",
                        new XElement(W + "r",
                            new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), footerText)))));
            WriteZipEntry(archive, "word/footer1.xml", ftr.ToString());
        }
    }

    private static void ExtractCoreProperties(ZipArchive archive, Dictionary<string, string> properties, ref long totalBytesRead)
    {
        ZipArchiveEntry? coreEntry = FileDetectorService.FindArchiveEntryIgnoreCase(archive, "docProps/core.xml");
        if (coreEntry is null)
        {
            return;
        }

        try
        {
            XDocument xdoc = LoadXmlSafe(coreEntry, ref totalBytesRead);
            XElement? root = xdoc.Root;
            if (root is null) return;

            TryAddProperty(properties, "Title", root.Element(Dc + "title")?.Value);
            TryAddProperty(properties, "Subject", root.Element(Dc + "subject")?.Value);
            TryAddProperty(properties, "Author", root.Element(Dc + "creator")?.Value);
            TryAddProperty(properties, "Last Modified By", root.Element(Cp + "lastModifiedBy")?.Value);
            TryAddProperty(properties, "Revision", root.Element(Cp + "revision")?.Value);
            TryAddProperty(properties, "Created", FormatIsoTimestamp(root.Element(DcTerms + "created")?.Value));
            TryAddProperty(properties, "Modified", FormatIsoTimestamp(root.Element(DcTerms + "modified")?.Value));
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (XmlException)
        {
            // Ignore malformed optional metadata XML.
        }
    }

    private static void ExtractPartParagraphs(ZipArchiveEntry entry, string sectionLabel, List<DocxBlock> blocks, ref bool hasTrackedChanges, ref long totalBytesRead)
    {
        try
        {
            XDocument xdoc = LoadXmlSafe(entry, ref totalBytesRead);
            if (xdoc.Root is null) return;

            foreach (XElement p in xdoc.Root.Elements(W + "p"))
            {
                string text = ExtractParagraphText(p, ref hasTrackedChanges);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    blocks.Add(new DocxBlock
                    {
                        SectionTag = sectionLabel,
                        Text = text,
                        IsHeading = false
                    });
                }
            }
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (XmlException)
        {
            // Ignore malformed optional parts.
        }
    }

    private static void ExtractNotes(ZipArchiveEntry entry, string elementName, string label, List<DocxBlock> blocks, ref bool hasTrackedChanges, ref long totalBytesRead)
    {
        try
        {
            XDocument xdoc = LoadXmlSafe(entry, ref totalBytesRead);
            if (xdoc.Root is null) return;

            foreach (XElement note in xdoc.Root.Elements(W + elementName))
            {
                string? type = note.Attribute(W + "type")?.Value;
                if (type is "separator" or "continuationSeparator")
                {
                    continue;
                }

                string id = note.Attribute(W + "id")?.Value ?? string.Empty;
                List<string> lines = [];
                foreach (XElement p in note.Elements(W + "p"))
                {
                    string text = ExtractParagraphText(p, ref hasTrackedChanges);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        lines.Add(text);
                    }
                }

                if (lines.Count > 0)
                {
                    blocks.Add(new DocxBlock
                    {
                        SectionTag = string.IsNullOrEmpty(id) ? label : $"{label} {id}",
                        Text = string.Join(" ", lines),
                        IsHeading = false
                    });
                }
            }
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (XmlException)
        {
            // Ignore malformed note parts.
        }
    }

    private static void ExtractComments(ZipArchiveEntry entry, List<DocxBlock> blocks, ref bool hasTrackedChanges, ref long totalBytesRead)
    {
        try
        {
            XDocument xdoc = LoadXmlSafe(entry, ref totalBytesRead);
            if (xdoc.Root is null) return;

            foreach (XElement comment in xdoc.Root.Elements(W + "comment"))
            {
                string author = comment.Attribute(W + "author")?.Value ?? "Comment";
                List<string> lines = [];
                foreach (XElement p in comment.Elements(W + "p"))
                {
                    string text = ExtractParagraphText(p, ref hasTrackedChanges);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        lines.Add(text);
                    }
                }

                if (lines.Count > 0)
                {
                    blocks.Add(new DocxBlock
                    {
                        SectionTag = $"Comment ({author})",
                        Text = string.Join(" ", lines),
                        IsHeading = false
                    });
                }
            }
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (XmlException)
        {
            // Ignore malformed comment parts.
        }
    }

    private static (string Tag, bool IsHeading) GetParagraphStyleTag(XElement paragraph)
    {
        XElement? pPr = paragraph.Element(W + "pPr");
        string? styleVal = pPr?.Element(W + "pStyle")?.Attribute(W + "val")?.Value;

        if (!string.IsNullOrEmpty(styleVal))
        {
            if (styleVal.Equals("Title", StringComparison.OrdinalIgnoreCase))
            {
                return ("Title", true);
            }

            if (styleVal.Equals("Subtitle", StringComparison.OrdinalIgnoreCase))
            {
                return ("Subtitle", true);
            }

            if (styleVal.StartsWith("Heading", StringComparison.OrdinalIgnoreCase))
            {
                string level = styleVal["Heading".Length..].Trim();
                return (string.IsNullOrEmpty(level) ? "Heading" : $"Heading {level}", true);
            }

            if (styleVal.Contains("List", StringComparison.OrdinalIgnoreCase))
            {
                return ("List", false);
            }
        }

        if (pPr?.Element(W + "numPr") is not null)
        {
            return ("List", false);
        }

        return (string.Empty, false);
    }

    private static string ExtractParagraphText(XElement paragraph, ref bool hasTrackedChanges)
    {
        StringBuilder sb = new();
        AppendNodeText(paragraph, sb, ref hasTrackedChanges, depth: 0);
        return sb.ToString();
    }

    private static void AppendNodeText(XElement element, StringBuilder sb, ref bool hasTrackedChanges, int depth)
    {
        if (depth >= MaxElementDepth)
        {
            return;
        }

        foreach (XElement child in element.Elements())
        {
            if (child.Name == W + "pPr" || child.Name == W + "rPr")
            {
                continue;
            }

            if (child.Name == W + "del")
            {
                hasTrackedChanges = true;
                continue;
            }

            if (child.Name == W + "ins")
            {
                hasTrackedChanges = true;
                AppendNodeText(child, sb, ref hasTrackedChanges, depth + 1);
                continue;
            }

            if (child.Name == W + "t")
            {
                sb.Append(child.Value);
            }
            else if (child.Name == W + "tab")
            {
                sb.Append('\t');
            }
            else if (child.Name == W + "br" || child.Name == W + "cr")
            {
                sb.Append(" ↵ ");
            }
            else if (child.Name == W + "noBreakHyphen")
            {
                sb.Append('-');
            }
            else if (child.Name == W + "r" || child.Name == W + "hyperlink" || child.Name == W + "smartTag" || child.Name == W + "sdt" || child.Name == W + "sdtContent")
            {
                AppendNodeText(child, sb, ref hasTrackedChanges, depth + 1);
            }
        }
    }

    private static XDocument LoadXmlSafe(ZipArchiveEntry entry, ref long totalArchiveBytes)
    {
        long remainingArchiveBudget = MaxArchiveDecompressedBytes - totalArchiveBytes;
        if (remainingArchiveBudget <= 0)
        {
            throw new InvalidDataException($"Word document exceeded the maximum safe decompressed size limit ({FileMetadata.FormatByteSize(MaxArchiveDecompressedBytes)}).");
        }

        long entryLimit = Math.Min(MaxEntryDecompressedBytes, remainingArchiveBudget);
        if (entry.Length > entryLimit)
        {
            throw new InvalidDataException($"Word document part '{entry.FullName}' exceeds the safe size limit ({FileMetadata.FormatByteSize(entryLimit)}).");
        }

        using Stream rawStream = entry.Open();
        using BoundedReadStream bounded = new(rawStream, entryLimit, entry.FullName);
        using XmlReader reader = XmlReader.Create(bounded, SafeXmlSettings);
        XDocument doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        totalArchiveBytes += bounded.BytesRead;
        return doc;
    }

    private static void TryAddProperty(Dictionary<string, string> dict, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            dict[key] = value.Trim();
        }
    }

    private static string? FormatIsoTimestamp(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return DateTimeOffset.TryParse(raw, out DateTimeOffset dto)
            ? dto.LocalDateTime.ToString("yyyy-MM-dd HH:mm")
            : raw.Trim();
    }

    private static void WriteZipEntry(ZipArchive archive, string entryPath, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(entryPath, CompressionLevel.Optimal);
        using StreamWriter writer = new(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private static string BuildContentTypesXml(bool hasHeader, bool hasFooter)
    {
        StringBuilder sb = new();
        sb.AppendLine("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
        sb.AppendLine("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">""");
        sb.AppendLine("""  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>""");
        sb.AppendLine("""  <Default Extension="xml" ContentType="application/xml"/>""");
        sb.AppendLine("""  <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>""");
        sb.AppendLine("""  <Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/>""");
        if (hasHeader)
        {
            sb.AppendLine("""  <Override PartName="/word/header1.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.header+xml"/>""");
        }

        if (hasFooter)
        {
            sb.AppendLine("""  <Override PartName="/word/footer1.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml"/>""");
        }

        sb.AppendLine("</Types>");
        return sb.ToString();
    }

    private static string BuildDocumentRelsXml(bool hasHeader, bool hasFooter)
    {
        StringBuilder sb = new();
        sb.AppendLine("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
        sb.AppendLine("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">""");
        if (hasHeader)
        {
            sb.AppendLine("""  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/header" Target="header1.xml"/>""");
        }

        if (hasFooter)
        {
            sb.AppendLine("""  <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/footer" Target="footer1.xml"/>""");
        }

        sb.AppendLine("</Relationships>");
        return sb.ToString();
    }

    /// <summary>
    /// Enforces a hard decompressed byte limit on a ZIP stream to prevent decompression bombs.
    /// </summary>
    private sealed partial class BoundedReadStream(Stream inner, long maxBytes, string entryName) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => BytesRead;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = inner.Read(buffer, offset, count);
            TrackBytes(read);
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            int read = inner.Read(buffer);
            TrackBytes(read);
            return read;
        }

        private void TrackBytes(int read)
        {
            BytesRead += read;
            if (BytesRead > maxBytes)
            {
                throw new InvalidDataException($"Archive entry '{entryName}' exceeded maximum safe decompressed size ({FileMetadata.FormatByteSize(maxBytes)}).");
            }
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
