using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using DeltaCAT.Domain;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Wordprocessing;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using Pic = DocumentFormat.OpenXml.Drawing.Pictures;

namespace DeltaCAT.Infrastructure;

internal sealed record PatchTextSegment(
    int Start,
    int End,
    string Text,
    Run? Run,
    bool IsProtected,
    string? ProtectionReason,
    bool HasColorConflict,
    string? ExistingColorHex);

internal static class OpenXmlPatchHelper
{
    public static Dictionary<string, Paragraph> MapBodyParagraphs(Body body)
    {
        var map = new Dictionary<string, Paragraph>(StringComparer.Ordinal);
        int pOrd = 0;
        int tblOrd = 0;

        foreach (OpenXmlElement child in body.ChildElements)
        {
            if (child is Paragraph p)
            {
                pOrd++;
                map[$"/w:document/w:body/w:p[{pOrd}]"] = p;
            }
            else if (child is Table tbl)
            {
                tblOrd++;
                string tblPath = $"/w:document/w:body/w:tbl[{tblOrd}]";
                int rowIdx = 0;
                foreach (TableRow row in tbl.Elements<TableRow>())
                {
                    int colIdx = 0;
                    foreach (TableCell cell in row.Elements<TableCell>())
                    {
                        int cellParaOrd = 0;
                        foreach (Paragraph cp in cell.Elements<Paragraph>())
                        {
                            cellParaOrd++;
                            map[$"{tblPath}/w:tr[{rowIdx + 1}]/w:tc[{colIdx + 1}]/w:p[{cellParaOrd}]"] = cp;
                        }
                        colIdx++;
                    }
                    rowIdx++;
                }
            }
        }

        return map;
    }

    public static (string FullText, List<PatchTextSegment> Segments, List<int> BoundaryOffsets) AnalyzeParagraph(Paragraph paragraph)
    {
        var sb = new StringBuilder();
        var segments = new List<PatchTextSegment>();
        var boundaryOffsets = new List<int>();
        var activeBookmarks = new HashSet<string>(StringComparer.Ordinal);
        bool inComplexField = false;

        Walk(paragraph, protectedContext: null);
        return (sb.ToString(), segments, boundaryOffsets);

        void Walk(OpenXmlElement parent, string? protectedContext)
        {
            foreach (OpenXmlElement el in parent.ChildElements)
            {
                if (el is ParagraphProperties)
                {
                    continue;
                }

                if (el is BookmarkStart bmStart)
                {
                    boundaryOffsets.Add(sb.Length);
                    if (bmStart.Id?.Value is string id)
                    {
                        activeBookmarks.Add(id);
                    }
                    continue;
                }

                if (el is BookmarkEnd bmEnd)
                {
                    boundaryOffsets.Add(sb.Length);
                    if (bmEnd.Id?.Value is string id)
                    {
                        activeBookmarks.Remove(id);
                    }
                    continue;
                }

                if (el is Run run)
                {
                    if (run.Descendants<FieldChar>().FirstOrDefault() is FieldChar fldChar)
                    {
                        boundaryOffsets.Add(sb.Length);
                        if (fldChar.FieldCharType?.Value == FieldCharValues.Begin)
                        {
                            inComplexField = true;
                        }
                        else if (fldChar.FieldCharType?.Value == FieldCharValues.End)
                        {
                            inComplexField = false;
                        }
                    }

                    bool hasSpecialChildren = run.ChildElements.Any(c =>
                        c is not RunProperties && c is not Text);
                    bool isProtected =
                        protectedContext is not null ||
                        activeBookmarks.Count > 0 ||
                        inComplexField ||
                        hasSpecialChildren;

                    string? protReason = protectedContext ??
                        (activeBookmarks.Count > 0 ? "bookmark" :
                         inComplexField ? "field" :
                         hasSpecialChildren ? "non-text-run-child" : null);

                    int start = sb.Length;
                    AppendRunText(run, sb);
                    int end = sb.Length;

                    string runText = sb.ToString(start, end - start);
                    var (hasConflict, colorHex) = CheckColorConflict(run.RunProperties);

                    segments.Add(new PatchTextSegment(
                        start,
                        end,
                        runText,
                        run,
                        isProtected,
                        protReason,
                        hasConflict,
                        colorHex));
                    continue;
                }

                string? nextContext = el.LocalName switch
                {
                    "hyperlink" => "hyperlink",
                    "fldSimple" => "fldSimple",
                    "ins" => "ins",
                    "del" => "del",
                    "moveFrom" => "moveFrom",
                    "moveTo" => "moveTo",
                    "sdt" => "sdt",
                    _ => protectedContext
                };

                if (nextContext is not null && protectedContext is null)
                {
                    boundaryOffsets.Add(sb.Length);
                }

                Walk(el, nextContext);

                if (nextContext is not null && protectedContext is null)
                {
                    boundaryOffsets.Add(sb.Length);
                }
            }
        }
    }

    public static void AppendRunText(Run run, StringBuilder sb)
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

    public static (bool HasConflict, string? ColorHex) CheckColorConflict(RunProperties? rPr)
    {
        Color? color = rPr?.Color;
        if (color is null)
        {
            return (false, null);
        }

        string? val = color.Val?.Value;
        if (color.ThemeColor is not null)
        {
            return (true, val ?? $"theme:{color.ThemeColor.Value}");
        }

        if (!string.IsNullOrWhiteSpace(val) &&
            !string.Equals(val, "auto", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(val, "000000", StringComparison.OrdinalIgnoreCase))
        {
            return (true, val);
        }

        return (false, val);
    }

    public static bool IsMidGraphemeOrSurrogate(string text, int index)
    {
        if (index <= 0 || index >= text.Length)
        {
            return false;
        }

        if (char.IsLowSurrogate(text[index]) && char.IsHighSurrogate(text[index - 1]))
        {
            return true;
        }

        UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(text, index);
        return cat is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.EnclosingMark;
    }

    public static bool NeedsPreserveSpace(string text) =>
        text.Length > 0 && (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1]));

    public static List<string> ValidateDoc(WordprocessingDocument doc) =>
        new OpenXmlValidator()
            .Validate(doc)
            .Select(e => $"{e.Path?.XPath ?? "/"}: {e.Description}")
            .Distinct(StringComparer.Ordinal)
            .ToList();

    public static Dictionary<string, string> ReadUncompressedEntryHashes(string filePath)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            using Stream s = entry.Open();
            string sha = Convert.ToHexStringLower(SHA256.HashData(s));
            string normalized = "/" + entry.FullName.Replace('\\', '/').TrimStart('/');
            result[normalized] = sha;
        }

        return result;
    }

    public static List<PartHashComparison> ComparePartHashes(
        Dictionary<string, string> source,
        Dictionary<string, string> output)
    {
        var allUris = source.Keys.Union(output.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(u => u, StringComparer.OrdinalIgnoreCase);

        var list = new List<PartHashComparison>();
        foreach (string uri in allUris)
        {
            source.TryGetValue(uri, out string? srcHash);
            output.TryGetValue(uri, out string? outHash);
            srcHash ??= string.Empty;
            outHash ??= string.Empty;
            list.Add(new PartHashComparison(
                uri,
                srcHash,
                outHash,
                !string.Equals(srcHash, outHash, StringComparison.Ordinal)));
        }

        return list;
    }

    public static void CopyReadOnly(string sourcePath, string destinationPath)
    {
        using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
    }

    public static string ComputeStringSha256(string input) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));

    public static Dictionary<string, int> CountBodyParagraphTextHashes(Body body)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (Paragraph p in body.Elements<Paragraph>())
        {
            var (text, _, _) = AnalyzeParagraph(p);
            string hash = ComputeStringSha256(text);
            counts[hash] = counts.GetValueOrDefault(hash) + 1;
        }
        return counts;
    }

    public static (bool Ok, Paragraph? Paragraph, string FullText, BlockReason Reason, string Message) ResolveUniqueBodyParagraph(
        Body body,
        Dictionary<string, Paragraph> paragraphMap,
        Dictionary<string, int> bodyTextHashCounts,
        BlockLocator locator)
    {
        if (!string.Equals(locator.PartUri, "/word/document.xml", StringComparison.OrdinalIgnoreCase))
        {
            return (false, null, string.Empty, BlockReason.ProtectedBoundaryCrossed,
                $"Only '/word/document.xml' is patchable (requested '{locator.PartUri}').");
        }

        if (!paragraphMap.TryGetValue(locator.StructuralPath, out Paragraph? paragraph))
        {
            return (false, null, string.Empty, BlockReason.StaleLocator,
                $"Target block '{locator.StructuralPath}' not found.");
        }

        if (paragraph.Parent != body)
        {
            return (false, null, string.Empty, BlockReason.ProtectedBoundaryCrossed,
                $"Block-level insert/delete is restricted to direct body paragraphs ('{locator.StructuralPath}').");
        }

        var (fullText, _, _) = AnalyzeParagraph(paragraph);
        string actualHash = ComputeStringSha256(fullText);

        if (!string.Equals(actualHash, locator.ExpectedTextHash, StringComparison.OrdinalIgnoreCase))
        {
            return (false, null, fullText, BlockReason.StaleLocator,
                $"Text hash mismatch at '{locator.StructuralPath}': expected={locator.ExpectedTextHash}, actual={actualHash}.");
        }

        if (bodyTextHashCounts.GetValueOrDefault(actualHash) > 1 &&
            string.IsNullOrWhiteSpace(locator.ExpectedContextHash))
        {
            return (false, null, fullText, BlockReason.AmbiguousLocator,
                $"Ambiguous/duplicate paragraph at '{locator.StructuralPath}' without disambiguating context hash.");
        }

        return (true, paragraph, fullText, BlockReason.None, string.Empty);
    }

    public static bool HasSectionBreak(Paragraph paragraph) =>
        paragraph.ParagraphProperties?.SectionProperties is not null;

    // sectPrChange is deliberately absent: it is page-setup only, lives
    // inside w:pPr/w:sectPr, and is preserved untouched (ADR-009). The
    // section-break paragraph itself stays protected by HasSectionBreak
    // checks (no delete, no insert-after); insert-before is safe because
    // BuildClonedParagraphProperties strips w:sectPr from the new paragraph.
    public static bool HasProtectedBlockElements(Paragraph paragraph) =>
        paragraph.Descendants().Any(d => d.LocalName is
            "bookmarkStart" or "bookmarkEnd" or
            "fldSimple" or "fldChar" or
            "sdt" or "drawing" or "pict" or
            "ins" or "del" or "moveFrom" or "moveTo" or
            "rPrChange" or "pPrChange");

    public static ParagraphProperties BuildClonedParagraphProperties(
        Paragraph anchor,
        bool inheritStyle,
        bool inheritNumbering,
        string? explicitStyleId)
    {
        ParagraphProperties pPr = anchor.ParagraphProperties is not null
            ? (ParagraphProperties)anchor.ParagraphProperties.CloneNode(true)
            : new ParagraphProperties();

        pPr.RemoveAllChildren<SectionProperties>();
        pPr.RemoveAllChildren<ParagraphPropertiesChange>();
        pPr.RemoveAllChildren<ParagraphMarkRunProperties>();

        if (!inheritStyle)
        {
            pPr.RemoveAllChildren<ParagraphStyleId>();
        }

        if (!inheritNumbering)
        {
            pPr.RemoveAllChildren<NumberingProperties>();
        }

        if (!string.IsNullOrWhiteSpace(explicitStyleId))
        {
            pPr.RemoveAllChildren<ParagraphStyleId>();
            pPr.PrependChild(new ParagraphStyleId { Val = explicitStyleId });
        }

        return pPr;
    }

    public static Paragraph BuildRedlineInsertedParagraph(
        Paragraph anchor,
        InsertBlockPatch patch)
    {
        var newP = new Paragraph();
        ParagraphProperties pPr = BuildClonedParagraphProperties(
            anchor,
            patch.InheritStyle,
            patch.InheritNumbering,
            patch.ExplicitStyleId);
        if (pPr.HasChildren)
        {
            newP.AppendChild(pPr);
        }

        var run = new Run();
        RunProperties? baseRPr = anchor.Elements<Run>().FirstOrDefault()?.RunProperties;
        RunProperties rPr = baseRPr is not null
            ? (RunProperties)baseRPr.CloneNode(true)
            : new RunProperties();
        rPr.Color = new Color { Val = "FF0000" };
        run.AppendChild(rPr);

        var t = new Text(patch.Text);
        if (NeedsPreserveSpace(patch.Text))
        {
            t.Space = SpaceProcessingModeValues.Preserve;
        }
        run.AppendChild(t);
        newP.AppendChild(run);

        return newP;
    }

    public static Paragraph BuildTrackedInsertedParagraph(
        Paragraph anchor,
        InsertBlockPatch patch,
        string author,
        DateTime revDateUtc,
        ref int nextRevId,
        bool markPrecedingParagraphBreakInstead = false)
    {
        var newP = new Paragraph();
        ParagraphProperties pPr = BuildClonedParagraphProperties(
            anchor,
            patch.InheritStyle,
            patch.InheritNumbering,
            patch.ExplicitStyleId);

        if (markPrecedingParagraphBreakInstead)
        {
            anchor.ParagraphProperties ??= new ParagraphProperties();
            ParagraphMarkRunProperties? anchorMarkRPr = anchor.ParagraphProperties.GetFirstChild<ParagraphMarkRunProperties>();
            if (anchorMarkRPr is null)
            {
                anchorMarkRPr = new ParagraphMarkRunProperties();
                anchor.ParagraphProperties.AppendChild(anchorMarkRPr);
            }
            anchorMarkRPr.AppendChild(new Inserted
            {
                Id = (nextRevId++).ToString(),
                Author = author,
                Date = revDateUtc
            });
        }
        else
        {
            var pMarkRPr = new ParagraphMarkRunProperties();
            pMarkRPr.AppendChild(new Inserted
            {
                Id = (nextRevId++).ToString(),
                Author = author,
                Date = revDateUtc
            });
            pPr.AppendChild(pMarkRPr);
        }

        if (pPr.HasChildren)
        {
            newP.AppendChild(pPr);
        }

        var ins = new InsertedRun
        {
            Id = (nextRevId++).ToString(),
            Author = author,
            Date = revDateUtc
        };
        var run = new Run();
        RunProperties? baseRPr = anchor.Elements<Run>().FirstOrDefault()?.RunProperties;
        if (baseRPr is not null && baseRPr.HasChildren)
        {
            run.AppendChild((RunProperties)baseRPr.CloneNode(true));
        }

        var t = new Text(patch.Text);
        if (NeedsPreserveSpace(patch.Text))
        {
            t.Space = SpaceProcessingModeValues.Preserve;
        }
        run.AppendChild(t);
        ins.AppendChild(run);
        newP.AppendChild(ins);

        return newP;
    }

    public static void MarkParagraphDeletedTracked(
        Paragraph target,
        string author,
        DateTime revDateUtc,
        ref int nextRevId)
    {
        target.ParagraphProperties ??= new ParagraphProperties();
        ParagraphMarkRunProperties? markRPr = target.ParagraphProperties.GetFirstChild<ParagraphMarkRunProperties>();
        if (markRPr is null)
        {
            markRPr = new ParagraphMarkRunProperties();
            target.ParagraphProperties.AppendChild(markRPr);
        }

        markRPr.AppendChild(new Deleted
        {
            Id = (nextRevId++).ToString(),
            Author = author,
            Date = revDateUtc
        });

        List<Run> existingRuns = target.Elements<Run>().ToList();
        if (existingRuns.Count > 0)
        {
            var del = new DeletedRun
            {
                Id = (nextRevId++).ToString(),
                Author = author,
                Date = revDateUtc
            };

            foreach (Run r in existingRuns)
            {
                var delR = new Run();
                if (r.RunProperties is not null && r.RunProperties.HasChildren)
                {
                    delR.AppendChild((RunProperties)r.RunProperties.CloneNode(true));
                }

                foreach (OpenXmlElement child in r.ChildElements)
                {
                    if (child is Text t)
                    {
                        var dt = new DeletedText(t.Text);
                        if (NeedsPreserveSpace(t.Text))
                        {
                            dt.Space = SpaceProcessingModeValues.Preserve;
                        }
                        delR.AppendChild(dt);
                    }
                    else if (child is not RunProperties)
                    {
                        delR.AppendChild(child.CloneNode(true));
                    }
                }

                del.AppendChild(delR);
                r.Remove();
            }

            target.AppendChild(del);
        }
    }

    public static List<TableInventory> ReadTableInventories(Body body)
    {
        var result = new List<TableInventory>();
        int tableOrd = 0;

        foreach (Table tbl in body.Elements<Table>())
        {
            tableOrd++;
            string tblPath = $"/w:document/w:body/w:tbl[{tableOrd}]";
            List<long> gridWidths = tbl.GetFirstChild<TableGrid>()?
                .Elements<GridColumn>()
                .Select(gc => long.TryParse(gc.Width?.Value, out long w) ? w : 0L)
                .ToList() ?? [];

            bool hasNested = tbl.Descendants<Table>().Any();
            bool irregular = false;
            string? irregularReason = null;

            if (gridWidths.Count == 0)
            {
                irregular = true;
                irregularReason = "Table is missing w:tblGrid/w:gridCol column definitions.";
            }

            var rows = new List<TableRowInfo>();
            int rowIdx = 0;
            foreach (TableRow tr in tbl.Elements<TableRow>())
            {
                TableRowProperties? trPr = tr.TableRowProperties;
                bool isHeader = trPr?.GetFirstChild<TableHeader>() is not null;
                bool cantSplit = trPr?.GetFirstChild<CantSplit>() is not null;
                int gridBefore = trPr?.GetFirstChild<GridBefore>()?.Val?.Value ?? 0;
                int gridAfter = trPr?.GetFirstChild<GridAfter>()?.Val?.Value ?? 0;

                if (gridBefore > 0 || gridAfter > 0)
                {
                    irregular = true;
                    irregularReason ??= $"Row {rowIdx} uses gridBefore={gridBefore}/gridAfter={gridAfter}.";
                }

                int logicalCol = gridBefore;
                int physicalIdx = 0;
                var cells = new List<TableCellInfo>();

                foreach (TableCell tc in tr.Elements<TableCell>())
                {
                    TableCellProperties? tcPr = tc.TableCellProperties;
                    int gridSpan = tcPr?.GridSpan?.Val?.Value ?? 1;
                    if (gridSpan < 1)
                    {
                        irregular = true;
                        irregularReason ??= $"Row {rowIdx} cell {physicalIdx} has invalid gridSpan={gridSpan}.";
                        gridSpan = 1;
                    }

                    string? vMerge = tcPr?.VerticalMerge is null
                        ? null
                        : tcPr.VerticalMerge.Val?.Value == MergedCellValues.Restart
                            ? "restart"
                            : "continue";
                    bool isContinuation = string.Equals(vMerge, "continue", StringComparison.Ordinal);

                    long? widthDxa = long.TryParse(tcPr?.TableCellWidth?.Width?.Value, out long tcW) ? tcW : null;
                    string? shadingFill = tcPr?.Shading?.Fill?.Value;

                    string cellPath = $"{tblPath}/w:tr[{rowIdx + 1}]/w:tc[{physicalIdx + 1}]";
                    var pPaths = new List<string>();
                    var pTexts = new List<string>();
                    int pOrd = 0;
                    foreach (Paragraph cp in tc.Elements<Paragraph>())
                    {
                        pOrd++;
                        pPaths.Add($"{cellPath}/w:p[{pOrd}]");
                        pTexts.Add(AnalyzeParagraph(cp).FullText);
                    }

                    string cellSig = $"{string.Join("\n", pTexts)}|gs={gridSpan}|vm={vMerge ?? ""}|lc={logicalCol}";
                    string cellHash = ComputeStringSha256(cellSig);

                    cells.Add(new TableCellInfo(
                        LogicalRowIndex: rowIdx,
                        LogicalColumnIndex: logicalCol,
                        PhysicalCellIndex: physicalIdx,
                        GridSpan: gridSpan,
                        VerticalMerge: vMerge,
                        IsMergedContinuation: isContinuation,
                        CellStructuralPath: cellPath,
                        CellHash: cellHash,
                        ParagraphPaths: pPaths,
                        ParagraphTexts: pTexts,
                        WidthDxa: widthDxa,
                        ShadingFill: shadingFill));

                    logicalCol += gridSpan;
                    physicalIdx++;
                }

                if (!irregular && gridWidths.Count > 0 && logicalCol + gridAfter != gridWidths.Count)
                {
                    irregular = true;
                    irregularReason ??= $"Row {rowIdx} logical column span ({logicalCol + gridAfter}) does not match tblGrid ({gridWidths.Count}).";
                }

                rows.Add(new TableRowInfo(
                    RowIndex: rowIdx,
                    IsHeaderRow: isHeader,
                    CantSplit: cantSplit,
                    GridBefore: gridBefore,
                    GridAfter: gridAfter,
                    Cells: cells));
                rowIdx++;
            }

            result.Add(new TableInventory(
                TableStructuralPath: tblPath,
                TableIndex: tableOrd - 1,
                GridColumnCount: gridWidths.Count,
                GridColumnWidthsDxa: gridWidths,
                HasNestedTables: hasNested,
                HasIrregularGrid: irregular,
                IrregularReason: irregularReason,
                Rows: rows));
        }

        return result;
    }

    public static List<ReplaceTextPatch> ConvertCellPatchesToTextPatches(
        Body body,
        PatchPlan plan,
        List<PatchItemOutcome> outcomes,
        List<BlockReason> blockReasons,
        List<string> errors)
    {
        var converted = new List<ReplaceTextPatch>();

        foreach (TableStructureEditRequest structReq in plan.TableStructureEdits)
        {
            string msg = $"Table structural modification '{structReq.RequestedOperation}' on '{structReq.TableStructuralPath}' is blocked for manual review (AC07).";
            blockReasons.Add(BlockReason.TableStructureUpdateBlocked);
            errors.Add(msg);
            outcomes.Add(new PatchItemOutcome(
                structReq.PatchId,
                structReq.TableStructuralPath,
                PatchOperationStatus.Blocked,
                BlockReason.TableStructureUpdateBlocked,
                msg,
                TargetXmlModified: false));
        }

        if (plan.ReplaceCellPatches.Count == 0)
        {
            return converted;
        }

        List<TableInventory> tables = ReadTableInventories(body);
        var byPath = tables.ToDictionary(t => t.TableStructuralPath, StringComparer.Ordinal);

        foreach (ReplaceCellTextPatch cellPatch in plan.ReplaceCellPatches)
        {
            CellLocator loc = cellPatch.Locator;
            if (!string.Equals(loc.PartUri, "/word/document.xml", StringComparison.OrdinalIgnoreCase))
            {
                AddCellBlocked(outcomes, blockReasons, errors, cellPatch, loc.TableStructuralPath, BlockReason.ProtectedBoundaryCrossed,
                    $"Only '/word/document.xml' table cells are patchable (requested '{loc.PartUri}').");
                continue;
            }

            if (!byPath.TryGetValue(loc.TableStructuralPath, out TableInventory? tbl))
            {
                AddCellBlocked(outcomes, blockReasons, errors, cellPatch, loc.TableStructuralPath, BlockReason.StaleLocator,
                    $"Target table '{loc.TableStructuralPath}' not found.");
                continue;
            }

            if (tbl.HasNestedTables)
            {
                AddCellBlocked(outcomes, blockReasons, errors, cellPatch, loc.TableStructuralPath, BlockReason.NestedTableUnsupported,
                    $"Table '{loc.TableStructuralPath}' contains nested tables and is blocked.");
                continue;
            }

            if (tbl.HasIrregularGrid)
            {
                AddCellBlocked(outcomes, blockReasons, errors, cellPatch, loc.TableStructuralPath, BlockReason.IrregularTableGrid,
                    $"Table '{loc.TableStructuralPath}' has irregular grid ({tbl.IrregularReason}) and is blocked.");
                continue;
            }

            if (loc.LogicalRowIndex < 0 || loc.LogicalRowIndex >= tbl.Rows.Count)
            {
                AddCellBlocked(outcomes, blockReasons, errors, cellPatch, loc.TableStructuralPath, BlockReason.StaleLocator,
                    $"Logical row index {loc.LogicalRowIndex} out of range for '{loc.TableStructuralPath}'.");
                continue;
            }

            TableRowInfo row = tbl.Rows[loc.LogicalRowIndex];
            TableCellInfo? cell = row.Cells.FirstOrDefault(c => c.LogicalColumnIndex == loc.LogicalColumnIndex);
            if (cell is null)
            {
                AddCellBlocked(outcomes, blockReasons, errors, cellPatch, loc.TableStructuralPath, BlockReason.StaleLocator,
                    $"Logical cell ({loc.LogicalRowIndex}, {loc.LogicalColumnIndex}) not found in '{loc.TableStructuralPath}'.");
                continue;
            }

            if (!string.Equals(cell.CellHash, loc.ExpectedCellHash, StringComparison.OrdinalIgnoreCase))
            {
                AddCellBlocked(outcomes, blockReasons, errors, cellPatch, cell.CellStructuralPath, BlockReason.StaleLocator,
                    $"Cell hash mismatch at '{cell.CellStructuralPath}': expected={loc.ExpectedCellHash}, actual={cell.CellHash}.");
                continue;
            }

            if (loc.ParagraphIndex < 0 || loc.ParagraphIndex >= cell.ParagraphPaths.Count)
            {
                AddCellBlocked(outcomes, blockReasons, errors, cellPatch, cell.CellStructuralPath, BlockReason.StaleLocator,
                    $"Paragraph index {loc.ParagraphIndex} out of range in '{cell.CellStructuralPath}'.");
                continue;
            }

            string paraPath = cell.ParagraphPaths[loc.ParagraphIndex];
            converted.Add(new ReplaceTextPatch(
                cellPatch.PatchId,
                new BlockLocator(loc.PartUri, paraPath, loc.ExpectedTextHash),
                cellPatch.StartUtf16,
                cellPatch.EndUtf16,
                cellPatch.ExpectedOriginalSlice,
                cellPatch.ReplacementText,
                cellPatch.ConflictPolicy));
        }

        return converted;
    }

    private static void AddCellBlocked(
        List<PatchItemOutcome> outcomes,
        List<BlockReason> blockReasons,
        List<string> errors,
        ReplaceCellTextPatch cellPatch,
        string path,
        BlockReason reason,
        string message)
    {
        blockReasons.Add(reason);
        errors.Add(message);
        outcomes.Add(new PatchItemOutcome(
            cellPatch.PatchId,
            path,
            PatchOperationStatus.Blocked,
            reason,
            message,
            TargetXmlModified: false));
    }

    internal sealed record ResolvedDrawingNode(
        DrawingImageReference Info,
        Drawing DrawingElement,
        A.Blip? BlipElement);

    public static (List<DrawingImageReference> Drawings, List<MediaPartSummary> MediaParts) InspectBodyDrawings(
        MainDocumentPart mainPart,
        Body body)
    {
        List<ResolvedDrawingNode> nodes = ResolveBodyDrawingNodes(mainPart, body);
        var refCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var relIdsByMedia = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var mediaBytesInfo = new Dictionary<string, (string ContentType, string Sha256, long ByteSize)>(StringComparer.OrdinalIgnoreCase);

        foreach (ResolvedDrawingNode n in nodes)
        {
            if (n.Info.TargetMediaPartUri is string uri)
            {
                refCounts[uri] = refCounts.GetValueOrDefault(uri) + 1;
                if (!relIdsByMedia.TryGetValue(uri, out var rids))
                {
                    rids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    relIdsByMedia[uri] = rids;
                }
                if (n.Info.EmbedRelationshipId is string eid)
                {
                    rids.Add(eid);
                }
            }
        }

        foreach (ImagePart imgPart in mainPart.ImageParts)
        {
            string uri = "/" + imgPart.Uri.ToString().Replace('\\', '/').TrimStart('/');
            using Stream s = imgPart.GetStream(FileMode.Open, FileAccess.Read);
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            byte[] bytes = ms.ToArray();
            string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
            mediaBytesInfo[uri] = (imgPart.ContentType, sha, bytes.LongLength);
        }

        var drawings = nodes
            .Select(n => n.Info with
            {
                MediaReferenceCount = n.Info.TargetMediaPartUri is string u ? refCounts.GetValueOrDefault(u) : 0
            })
            .ToList();

        var mediaParts = mediaBytesInfo
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new MediaPartSummary(
                PartUri: kv.Key,
                ContentType: kv.Value.ContentType,
                Sha256: kv.Value.Sha256,
                ByteSize: kv.Value.ByteSize,
                ReferenceCount: refCounts.GetValueOrDefault(kv.Key),
                RelationshipIds: relIdsByMedia.TryGetValue(kv.Key, out var rids)
                    ? rids.OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToArray()
                    : []))
            .ToList();

        return (drawings, mediaParts);
    }

    internal static List<ResolvedDrawingNode> ResolveBodyDrawingNodes(MainDocumentPart mainPart, Body body)
    {
        var nodes = new List<ResolvedDrawingNode>();
        int drawingOrd = 0;

        foreach (Drawing drawing in body.Descendants<Drawing>())
        {
            drawingOrd++;
            string drawingPath = $"/w:document/w:body//w:drawing[{drawingOrd}]";
            bool inTrackedRev = HasTrackedRevisionAncestor(drawing);

            DW.Inline? inline = drawing.GetFirstChild<DW.Inline>();
            DW.Anchor? anchor = drawing.GetFirstChild<DW.Anchor>();

            DrawingPlacementKind placement = anchor is not null
                ? DrawingPlacementKind.FloatingAnchor
                : DrawingPlacementKind.Inline;

            DW.DocProperties? docPr = inline?.GetFirstChild<DW.DocProperties>()
                ?? anchor?.GetFirstChild<DW.DocProperties>();
            DW.Extent? extent = inline?.GetFirstChild<DW.Extent>()
                ?? anchor?.GetFirstChild<DW.Extent>();

            uint docPrId = docPr?.Id?.Value ?? 0u;
            string? docPrName = docPr?.Name?.Value;
            long cx = extent?.Cx?.Value ?? 0L;
            long cy = extent?.Cy?.Value ?? 0L;

            A.Blip? blip = drawing.Descendants<A.Blip>().FirstOrDefault();
            A.SourceRectangle? srcRect = drawing.Descendants<A.SourceRectangle>().FirstOrDefault();
            ImageCropRect? crop = srcRect is null
                ? null
                : new ImageCropRect(srcRect.Left?.Value, srcRect.Top?.Value, srcRect.Right?.Value, srcRect.Bottom?.Value);

            string? embedId = blip?.Embed?.Value;
            string? linkId = blip?.Link?.Value;
            bool isExternal = !string.IsNullOrWhiteSpace(linkId);

            string? targetMediaUri = null;
            string? contentType = null;
            string? mediaSha = null;

            if (!string.IsNullOrWhiteSpace(embedId) &&
                mainPart.TryGetPartById(embedId, out OpenXmlPart? part) &&
                part is ImagePart imgPart)
            {
                targetMediaUri = "/" + imgPart.Uri.ToString().Replace('\\', '/').TrimStart('/');
                contentType = imgPart.ContentType;
                using Stream s = imgPart.GetStream(FileMode.Open, FileAccess.Read);
                mediaSha = Convert.ToHexStringLower(SHA256.HashData(s));
            }

            nodes.Add(new ResolvedDrawingNode(
                new DrawingImageReference(
                    DrawingPath: drawingPath,
                    PartUri: "/word/document.xml",
                    Placement: placement,
                    DocPrId: docPrId,
                    DocPrName: docPrName,
                    ExtentCx: cx,
                    ExtentCy: cy,
                    SourceCrop: crop,
                    EmbedRelationshipId: embedId,
                    LinkRelationshipId: linkId,
                    TargetMediaPartUri: targetMediaUri,
                    MediaContentType: contentType,
                    MediaSha256: mediaSha,
                    MediaReferenceCount: 0,
                    IsInsideTrackedRevision: inTrackedRev,
                    IsExternalLink: isExternal),
                drawing,
                blip));
        }

        return nodes;
    }

    private static bool HasTrackedRevisionAncestor(OpenXmlElement element)
    {
        OpenXmlElement? cur = element.Parent;
        while (cur is not null)
        {
            if (cur.LocalName is "ins" or "del" or "moveFrom" or "moveTo")
            {
                return true;
            }
            cur = cur.Parent;
        }
        return false;
    }

    public static (bool Ok, List<(ReplaceImagePatch Patch, ResolvedDrawingNode Target, byte[] ImageBytes, PartTypeInfo PartType)> Validated)
        ValidateImagePatches(
            MainDocumentPart mainPart,
            Body body,
            PatchPlan plan,
            List<PatchItemOutcome> outcomes,
            List<BlockReason> blockReasons,
            List<string> errors)
    {
        var validated = new List<(ReplaceImagePatch, ResolvedDrawingNode, byte[], PartTypeInfo)>();
        if (plan.ReplaceImagePatches.Count == 0)
        {
            return (true, validated);
        }

        List<ResolvedDrawingNode> nodes = ResolveBodyDrawingNodes(mainPart, body);

        foreach (ReplaceImagePatch imgPatch in plan.ReplaceImagePatches)
        {
            ImageLocator loc = imgPatch.Locator;
            if (!string.Equals(loc.PartUri, "/word/document.xml", StringComparison.OrdinalIgnoreCase))
            {
                AddImageBlocked(outcomes, blockReasons, errors, imgPatch, loc.DrawingPath, BlockReason.ProtectedBoundaryCrossed,
                    $"Only '/word/document.xml' drawings are patchable (requested '{loc.PartUri}').");
                continue;
            }

            ResolvedDrawingNode? target = nodes.FirstOrDefault(n =>
                string.Equals(n.Info.DrawingPath, loc.DrawingPath, StringComparison.Ordinal) &&
                n.Info.DocPrId == loc.DocPrId);

            if (target is null)
            {
                AddImageBlocked(outcomes, blockReasons, errors, imgPatch, loc.DrawingPath, BlockReason.StaleLocator,
                    $"Target drawing '{loc.DrawingPath}' (docPrId={loc.DocPrId}) not found.");
                continue;
            }

            if (target.Info.IsExternalLink)
            {
                AddImageBlocked(outcomes, blockReasons, errors, imgPatch, loc.DrawingPath, BlockReason.ExternalImageUnsupported,
                    $"Drawing '{loc.DrawingPath}' uses an external/linked image relationship (r:link='{target.Info.LinkRelationshipId}') and is blocked.");
                continue;
            }

            if (target.Info.IsInsideTrackedRevision)
            {
                AddImageBlocked(outcomes, blockReasons, errors, imgPatch, loc.DrawingPath, BlockReason.TrackedImageUnsupported,
                    $"Drawing '{loc.DrawingPath}' is wrapped in a tracked revision; tracked image replacement is not supported.");
                continue;
            }

            if (target.Info.Placement == DrawingPlacementKind.FloatingAnchor)
            {
                AddImageBlocked(outcomes, blockReasons, errors, imgPatch, loc.DrawingPath, BlockReason.FloatingImageUnsupported,
                    $"Drawing '{loc.DrawingPath}' is a floating wp:anchor image and is blocked.");
                continue;
            }

            if (!string.Equals(target.Info.MediaSha256, loc.ExpectedMediaSha256, StringComparison.OrdinalIgnoreCase))
            {
                AddImageBlocked(outcomes, blockReasons, errors, imgPatch, loc.DrawingPath, BlockReason.ImageHashMismatch,
                    $"Media SHA-256 mismatch at '{loc.DrawingPath}': expected={loc.ExpectedMediaSha256}, actual={target.Info.MediaSha256}.");
                continue;
            }

            if (!string.IsNullOrWhiteSpace(loc.ExpectedRelationshipId) &&
                !string.Equals(target.Info.EmbedRelationshipId, loc.ExpectedRelationshipId, StringComparison.Ordinal))
            {
                AddImageBlocked(outcomes, blockReasons, errors, imgPatch, loc.DrawingPath, BlockReason.StaleLocator,
                    $"Relationship ID mismatch at '{loc.DrawingPath}': expected={loc.ExpectedRelationshipId}, actual={target.Info.EmbedRelationshipId}.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(imgPatch.ReplacementImagePath) || !File.Exists(imgPatch.ReplacementImagePath))
            {
                AddImageBlocked(outcomes, blockReasons, errors, imgPatch, loc.DrawingPath, BlockReason.FileNotFound,
                    $"Replacement image file not found: '{imgPatch.ReplacementImagePath}'.");
                continue;
            }

            byte[] imgBytes = File.ReadAllBytes(imgPatch.ReplacementImagePath);
            if (!TryDetectImagePartType(imgBytes, out PartTypeInfo partType))
            {
                AddImageBlocked(outcomes, blockReasons, errors, imgPatch, loc.DrawingPath, BlockReason.InvalidImageFormat,
                    $"Replacement file '{imgPatch.ReplacementImagePath}' does not contain a valid PNG/JPEG/GIF/BMP/TIFF image signature.");
                continue;
            }

            validated.Add((imgPatch, target, imgBytes, partType));
        }

        return (blockReasons.Count == 0, validated);
    }

    public static List<string> ApplyValidatedImagePatches(
        MainDocumentPart mainPart,
        List<(ReplaceImagePatch Patch, ResolvedDrawingNode Target, byte[] ImageBytes, PartTypeInfo PartType)> validated,
        List<PatchItemOutcome> outcomes)
    {
        var createdUris = new List<string>();
        foreach (var (patch, target, bytes, partType) in validated)
        {
            // Copy-on-write: always allocate a NEW ImagePart + NEW relationship ID, never overwrite shared media!
            ImagePart newImagePart = mainPart.AddImagePart(partType);
            using (var ms = new MemoryStream(bytes, writable: false))
            {
                newImagePart.FeedData(ms);
            }

            string newRelId = mainPart.GetIdOfPart(newImagePart);
            target.BlipElement!.Embed = newRelId;

            string newUri = "/" + newImagePart.Uri.ToString().Replace('\\', '/').TrimStart('/');
            createdUris.Add(newUri);

            outcomes.Add(new PatchItemOutcome(
                patch.PatchId,
                patch.Locator.DrawingPath,
                PatchOperationStatus.Applied,
                BlockReason.None,
                $"Copy-on-write image replacement applied: newPart='{newUri}', newRelId='{newRelId}'.",
                TargetXmlModified: true));
        }
        return createdUris;
    }

    private static bool TryDetectImagePartType(byte[] bytes, out PartTypeInfo partType)
    {
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            partType = ImagePartType.Png;
            return true;
        }

        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            partType = ImagePartType.Jpeg;
            return true;
        }

        if (bytes.Length >= 4 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x38)
        {
            partType = ImagePartType.Gif;
            return true;
        }

        if (bytes.Length >= 2 && bytes[0] == 0x42 && bytes[1] == 0x4D)
        {
            partType = ImagePartType.Bmp;
            return true;
        }

        if (bytes.Length >= 4 &&
            ((bytes[0] == 0x49 && bytes[1] == 0x49 && bytes[2] == 0x2A && bytes[3] == 0x00) ||
             (bytes[0] == 0x4D && bytes[1] == 0x4D && bytes[2] == 0x00 && bytes[3] == 0x2A)))
        {
            partType = ImagePartType.Tiff;
            return true;
        }

        partType = default;
        return false;
    }

    private static void AddImageBlocked(
        List<PatchItemOutcome> outcomes,
        List<BlockReason> blockReasons,
        List<string> errors,
        ReplaceImagePatch imgPatch,
        string path,
        BlockReason reason,
        string message)
    {
        blockReasons.Add(reason);
        errors.Add(message);
        outcomes.Add(new PatchItemOutcome(
            imgPatch.PatchId,
            path,
            PatchOperationStatus.Blocked,
            reason,
            message,
            TargetXmlModified: false));
    }
}
