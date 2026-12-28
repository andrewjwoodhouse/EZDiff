// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using EZDiff.Models;

namespace EZDiff.Services;

public sealed class XlsxWorkbookContent
{
    public List<DocxBlock> Blocks { get; init; } = [];
    public Dictionary<string, string> Properties { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public int SheetCount { get; init; }
    public int TotalRowCount { get; init; }
}

public static partial class XlsxExtractorService
{
    private static readonly XNamespace MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PkgRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
    private static readonly XNamespace DcTerms = "http://purl.org/dc/terms/";

    private const long MaxEntryDecompressedBytes = 32L * 1024L * 1024L;
    private const long MaxArchiveDecompressedBytes = 64L * 1024L * 1024L;
    private const int MaxSheets = 64;
    private const int MaxRowsPerSheet = 100_000;
    private const int MaxCellsPerRow = 256;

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

    public static XlsxWorkbookContent Extract(string filePath, CancellationToken cancellationToken = default)
    {
        using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using ZipArchive archive = new(stream, ZipArchiveMode.Read);

        long totalBytesRead = 0;
        Dictionary<string, string> properties = new(StringComparer.OrdinalIgnoreCase);
        ExtractCoreProperties(archive, properties, ref totalBytesRead);

        List<string> sharedStrings = ExtractSharedStrings(archive, ref totalBytesRead, cancellationToken);
        List<(string Name, string EntryPath)> sheets = ResolveSheets(archive, ref totalBytesRead);

        List<DocxBlock> blocks = [];
        int totalRows = 0;

        foreach ((string sheetName, string entryPath) in sheets.Take(MaxSheets))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ZipArchiveEntry? sheetEntry = FileDetectorService.FindArchiveEntryIgnoreCase(archive, entryPath);
            if (sheetEntry is null)
            {
                continue;
            }

            blocks.Add(new DocxBlock
            {
                SectionTag = "Sheet",
                Text = $"Worksheet: {sheetName}",
                IsHeading = true
            });

            XDocument sheetXml = LoadXmlSafe(sheetEntry, ref totalBytesRead);
            XElement? sheetData = sheetXml.Root?.Element(MainNs + "sheetData");
            if (sheetData is null)
            {
                continue;
            }

            int rowCounter = 0;
            foreach (XElement rowElem in sheetData.Elements(MainNs + "row"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++rowCounter > MaxRowsPerSheet) break;

                string rowAttr = rowElem.Attribute("r")?.Value ?? rowCounter.ToString();
                List<string> cellDisplays = [];

                foreach (XElement cellElem in rowElem.Elements(MainNs + "c"))
                {
                    if (cellDisplays.Count >= MaxCellsPerRow) break;
                    string cellRef = cellElem.Attribute("r")?.Value ?? string.Empty;
                    string colLetters = ExtractColumnLetters(cellRef);
                    string cellValue = ReadCellValue(cellElem, sharedStrings);
                    string? formula = cellElem.Element(MainNs + "f")?.Value;

                    if (string.IsNullOrEmpty(cellValue) && string.IsNullOrEmpty(formula))
                    {
                        continue;
                    }

                    string display = !string.IsNullOrEmpty(formula)
                        ? string.IsNullOrEmpty(cellValue)
                            ? $"[={formula}]"
                            : $"{cellValue} [={formula}]"
                        : cellValue;

                    cellDisplays.Add(string.IsNullOrEmpty(colLetters) ? display : $"{colLetters}: {display}");
                }

                if (cellDisplays.Count == 0)
                {
                    continue;
                }

                totalRows++;
                blocks.Add(new DocxBlock
                {
                    SectionTag = $"{sheetName} · R{rowAttr}",
                    Text = string.Join("  |  ", cellDisplays),
                    IsHeading = rowAttr == "1"
                });
            }
        }

        return new XlsxWorkbookContent
        {
            Blocks = blocks,
            Properties = properties,
            SheetCount = Math.Min(sheets.Count, MaxSheets),
            TotalRowCount = totalRows
        };
    }

    /// <summary>
    /// Creates a valid OpenXML .xlsx workbook with multiple sheets, values, and formulas.
    /// </summary>
    public static void CreateSampleXlsx(
        string outputPath,
        string title,
        string author,
        string revision,
        List<(string SheetName, List<List<(string Value, string? Formula)>> Rows)> sheets)
    {
        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using FileStream fs = new(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using ZipArchive archive = new(fs, ZipArchiveMode.Create);

        // [Content_Types].xml
        StringBuilder ct = new();
        ct.AppendLine("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
        ct.AppendLine("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">""");
        ct.AppendLine("""  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>""");
        ct.AppendLine("""  <Default Extension="xml" ContentType="application/xml"/>""");
        ct.AppendLine("""  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>""");
        ct.AppendLine("""  <Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/>""");
        for (int i = 0; i < sheets.Count; i++)
        {
            ct.AppendLine($"""  <Override PartName="/xl/worksheets/sheet{i + 1}.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>""");
        }
        ct.AppendLine("</Types>");
        WriteZipEntry(archive, "[Content_Types].xml", ct.ToString());

        WriteZipEntry(archive, "_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
              <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/>
            </Relationships>
            """);

        XElement coreProps = new(Cp + "coreProperties",
            new XAttribute(XNamespace.Xmlns + "cp", Cp),
            new XAttribute(XNamespace.Xmlns + "dc", Dc),
            new XAttribute(XNamespace.Xmlns + "dcterms", DcTerms),
            new XElement(Dc + "title", title),
            new XElement(Dc + "creator", author),
            new XElement(Cp + "lastModifiedBy", author),
            new XElement(Cp + "revision", revision));
        WriteZipEntry(archive, "docProps/core.xml", new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), coreProps).ToString());

        XElement sheetsElem = new(MainNs + "sheets");
        XElement wbRels = new(PkgRelNs + "Relationships");
        for (int i = 0; i < sheets.Count; i++)
        {
            string rId = $"rId{i + 1}";
            sheetsElem.Add(new XElement(MainNs + "sheet",
                new XAttribute("name", sheets[i].SheetName),
                new XAttribute("sheetId", i + 1),
                new XAttribute(RelNs + "id", rId)));

            wbRels.Add(new XElement(PkgRelNs + "Relationship",
                new XAttribute("Id", rId),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                new XAttribute("Target", $"worksheets/sheet{i + 1}.xml")));
        }

        XDocument wbDoc = new(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(MainNs + "workbook",
                new XAttribute(XNamespace.Xmlns + "r", RelNs),
                sheetsElem));
        WriteZipEntry(archive, "xl/workbook.xml", wbDoc.ToString());
        WriteZipEntry(archive, "xl/_rels/workbook.xml.rels", new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), wbRels).ToString());

        for (int sIdx = 0; sIdx < sheets.Count; sIdx++)
        {
            XElement sheetData = new(MainNs + "sheetData");
            var rows = sheets[sIdx].Rows;
            for (int r = 0; r < rows.Count; r++)
            {
                XElement rowElem = new(MainNs + "row", new XAttribute("r", r + 1));
                for (int c = 0; c < rows[r].Count; c++)
                {
                    (string val, string? formula) = rows[r][c];
                    string cellRef = $"{ColumnIndexToLetters(c)}{r + 1}";
                    XElement cell = new(MainNs + "c", new XAttribute("r", cellRef));

                    if (!string.IsNullOrEmpty(formula))
                    {
                        cell.Add(new XElement(MainNs + "f", formula));
                        if (!string.IsNullOrEmpty(val))
                        {
                            cell.Add(new XElement(MainNs + "v", val));
                        }
                    }
                    else if (double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
                    {
                        cell.Add(new XElement(MainNs + "v", val));
                    }
                    else
                    {
                        cell.Add(new XAttribute("t", "inlineStr"));
                        cell.Add(new XElement(MainNs + "is", new XElement(MainNs + "t", val)));
                    }

                    rowElem.Add(cell);
                }

                sheetData.Add(rowElem);
            }

            XDocument wsDoc = new(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(MainNs + "worksheet", sheetData));
            WriteZipEntry(archive, $"xl/worksheets/sheet{sIdx + 1}.xml", wsDoc.ToString());
        }
    }

    private static List<string> ExtractSharedStrings(ZipArchive archive, ref long totalBytesRead, CancellationToken cancellationToken)
    {
        List<string> strings = [];
        ZipArchiveEntry? entry = FileDetectorService.FindArchiveEntryIgnoreCase(archive, "xl/sharedStrings.xml");
        if (entry is null) return strings;

        try
        {
            XDocument xdoc = LoadXmlSafe(entry, ref totalBytesRead);
            if (xdoc.Root is null) return strings;

            StringBuilder sb = new();
            foreach (XElement si in xdoc.Root.Elements(MainNs + "si"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                XElement? directT = si.Element(MainNs + "t");
                if (directT is not null)
                {
                    strings.Add(directT.Value);
                }
                else
                {
                    sb.Clear();
                    foreach (XElement r in si.Elements(MainNs + "r"))
                    {
                        XElement? t = r.Element(MainNs + "t");
                        if (t is not null) sb.Append(t.Value);
                    }
                    strings.Add(sb.ToString());
                }
            }
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (XmlException)
        {
            // Continue without shared strings if malformed.
        }

        return strings;
    }

    private static List<(string Name, string EntryPath)> ResolveSheets(ZipArchive archive, ref long totalBytesRead)
    {
        List<(string Name, string EntryPath)> result = [];
        ZipArchiveEntry? wbEntry = FileDetectorService.FindArchiveEntryIgnoreCase(archive, "xl/workbook.xml");
        if (wbEntry is null) return result;

        Dictionary<string, string> relMap = new(StringComparer.OrdinalIgnoreCase);
        ZipArchiveEntry? relsEntry = FileDetectorService.FindArchiveEntryIgnoreCase(archive, "xl/_rels/workbook.xml.rels");
        if (relsEntry is not null)
        {
            XDocument relsDoc = LoadXmlSafe(relsEntry, ref totalBytesRead);
            if (relsDoc.Root is not null)
            {
                foreach (XElement rel in relsDoc.Root.Elements(PkgRelNs + "Relationship"))
                {
                    string? id = rel.Attribute("Id")?.Value;
                    string? target = rel.Attribute("Target")?.Value;
                    if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(target))
                    {
                        string normalized = target.TrimStart('/').Replace('\\', '/');
                        if (!normalized.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
                        {
                            normalized = "xl/" + normalized;
                        }
                        relMap[id] = normalized;
                    }
                }
            }
        }

        XDocument wbDoc = LoadXmlSafe(wbEntry, ref totalBytesRead);
        XElement? sheetsElem = wbDoc.Root?.Element(MainNs + "sheets");
        if (sheetsElem is null) return result;

        int fallbackIdx = 1;
        foreach (XElement sheet in sheetsElem.Elements(MainNs + "sheet"))
        {
            string name = sheet.Attribute("name")?.Value ?? $"Sheet{fallbackIdx}";
            string? rId = sheet.Attribute(RelNs + "id")?.Value;
            string entryPath = (!string.IsNullOrEmpty(rId) && relMap.TryGetValue(rId, out string? mapped))
                ? mapped
                : $"xl/worksheets/sheet{fallbackIdx}.xml";

            result.Add((name, entryPath));
            fallbackIdx++;
        }

        return result;
    }

    private static string ReadCellValue(XElement cellElem, List<string> sharedStrings)
    {
        string? cellType = cellElem.Attribute("t")?.Value;
        if (cellType == "inlineStr")
        {
            XElement? isElem = cellElem.Element(MainNs + "is");
            if (isElem is null) return string.Empty;
            XElement? t = isElem.Element(MainNs + "t");
            if (t is not null) return t.Value;
            return string.Concat(isElem.Descendants(MainNs + "t").Select(x => x.Value));
        }

        string raw = cellElem.Element(MainNs + "v")?.Value ?? string.Empty;
        if (cellType == "s")
        {
            return int.TryParse(raw, out int idx) && idx >= 0 && idx < sharedStrings.Count
                ? sharedStrings[idx]
                : raw;
        }

        if (cellType == "b")
        {
            return raw == "1" ? "TRUE" : "FALSE";
        }

        return raw;
    }

    private static string ExtractColumnLetters(string cellRef)
    {
        int i = 0;
        while (i < cellRef.Length && char.IsLetter(cellRef[i])) i++;
        return i > 0 ? cellRef[..i] : string.Empty;
    }

    private static string ColumnIndexToLetters(int colIndex)
    {
        StringBuilder sb = new();
        int n = colIndex + 1;
        while (n > 0)
        {
            n--;
            sb.Insert(0, (char)('A' + (n % 26)));
            n /= 26;
        }
        return sb.ToString();
    }

    private static void ExtractCoreProperties(ZipArchive archive, Dictionary<string, string> properties, ref long totalBytesRead)
    {
        ZipArchiveEntry? coreEntry = FileDetectorService.FindArchiveEntryIgnoreCase(archive, "docProps/core.xml");
        if (coreEntry is null) return;

        try
        {
            XDocument xdoc = LoadXmlSafe(coreEntry, ref totalBytesRead);
            XElement? root = xdoc.Root;
            if (root is null) return;

            TryAdd(properties, "Title", root.Element(Dc + "title")?.Value);
            TryAdd(properties, "Subject", root.Element(Dc + "subject")?.Value);
            TryAdd(properties, "Author", root.Element(Dc + "creator")?.Value);
            TryAdd(properties, "Last Modified By", root.Element(Cp + "lastModifiedBy")?.Value);
            TryAdd(properties, "Revision", root.Element(Cp + "revision")?.Value);
            TryAdd(properties, "Modified", root.Element(DcTerms + "modified")?.Value);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (XmlException)
        {
        }
    }

    private static void TryAdd(Dictionary<string, string> dict, string key, string? val)
    {
        if (!string.IsNullOrWhiteSpace(val)) dict[key] = val.Trim();
    }

    private static XDocument LoadXmlSafe(ZipArchiveEntry entry, ref long totalArchiveBytes)
    {
        long remaining = MaxArchiveDecompressedBytes - totalArchiveBytes;
        if (remaining <= 0)
        {
            throw new InvalidDataException($"Excel workbook exceeded maximum safe decompressed size ({FileMetadata.FormatByteSize(MaxArchiveDecompressedBytes)}).");
        }

        long entryLimit = Math.Min(MaxEntryDecompressedBytes, remaining);
        if (entry.Length > entryLimit)
        {
            throw new InvalidDataException($"Workbook part '{entry.FullName}' exceeds safe size limit.");
        }

        using Stream rawStream = entry.Open();
        using BoundedStream bounded = new(rawStream, entryLimit, entry.FullName);
        using XmlReader reader = XmlReader.Create(bounded, SafeXmlSettings);
        XDocument doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        totalArchiveBytes += bounded.BytesRead;
        return doc;
    }

    private static void WriteZipEntry(ZipArchive archive, string entryPath, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(entryPath, CompressionLevel.Optimal);
        using StreamWriter writer = new(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private sealed partial class BoundedStream(Stream inner, long maxBytes, string name) : Stream
    {
        public long BytesRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = inner.Read(buffer, offset, count);
            BytesRead += n;
            if (BytesRead > maxBytes) throw new InvalidDataException($"Archive entry '{name}' exceeded size limit.");
            return n;
        }

        public override int Read(Span<byte> buffer)
        {
            int n = inner.Read(buffer);
            BytesRead += n;
            if (BytesRead > maxBytes) throw new InvalidDataException($"Archive entry '{name}' exceeded size limit.");
            return n;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

