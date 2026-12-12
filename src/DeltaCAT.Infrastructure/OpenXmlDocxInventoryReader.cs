using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using DeltaCAT.Application;
using DeltaCAT.Domain;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DeltaCAT.Infrastructure;

public sealed class OpenXmlDocxInventoryReader(
    IDocxSafetyInspector safetyInspector,
    IFileHasher hasher) : IDocxInventoryReader
{
    public DocxStructureInventory ReadInventory(string filePath)
    {
        SafetyValidationResult safety = safetyInspector.Inspect(filePath);
        if (!safety.IsSafe)
        {
            throw new InvalidOperationException(
                $"Cannot read inventory for unsafe DOCX '{filePath}': {string.Join(", ", safety.BlockReasons)}");
        }

        string fullPath = Path.GetFullPath(filePath);
        FileIntegritySnapshot snap = hasher.CaptureSnapshot(fullPath);

        Dictionary<string, (string Sha256, long Size)> entryHashes = ReadUncompressedEntryHashes(fullPath);

        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using WordprocessingDocument doc = WordprocessingDocument.Open(stream, isEditable: false);

        var validator = new OpenXmlValidator();
        List<string> sdkErrors = validator.Validate(doc)
            .Select(e => $"{e.Path?.XPath ?? "/"}: {e.Description}")
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var parts = new List<PartInventoryEntry>();
        MainDocumentPart? mainPart = doc.MainDocumentPart;

        foreach (OpenXmlPart part in doc.GetAllParts().OrderBy(p => p.Uri.ToString(), StringComparer.OrdinalIgnoreCase))
        {
            string uri = NormalizePartUri(part.Uri.ToString());
            entryHashes.TryGetValue(uri, out var hashInfo);

            var rels = new List<PartRelationship>();
            foreach (IdPartPair child in part.Parts)
            {
                rels.Add(new PartRelationship(
                    child.RelationshipId,
                    child.OpenXmlPart.RelationshipType,
                    NormalizePartUri(child.OpenXmlPart.Uri.ToString()),
                    "Internal"));
            }
            foreach (ExternalRelationship ext in part.ExternalRelationships)
            {
                rels.Add(new PartRelationship(
                    ext.Id,
                    ext.RelationshipType,
                    ext.Uri.ToString(),
                    "External"));
            }

            parts.Add(new PartInventoryEntry(
                PartUri: uri,
                ContentType: part.ContentType,
                UncompressedSha256: hashInfo.Sha256 ?? string.Empty,
                UncompressedSize: hashInfo.Size,
                IsSupportedMainStory: ReferenceEquals(part, mainPart),
                Relationships: rels));
        }

        var rawBlocks = new List<DocxBlock>();
        var boundaries = new List<UnsupportedBoundaryFinding>();

        if (mainPart?.Document?.Body is Body body)
        {
            ExtractMainBodyBlocks(body, rawBlocks);
            ScanElementBoundaries("/word/document.xml", body, boundaries);
            ScanNonMainStories(mainPart, boundaries);
        }

        List<DocxBlock> blocksWithContext = AttachContextHashes(rawBlocks);

        return new DocxStructureInventory(
            FilePath: fullPath,
            FileSha256: snap.Sha256,
            ByteSize: snap.ByteSize,
            Parts: parts,
            MainBodyBlocks: blocksWithContext,
            UnsupportedBoundaries: boundaries,
            SdkValidationErrors: sdkErrors);
    }

    private static Dictionary<string, (string Sha256, long Size)> ReadUncompressedEntryHashes(string filePath)
    {
        var result = new Dictionary<string, (string Sha256, long Size)>(StringComparer.OrdinalIgnoreCase);
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            using Stream entryStream = entry.Open();
            using var ms = new MemoryStream();
            entryStream.CopyTo(ms);
            byte[] bytes = ms.ToArray();
            string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
            string uri = NormalizePartUri(entry.FullName);
            result[uri] = (sha, bytes.LongLength);
        }

        return result;
    }

    private static string NormalizePartUri(string raw)
    {
        string normalized = raw.Replace('\\', '/');
        return normalized.StartsWith('/') ? normalized : "/" + normalized;
    }

    private static void ExtractMainBodyBlocks(Body body, List<DocxBlock> blocks)
    {
        int pOrdinal = 0;
        int tblOrdinal = 0;
        int blockOrdinal = 0;

        foreach (OpenXmlElement child in body.ChildElements)
        {
            if (child is Paragraph p)
            {
                pOrdinal++;
                string path = $"/w:document/w:body/w:p[{pOrdinal}]";
                blocks.Add(BuildParagraphBlock(p, path, DocxBlockKind.Paragraph, ++blockOrdinal));
            }
            else if (child is Table tbl)
            {
                tblOrdinal++;
                string tblPath = $"/w:document/w:body/w:tbl[{tblOrdinal}]";
                int rowIndex = 0;
                foreach (TableRow row in tbl.Elements<TableRow>())
                {
                    int colIndex = 0;
                    foreach (TableCell cell in row.Elements<TableCell>())
                    {
                        int? gridSpan = cell.TableCellProperties?.GridSpan?.Val?.Value;
                        string? vMerge = ResolveVerticalMerge(cell.TableCellProperties?.VerticalMerge);
                        int cellParaOrdinal = 0;
                        foreach (Paragraph cellPara in cell.Elements<Paragraph>())
                        {
                            cellParaOrdinal++;
                            string cellPath = $"{tblPath}/w:tr[{rowIndex + 1}]/w:tc[{colIndex + 1}]/w:p[{cellParaOrdinal}]";
                            blocks.Add(BuildParagraphBlock(
                                cellPara,
                                cellPath,
                                DocxBlockKind.TableCell,
                                ++blockOrdinal,
                                rowIndex,
                                colIndex,
                                gridSpan,
                                vMerge));
                        }
                        colIndex++;
                    }
                    rowIndex++;
                }
            }
        }
    }

    private static string? ResolveVerticalMerge(VerticalMerge? vMerge)
    {
        if (vMerge is null)
        {
            return null;
        }

        if (vMerge.Val?.Value == MergedCellValues.Restart)
        {
            return "restart";
        }

        return "continue";
    }

    private static DocxBlock BuildParagraphBlock(
        Paragraph paragraph,
        string structuralPath,
        DocxBlockKind kind,
        int ordinal,
        int? rowIndex = null,
        int? colIndex = null,
        int? gridSpan = null,
        string? vMerge = null)
    {
        var sb = new StringBuilder();
        var spans = new List<RunSpanInfo>();
        int runIndex = 0;

        WalkParagraphRuns(paragraph, structuralPath, boundary: null, sb, spans, ref runIndex);

        string text = sb.ToString();
        string textHash = ComputeStringSha256(text);
        string? styleId = paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
        string blockId = $"{structuralPath}#{textHash[..8]}";

        return new DocxBlock(
            Id: blockId,
            PartUri: "/word/document.xml",
            StructuralPath: structuralPath,
            Kind: kind,
            Text: text,
            TextHash: textHash,
            ContextHash: string.Empty,
            StyleId: styleId,
            Ordinal: ordinal,
            RunSpans: spans,
            TableRowIndex: rowIndex,
            TableColumnIndex: colIndex,
            GridSpan: gridSpan,
            VerticalMerge: vMerge);
    }

    private static void WalkParagraphRuns(
        OpenXmlElement parent,
        string parentPath,
        string? boundary,
        StringBuilder sb,
        List<RunSpanInfo> spans,
        ref int runIndex)
    {
        foreach (OpenXmlElement el in parent.ChildElements)
        {
            if (el is Run run)
            {
                runIndex++;
                string runPath = $"{parentPath}/w:r[{runIndex}]";
                int start = sb.Length;
                AppendRunText(run, sb);
                int end = sb.Length;

                RunProperties? rPr = run.RunProperties;
                string formatHash = ComputeStringSha256(rPr?.OuterXml ?? string.Empty);
                string? colorHex = rPr?.Color?.Val?.Value;
                bool isBold = rPr?.Bold is not null && (rPr.Bold.Val is null || rPr.Bold.Val.Value);
                bool isItalic = rPr?.Italic is not null && (rPr.Italic.Val is null || rPr.Italic.Val.Value);

                spans.Add(new RunSpanInfo(
                    StartUtf16: start,
                    EndUtf16: end,
                    XmlPath: runPath,
                    FormatHash: formatHash,
                    ColorHex: colorHex,
                    IsBold: isBold,
                    IsItalic: isItalic,
                    ProtectedBoundary: boundary));
            }
            else if (el is InsertedRun or DeletedRun or MoveFromRun or MoveToRun or Hyperlink or SimpleField or SdtRun)
            {
                string nestedBoundary = el.LocalName;
                WalkParagraphRuns(el, $"{parentPath}/w:{el.LocalName}", nestedBoundary, sb, spans, ref runIndex);
            }
            else if (el is not ParagraphProperties)
            {
                WalkParagraphRuns(el, parentPath, boundary, sb, spans, ref runIndex);
            }
        }
    }

    private static void AppendRunText(Run run, StringBuilder sb)
    {
        foreach (OpenXmlElement child in run.ChildElements)
        {
            switch (child)
            {
                case Text t:
                    sb.Append(t.Text);
                    break;
                case DeletedText dt:
                    sb.Append(dt.Text);
                    break;
                case TabChar:
                    sb.Append('\t');
                    break;
                case Break or CarriageReturn:
                    sb.Append('\n');
                    break;
                case NoBreakHyphen:
                    sb.Append('-');
                    break;
            }
        }
    }

    private static void ScanElementBoundaries(
        string partUri,
        OpenXmlElement root,
        List<UnsupportedBoundaryFinding> boundaries)
    {
        foreach (OpenXmlElement el in root.Descendants())
        {
            switch (el.LocalName)
            {
                case "txbxContent":
                    boundaries.Add(new UnsupportedBoundaryFinding(
                        UnsupportedBoundaryKind.TextBox,
                        partUri,
                        GetApproximatePath(el),
                        "TextBox (w:txbxContent) detected; reported explicitly and excluded from silent main-body patching.",
                        IsBlocking: true));
                    break;
                case "fldSimple":
                case "fldChar":
                    boundaries.Add(new UnsupportedBoundaryFinding(
                        UnsupportedBoundaryKind.Field,
                        partUri,
                        GetApproximatePath(el),
                        $"Word field ({el.LocalName}) detected; field boundaries must not be split.",
                        IsBlocking: true));
                    break;
                case "anchor":
                    boundaries.Add(new UnsupportedBoundaryFinding(
                        UnsupportedBoundaryKind.FloatingObject,
                        partUri,
                        GetApproximatePath(el),
                        "Floating drawing (wp:anchor) detected.",
                        IsBlocking: true));
                    break;
                case "inline":
                    boundaries.Add(new UnsupportedBoundaryFinding(
                        UnsupportedBoundaryKind.InlineObject,
                        partUri,
                        GetApproximatePath(el),
                        "Inline drawing (wp:inline) detected.",
                        IsBlocking: false));
                    break;
                case "sdt":
                    boundaries.Add(new UnsupportedBoundaryFinding(
                        UnsupportedBoundaryKind.ContentControl,
                        partUri,
                        GetApproximatePath(el),
                        "Structured document tag / Content Control (w:sdt) detected.",
                        IsBlocking: true));
                    break;
                case "moveFrom":
                case "moveTo":
                    boundaries.Add(new UnsupportedBoundaryFinding(
                        UnsupportedBoundaryKind.MoveRevision,
                        partUri,
                        GetApproximatePath(el),
                        $"Move revision (w:{el.LocalName}) detected; requires explicit review.",
                        IsBlocking: true));
                    break;
                case "rPrChange":
                case "pPrChange":
                case "tblPrChange":
                case "trPrChange":
                case "tcPrChange":
                    boundaries.Add(new UnsupportedBoundaryFinding(
                        UnsupportedBoundaryKind.FormattingRevision,
                        partUri,
                        GetApproximatePath(el),
                        $"Formatting revision (w:{el.LocalName}) detected; blocked from auto-projection.",
                        IsBlocking: true));
                    break;
                case "sectPrChange":
                    boundaries.Add(new UnsupportedBoundaryFinding(
                        UnsupportedBoundaryKind.SectionRevision,
                        partUri,
                        GetApproximatePath(el),
                        "Section property revision (w:sectPrChange) detected; page-setup only, projected text unaffected.",
                        IsBlocking: false));
                    break;
                case "ins":
                case "del":
                    if (el.Parent is ParagraphMarkRunProperties)
                    {
                        boundaries.Add(new UnsupportedBoundaryFinding(
                            UnsupportedBoundaryKind.ParagraphMarkRevision,
                            partUri,
                            GetApproximatePath(el),
                            $"Paragraph mark revision (w:pPr/w:rPr/w:{el.LocalName}) detected.",
                            IsBlocking: true));
                    }
                    break;
            }
        }
    }

    private static void ScanNonMainStories(
        MainDocumentPart mainPart,
        List<UnsupportedBoundaryFinding> boundaries)
    {
        foreach (HeaderPart header in mainPart.HeaderParts)
        {
            string uri = NormalizePartUri(header.Uri.ToString());
            boundaries.Add(new UnsupportedBoundaryFinding(
                UnsupportedBoundaryKind.Header,
                uri,
                "/w:hdr",
                $"Header story present at '{uri}'.",
                IsBlocking: false));
        }

        foreach (FooterPart footer in mainPart.FooterParts)
        {
            string uri = NormalizePartUri(footer.Uri.ToString());
            boundaries.Add(new UnsupportedBoundaryFinding(
                UnsupportedBoundaryKind.Footer,
                uri,
                "/w:ftr",
                $"Footer story present at '{uri}'.",
                IsBlocking: false));
        }

        if (mainPart.FootnotesPart?.Footnotes is Footnotes footnotes)
        {
            int count = footnotes.Elements<Footnote>().Count(f => (f.Id?.Value ?? 0) > 0);
            if (count > 0)
            {
                string uri = NormalizePartUri(mainPart.FootnotesPart.Uri.ToString());
                boundaries.Add(new UnsupportedBoundaryFinding(
                    UnsupportedBoundaryKind.Footnotes,
                    uri,
                    "/w:footnotes",
                    $"{count} footnote(s) present at '{uri}'.",
                    IsBlocking: false));
            }
        }

        if (mainPart.EndnotesPart?.Endnotes is Endnotes endnotes)
        {
            int count = endnotes.Elements<Endnote>().Count(e => (e.Id?.Value ?? 0) > 0);
            if (count > 0)
            {
                string uri = NormalizePartUri(mainPart.EndnotesPart.Uri.ToString());
                boundaries.Add(new UnsupportedBoundaryFinding(
                    UnsupportedBoundaryKind.Endnotes,
                    uri,
                    "/w:endnotes",
                    $"{count} endnote(s) present at '{uri}'.",
                    IsBlocking: false));
            }
        }

        if (mainPart.WordprocessingCommentsPart?.Comments is Comments comments &&
            comments.Elements<Comment>().Any())
        {
            string uri = NormalizePartUri(mainPart.WordprocessingCommentsPart.Uri.ToString());
            int count = comments.Elements<Comment>().Count();
            boundaries.Add(new UnsupportedBoundaryFinding(
                UnsupportedBoundaryKind.Comments,
                uri,
                "/w:comments",
                $"{count} comment(s) present at '{uri}'.",
                IsBlocking: false));
        }

        if (mainPart.DocumentSettingsPart?.Settings is Settings settings &&
            settings.GetFirstChild<DocumentProtection>() is DocumentProtection protection)
        {
            string uri = NormalizePartUri(mainPart.DocumentSettingsPart.Uri.ToString());
            boundaries.Add(new UnsupportedBoundaryFinding(
                UnsupportedBoundaryKind.DocumentProtection,
                uri,
                "/w:settings/w:documentProtection",
                $"Document protection enabled (edit={protection.Edit?.Value}, enforcement={protection.Enforcement?.Value}).",
                IsBlocking: true));
        }
    }

    private static List<DocxBlock> AttachContextHashes(List<DocxBlock> rawBlocks)
    {
        var result = new List<DocxBlock>(rawBlocks.Count);
        for (int i = 0; i < rawBlocks.Count; i++)
        {
            string prev = i > 0 ? rawBlocks[i - 1].Text : "<START>";
            string next = i + 1 < rawBlocks.Count ? rawBlocks[i + 1].Text : "<END>";
            DocxBlock b = rawBlocks[i];
            string contextInput = $"{prev}|{b.Kind}|{b.StructuralPath}|{next}";
            result.Add(b with { ContextHash = ComputeStringSha256(contextInput) });
        }
        return result;
    }

    private static string GetApproximatePath(OpenXmlElement element)
    {
        var parts = new Stack<string>();
        OpenXmlElement? cur = element;
        while (cur is not null)
        {
            parts.Push(cur.LocalName);
            cur = cur.Parent;
        }
        return "/" + string.Join("/", parts);
    }

    private static string ComputeStringSha256(string input)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(input);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
