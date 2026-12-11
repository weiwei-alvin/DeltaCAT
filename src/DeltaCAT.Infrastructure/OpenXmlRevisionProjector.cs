using System.Text;
using DeltaCAT.Application;
using DeltaCAT.Domain;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DeltaCAT.Infrastructure;

public sealed class OpenXmlRevisionProjector(
    IDocxSafetyInspector safetyInspector,
    IFileHasher hasher) : IRevisionProjector
{
    public RevisionProjectionResult ProjectRevisions(string filePath)
    {
        SafetyValidationResult safety = safetyInspector.Inspect(filePath);
        if (!safety.IsSafe)
        {
            throw new InvalidOperationException(
                $"Cannot project revisions for unsafe DOCX '{filePath}': {string.Join(", ", safety.BlockReasons)}");
        }

        string fullPath = Path.GetFullPath(filePath);
        string sha256 = hasher.ComputeSha256(fullPath);

        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using WordprocessingDocument doc = WordprocessingDocument.Open(stream, isEditable: false);

        var blocks = new List<ProjectedBlock>();
        var allUnsupported = new List<UnsupportedBoundaryFinding>();

        if (doc.MainDocumentPart?.Document?.Body is Body body)
        {
            int pOrdinal = 0;
            int tblOrdinal = 0;

            foreach (OpenXmlElement child in body.ChildElements)
            {
                if (child is Paragraph p)
                {
                    pOrdinal++;
                    string path = $"/w:document/w:body/w:p[{pOrdinal}]";
                    ProjectedBlock projected = ProjectParagraph(p, path, DocxBlockKind.Paragraph);
                    blocks.Add(projected);
                    allUnsupported.AddRange(projected.BlockedRevisions);
                }
                else if (child is Table tbl)
                {
                    tblOrdinal++;
                    string tblPath = $"/w:document/w:body/w:tbl[{tblOrdinal}]";
                    int rowIdx = 0;
                    foreach (TableRow row in tbl.Elements<TableRow>())
                    {
                        int colIdx = 0;
                        foreach (TableCell cell in row.Elements<TableCell>())
                        {
                            int cellParaOrd = 0;
                            foreach (Paragraph cellPara in cell.Elements<Paragraph>())
                            {
                                cellParaOrd++;
                                string cellPath = $"{tblPath}/w:tr[{rowIdx + 1}]/w:tc[{colIdx + 1}]/w:p[{cellParaOrd}]";
                                ProjectedBlock projected = ProjectParagraph(cellPara, cellPath, DocxBlockKind.TableCell);
                                blocks.Add(projected);
                                allUnsupported.AddRange(projected.BlockedRevisions);
                            }
                            colIdx++;
                        }
                        rowIdx++;
                    }
                }
            }
        }

        return new RevisionProjectionResult(
            FilePath: fullPath,
            FileSha256: sha256,
            HasBlockingRevisions: allUnsupported.Any(u => u.IsBlocking),
            Blocks: blocks,
            UnsupportedRevisions: allUnsupported);
    }

    private static ProjectedBlock ProjectParagraph(Paragraph paragraph, string structuralPath, DocxBlockKind kind)
    {
        var originalSb = new StringBuilder();
        var latestSb = new StringBuilder();
        var blocked = new List<UnsupportedBoundaryFinding>();
        var paragraphMarkRevisions = new List<string>();
        bool hasIns = false;
        bool hasDel = false;

        if (paragraph.ParagraphProperties is ParagraphProperties pPr)
        {
            ScanUnsupportedRevisionElements(pPr, structuralPath, blocked, paragraphMarkRevisions);
        }

        ProjectChildren(
            paragraph,
            structuralPath,
            originalSb,
            latestSb,
            blocked,
            ref hasIns,
            ref hasDel,
            inInsertion: false,
            inDeletion: false);

        string originalText = originalSb.ToString();
        string latestText = latestSb.ToString();

        // Paragraph-mark revisions never move text between blocks in this
        // projection: each w:p is a block in both projections, and a mark
        // insertion/deletion (including whole-paragraph insert/delete,
        // where one projection is empty) still attributes every character
        // to exactly one block. They are recorded for audit and for the
        // patch/export gates, but do not block projection or alignment.
        foreach (string markKind in paragraphMarkRevisions)
        {
            blocked.Add(new UnsupportedBoundaryFinding(
                UnsupportedBoundaryKind.ParagraphMarkRevision,
                "/word/document.xml",
                $"{structuralPath}/w:pPr/w:rPr/w:{markKind}",
                $"Paragraph mark revision (w:{markKind}) recorded; block text attribution unchanged.",
                IsBlocking: false));
        }

        return new ProjectedBlock(
            BlockId: structuralPath,
            StructuralPath: structuralPath,
            Kind: kind,
            OriginalText: originalText,
            LatestText: latestText,
            HasSimpleInsertions: hasIns,
            HasSimpleDeletions: hasDel,
            BlockedRevisions: blocked);
    }

    private static void ProjectChildren(
        OpenXmlElement parent,
        string structuralPath,
        StringBuilder originalSb,
        StringBuilder latestSb,
        List<UnsupportedBoundaryFinding> blocked,
        ref bool hasIns,
        ref bool hasDel,
        bool inInsertion,
        bool inDeletion)
    {
        foreach (OpenXmlElement el in parent.ChildElements)
        {
            if (el is ParagraphProperties)
            {
                continue;
            }

            switch (el.LocalName)
            {
                case "ins":
                    hasIns = true;
                    ProjectChildren(el, structuralPath, originalSb, latestSb, blocked, ref hasIns, ref hasDel, inInsertion: true, inDeletion);
                    break;

                case "del":
                    hasDel = true;
                    ProjectChildren(el, structuralPath, originalSb, latestSb, blocked, ref hasIns, ref hasDel, inInsertion, inDeletion: true);
                    break;

                case "moveFrom":
                case "moveTo":
                case "moveFromRangeStart":
                case "moveToRangeStart":
                    blocked.Add(new UnsupportedBoundaryFinding(
                        UnsupportedBoundaryKind.MoveRevision,
                        "/word/document.xml",
                        $"{structuralPath}/w:{el.LocalName}",
                        $"Move revision (w:{el.LocalName}) is unsupported for automatic projection.",
                        IsBlocking: true));
                    break;

                case "r":
                    if (el.GetFirstChild<RunProperties>() is RunProperties rPr)
                    {
                        ScanUnsupportedRevisionElements(rPr, structuralPath, blocked);
                    }
                    AppendRunProjection((Run)el, originalSb, latestSb, inInsertion, inDeletion);
                    break;

                default:
                    if (IsUnsupportedRevisionElement(el))
                    {
                        blocked.Add(BuildUnsupportedFinding(el, structuralPath));
                    }
                    else
                    {
                        ProjectChildren(el, structuralPath, originalSb, latestSb, blocked, ref hasIns, ref hasDel, inInsertion, inDeletion);
                    }
                    break;
            }
        }
    }

    private static void AppendRunProjection(
        Run run,
        StringBuilder originalSb,
        StringBuilder latestSb,
        bool inInsertion,
        bool inDeletion)
    {
        bool writeToOriginal = !inInsertion;
        bool writeToLatest = !inDeletion;

        foreach (OpenXmlElement child in run.ChildElements)
        {
            string? fragment = child switch
            {
                Text t => t.Text,
                DeletedText dt => dt.Text,
                TabChar => "\t",
                Break or CarriageReturn => "\n",
                NoBreakHyphen => "-",
                _ => null
            };

            if (fragment is null)
            {
                continue;
            }

            if (writeToOriginal)
            {
                originalSb.Append(fragment);
            }
            if (writeToLatest)
            {
                latestSb.Append(fragment);
            }
        }
    }

    private static void ScanUnsupportedRevisionElements(
        OpenXmlElement container,
        string structuralPath,
        List<UnsupportedBoundaryFinding> blocked,
        List<string>? paragraphMarkRevisions = null)
    {
        foreach (OpenXmlElement desc in container.Descendants())
        {
            if (desc.LocalName is "ins" or "del" && desc.Parent is ParagraphMarkRunProperties)
            {
                if (paragraphMarkRevisions is not null)
                {
                    // Decided by the caller once both projections are known.
                    paragraphMarkRevisions.Add(desc.LocalName);
                }
                else
                {
                    blocked.Add(new UnsupportedBoundaryFinding(
                        UnsupportedBoundaryKind.ParagraphMarkRevision,
                        "/word/document.xml",
                        $"{structuralPath}/w:pPr/w:rPr/w:{desc.LocalName}",
                        $"Paragraph mark revision (w:{desc.LocalName}) is blocked for manual review.",
                        IsBlocking: true));
                }
            }
            else if (IsUnsupportedRevisionElement(desc))
            {
                blocked.Add(BuildUnsupportedFinding(desc, structuralPath));
            }
        }
    }

    private static bool IsUnsupportedRevisionElement(OpenXmlElement el) =>
        el.LocalName is "rPrChange" or "pPrChange" or "tblPrChange" or "trPrChange" or "tcPrChange" or "tblGridChange" or "sectPrChange"
            or "customXmlInsRangeStart" or "customXmlDelRangeStart" or "customXmlMoveFromRangeStart" or "customXmlMoveToRangeStart";

    private static UnsupportedBoundaryFinding BuildUnsupportedFinding(OpenXmlElement el, string structuralPath)
    {
        UnsupportedBoundaryKind kind = el.LocalName switch
        {
            "sectPrChange" => UnsupportedBoundaryKind.SectionRevision,
            "rPrChange" or "pPrChange" or "tblPrChange" or "trPrChange" or "tcPrChange" or "tblGridChange" => UnsupportedBoundaryKind.FormattingRevision,
            _ => UnsupportedBoundaryKind.UnknownRevision
        };

        // Formatting revisions (rPrChange/pPrChange/table property changes)
        // do not alter the projected text, so they are recorded for audit
        // but must not block projection. Section and unknown revisions can
        // change document structure/attribution and stay blocking.
        bool isBlocking = kind != UnsupportedBoundaryKind.FormattingRevision;

        return new UnsupportedBoundaryFinding(
            kind,
            "/word/document.xml",
            $"{structuralPath}/w:{el.LocalName}",
            isBlocking
                ? $"Unsupported revision element (w:{el.LocalName}) blocked rather than silently accepted."
                : $"Formatting revision element (w:{el.LocalName}) recorded; projected text unaffected.",
            IsBlocking: isBlocking);
    }
}
