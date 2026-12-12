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
        var moveState = new MoveProjectionState();

        if (doc.MainDocumentPart?.Document?.Body is Body body)
        {
            moveState.BlockingRangeIds = ValidateMoveRanges(body);
            int pOrdinal = 0;
            int tblOrdinal = 0;

            foreach (OpenXmlElement child in body.ChildElements)
            {
                if (child is Paragraph p)
                {
                    pOrdinal++;
                    string path = $"/w:document/w:body/w:p[{pOrdinal}]";
                    ProjectedBlock projected = ProjectParagraph(p, path, DocxBlockKind.Paragraph, moveState);
                    blocks.Add(projected);
                    allUnsupported.AddRange(projected.BlockedRevisions);
                }
                else if (child.LocalName is "moveFromRangeStart" or "moveToRangeStart"
                         or "moveFromRangeEnd" or "moveToRangeEnd")
                {
                    HandleMoveRangeMarker(child, "/w:document/w:body", allUnsupported, moveState);
                }
                else if (child is Table tbl)
                {
                    tblOrdinal++;
                    string tblPath = $"/w:document/w:body/w:tbl[{tblOrdinal}]";
                    int rowIdx = 0;
                    foreach (OpenXmlElement tblChild in tbl.ChildElements)
                    {
                        if (IsMoveRangeMarker(tblChild))
                        {
                            HandleMoveRangeMarker(tblChild, tblPath, allUnsupported, moveState);
                            continue;
                        }
                        if (tblChild is not TableRow row)
                        {
                            continue;
                        }
                        int colIdx = 0;
                        foreach (OpenXmlElement rowChild in row.ChildElements)
                        {
                            if (IsMoveRangeMarker(rowChild))
                            {
                                HandleMoveRangeMarker(rowChild, $"{tblPath}/w:tr[{rowIdx + 1}]", allUnsupported, moveState);
                                continue;
                            }
                            if (rowChild is not TableCell cell)
                            {
                                continue;
                            }
                            int cellParaOrd = 0;
                            foreach (OpenXmlElement cellChild in cell.ChildElements)
                            {
                                if (IsMoveRangeMarker(cellChild))
                                {
                                    HandleMoveRangeMarker(cellChild, $"{tblPath}/w:tr[{rowIdx + 1}]/w:tc[{colIdx + 1}]", allUnsupported, moveState);
                                    continue;
                                }
                                if (cellChild is not Paragraph cellPara)
                                {
                                    continue;
                                }
                                cellParaOrd++;
                                string cellPath = $"{tblPath}/w:tr[{rowIdx + 1}]/w:tc[{colIdx + 1}]/w:p[{cellParaOrd}]";
                                ProjectedBlock projected = ProjectParagraph(cellPara, cellPath, DocxBlockKind.TableCell, moveState);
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

        if (moveState.ActiveRanges.Count > 0)
        {
            allUnsupported.Add(new UnsupportedBoundaryFinding(
                UnsupportedBoundaryKind.MoveRevision,
                "/word/document.xml",
                "/w:document/w:body",
                "Move range was never closed; projection blocked.",
                IsBlocking: true));
        }

        return new RevisionProjectionResult(
            FilePath: fullPath,
            FileSha256: sha256,
            HasBlockingRevisions: allUnsupported.Any(u => u.IsBlocking),
            Blocks: blocks,
            UnsupportedRevisions: allUnsupported);
    }

    private static ProjectedBlock ProjectParagraph(Paragraph paragraph, string structuralPath, DocxBlockKind kind, MoveProjectionState moveState)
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
            inDeletion: false,
            inMoveFrom: moveState.InMoveFromRange,
            inMoveTo: moveState.InMoveToRange,
            moveState);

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
        bool inDeletion,
        bool inMoveFrom,
        bool inMoveTo,
        MoveProjectionState moveState)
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
                    if (inMoveFrom || inMoveTo)
                    {
                        blocked.Add(NestedMoveFinding(el, structuralPath));
                    }
                    ProjectChildren(el, structuralPath, originalSb, latestSb, blocked, ref hasIns, ref hasDel, inInsertion: true, inDeletion, inMoveFrom, inMoveTo, moveState);
                    break;

                case "del":
                    hasDel = true;
                    if (inMoveFrom || inMoveTo)
                    {
                        blocked.Add(NestedMoveFinding(el, structuralPath));
                    }
                    ProjectChildren(el, structuralPath, originalSb, latestSb, blocked, ref hasIns, ref hasDel, inInsertion, inDeletion: true, inMoveFrom, inMoveTo, moveState);
                    break;

                case "moveFrom":
                case "moveTo":
                {
                    bool from = el.LocalName == "moveFrom";
                    bool nested = inInsertion || inDeletion || inMoveFrom || inMoveTo;
                    // A container inside its own matching range is the normal
                    // Word encoding; a container nested in ins/del or in the
                    // opposite move is ambiguous and stays blocking.
                    bool ownRange = from ? inMoveFrom && !inMoveTo : inMoveTo && !inMoveFrom;
                    if (nested && !ownRange)
                    {
                        blocked.Add(NestedMoveFinding(el, structuralPath));
                    }
                    else
                    {
                        blocked.Add(new UnsupportedBoundaryFinding(
                            UnsupportedBoundaryKind.MoveRevision,
                            "/word/document.xml",
                            $"{structuralPath}/w:{el.LocalName}",
                            from
                                ? "Move-from content projected to original (reject) text only."
                                : "Move-to content projected to latest (accept) text only.",
                            IsBlocking: false));
                    }
                    ProjectChildren(el, structuralPath, originalSb, latestSb, blocked, ref hasIns, ref hasDel,
                        inInsertion, inDeletion,
                        inMoveFrom: inMoveFrom || from,
                        inMoveTo: inMoveTo || !from,
                        moveState);
                    break;
                }

                case "moveFromRangeStart":
                case "moveToRangeStart":
                case "moveFromRangeEnd":
                case "moveToRangeEnd":
                    HandleMoveRangeMarker(el, structuralPath, blocked, moveState);
                    // Range state applies to following siblings in this and
                    // later paragraphs.
                    inMoveFrom = moveState.InMoveFromRange;
                    inMoveTo = moveState.InMoveToRange;
                    break;

                case "r":
                    if (el.GetFirstChild<RunProperties>() is RunProperties rPr)
                    {
                        ScanUnsupportedRevisionElements(rPr, structuralPath, blocked);
                    }
                    AppendRunProjection((Run)el, originalSb, latestSb, inInsertion, inDeletion,
                        inMoveFrom || moveState.InMoveFromRange, inMoveTo || moveState.InMoveToRange);
                    break;

                default:
                    if (IsUnsupportedRevisionElement(el))
                    {
                        blocked.Add(BuildUnsupportedFinding(el, structuralPath));
                    }
                    else
                    {
                        ProjectChildren(el, structuralPath, originalSb, latestSb, blocked, ref hasIns, ref hasDel, inInsertion, inDeletion, inMoveFrom, inMoveTo, moveState);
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
        bool inDeletion,
        bool inMoveFrom,
        bool inMoveTo)
    {
        // Reject projection keeps move-from text and drops move-to text;
        // accept projection does the opposite. Ins/del compose the same way.
        bool writeToOriginal = !inInsertion && !inMoveTo;
        bool writeToLatest = !inDeletion && !inMoveFrom;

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
            if (desc.LocalName is "moveFrom" or "moveTo" && desc.Parent is ParagraphMarkRunProperties)
            {
                // Paragraph-mark move: block text attribution is unchanged,
                // same reasoning as paragraph-mark ins/del.
                blocked.Add(new UnsupportedBoundaryFinding(
                    UnsupportedBoundaryKind.MoveRevision,
                    "/word/document.xml",
                    $"{structuralPath}/w:pPr/w:rPr/w:{desc.LocalName}",
                    $"Paragraph mark move revision (w:{desc.LocalName}) recorded; block text attribution unchanged.",
                    IsBlocking: false));
            }
            else if (desc.LocalName is "ins" or "del" && desc.Parent is ParagraphMarkRunProperties)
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
        // and section property revisions (sectPrChange: page size, margins,
        // columns, header/footer bindings) do not alter the projected text,
        // so they are recorded for audit but must not block projection.
        // Unknown revisions can change structure/attribution and stay blocking.
        bool isBlocking = kind is not (UnsupportedBoundaryKind.FormattingRevision or UnsupportedBoundaryKind.SectionRevision);

        return new UnsupportedBoundaryFinding(
            kind,
            "/word/document.xml",
            $"{structuralPath}/w:{el.LocalName}",
            isBlocking
                ? $"Unsupported revision element (w:{el.LocalName}) blocked rather than silently accepted."
                : $"Formatting/section revision element (w:{el.LocalName}) recorded; projected text unaffected.",
            IsBlocking: isBlocking);
    }

    private sealed class MoveProjectionState
    {
        public HashSet<string> BlockingRangeIds { get; set; } = new(StringComparer.Ordinal);
        // Active ranges by id -> kind ("moveFrom" | "moveTo"). Ranges may
        // cross; flags compose (see ValidateMoveRanges).
        public Dictionary<string, string> ActiveRanges { get; } = new(StringComparer.Ordinal);
        public bool InMoveFromRange => ActiveRanges.Values.Contains("moveFrom");
        public bool InMoveToRange => ActiveRanges.Values.Contains("moveTo");
    }

    private static bool IsMoveRangeMarker(OpenXmlElement el) =>
        el.LocalName is "moveFromRangeStart" or "moveToRangeStart"
            or "moveFromRangeEnd" or "moveToRangeEnd";

    private static UnsupportedBoundaryFinding NestedMoveFinding(OpenXmlElement el, string structuralPath) =>
        new(
            UnsupportedBoundaryKind.MoveRevision,
            "/word/document.xml",
            $"{structuralPath}/w:{el.LocalName}",
            $"Move revision (w:{el.LocalName}) nested inside another revision; automatic projection blocked.",
            IsBlocking: true);

    private static string? Attr(OpenXmlElement el, string localName) =>
        el.GetAttributes().FirstOrDefault(a => a.LocalName == localName).Value;

    private static void HandleMoveRangeMarker(
        OpenXmlElement el,
        string structuralPath,
        List<UnsupportedBoundaryFinding> blocked,
        MoveProjectionState moveState)
    {
        string kind = el.LocalName.StartsWith("moveFrom", StringComparison.Ordinal) ? "moveFrom" : "moveTo";
        bool isStart = el.LocalName.EndsWith("RangeStart", StringComparison.Ordinal);
        string id = Attr(el, "id") ?? string.Empty;
        bool invalid = moveState.BlockingRangeIds.Contains(id);

        if (isStart)
        {
            if (moveState.ActiveRanges.ContainsKey(id))
            {
                invalid = true;
            }
            moveState.ActiveRanges[id] = kind;
        }
        else
        {
            if (!moveState.ActiveRanges.TryGetValue(id, out string? openKind) || openKind != kind)
            {
                invalid = true;
            }
            moveState.ActiveRanges.Remove(id);
        }

        blocked.Add(new UnsupportedBoundaryFinding(
            UnsupportedBoundaryKind.MoveRevision,
            "/word/document.xml",
            $"{structuralPath}/w:{el.LocalName}",
            invalid
                ? $"Move range marker (w:{el.LocalName}) is unpaired, overlapping or unmatched; projection blocked."
                : $"Move range (w:{el.LocalName}) projected: {(kind == "moveFrom" ? "original text only" : "latest text only")}.",
            IsBlocking: invalid));
    }

    // Pre-scan move ranges in document order. A range is projectable only
    // when start/end ids match and every
    // moveFrom range name has a moveTo range with the same name (and vice
    // versa). Returns the set of range ids that must stay blocking.
    private static HashSet<string> ValidateMoveRanges(Body body)
    {
        var blocking = new HashSet<string>(StringComparer.Ordinal);
        var starts = new List<(string Id, string Kind, string Name)>();
        var open = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (OpenXmlElement el in body.Descendants())
        {
            string ln = el.LocalName;
            if (ln is not ("moveFromRangeStart" or "moveToRangeStart" or "moveFromRangeEnd" or "moveToRangeEnd"))
            {
                continue;
            }

            // Range markers inside table/row/cell/section properties move
            // whole structures; not projectable at block level.
            bool inProps = el.Ancestors().Any(a => a.LocalName is "tblPr" or "trPr" or "tcPr" or "sectPr");
            string kind = ln.StartsWith("moveFrom", StringComparison.Ordinal) ? "moveFrom" : "moveTo";
            string id = Attr(el, "id") ?? string.Empty;
            if (inProps)
            {
                blocking.Add(id);
            }

            if (ln.EndsWith("RangeStart", StringComparison.Ordinal))
            {
                if (open.ContainsKey(id) || starts.Any(st => st.Id == id))
                {
                    blocking.Add(id);
                }
                // Opposite-kind overlap composes deterministically: text
                // both moved-to and moved-from this location appears in
                // neither the accept nor the reject projection here.
                starts.Add((id, kind, Attr(el, "name") ?? string.Empty));
                open[id] = kind;
            }
            else
            {
                if (!open.TryGetValue(id, out string? openKind) || openKind != kind)
                {
                    blocking.Add(id);
                }
                open.Remove(id);
            }
        }

        foreach (string unclosedId in open.Keys)
        {
            blocking.Add(unclosedId);
        }

        // Pair moveFrom/moveTo ranges by name.
        foreach (var group in starts.GroupBy(st => st.Name, StringComparer.Ordinal))
        {
            int fromCount = group.Count(st => st.Kind == "moveFrom");
            int toCount = group.Count(st => st.Kind == "moveTo");
            if (group.Key.Length == 0 || fromCount != toCount || fromCount == 0)
            {
                foreach (var st in group)
                {
                    blocking.Add(st.Id);
                }
            }
        }

        return blocking;
    }
}
