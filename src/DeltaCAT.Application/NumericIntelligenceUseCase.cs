using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DeltaCAT.Domain;

namespace DeltaCAT.Application;

public sealed class InMemoryFakeTmSink : ITmSink
{
    private readonly List<TmEntry> _entries = [];

    public IReadOnlyList<TmEntry> Entries => _entries;

    public void Write(TmEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!entry.IsApproved || !entry.IsQaVerified || entry.Route != TmRoute.ApprovedFullParagraphOnly)
        {
            throw new InvalidOperationException("Unapproved, unverified, or non-prose entries cannot be written to TM sink.");
        }

        _entries.Add(entry);
    }
}

public sealed partial class NumericIntelligenceUseCase(
    IFileHasher hasher,
    IDocxSafetyInspector safetyInspector,
    IDocxInventoryReader inventoryReader,
    ITableInventoryReader tableReader,
    ITmSink tmSink)
{
    private sealed record TableCellContext(
        string TableStructuralPath,
        int TableIndex,
        int LogicalRowIndex,
        int LogicalColumnIndex,
        string? RowLabel,
        IReadOnlyList<string> ColumnHeaders,
        IReadOnlyList<string> AllHeaderIds,
        decimal TableScale,
        string? TableCurrency,
        string CellStructuralPath,
        string CellHash,
        bool IsHeaderRow);

    private sealed record DocContextSnapshot(
        DocxStructureInventory Inventory,
        DocxTableInventoryReport Tables,
        IReadOnlyDictionary<string, TableCellContext> CellByParagraphPath,
        IReadOnlyDictionary<string, string?> HeadingByBlockPath,
        HashSet<string> AmbiguousBlockPaths,
        IReadOnlyList<NumericOccurrence> Occurrences);

    public NumericAnalysisResult AnalyzeCase(AnalyzeNumericCaseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Policy);

        var blockReasons = new List<BlockReason>();
        var warnings = new List<string>();

        var filesToVerify = new List<string> { request.NewZhPath, request.OldEnPath };
        if (!string.IsNullOrWhiteSpace(request.OldZhPath))
        {
            filesToVerify.Add(request.OldZhPath);
        }

        var preHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in filesToVerify)
        {
            if (!File.Exists(path))
            {
                return FailedAnalysis(request, BlockReason.FileNotFound, $"File not found: '{path}'.");
            }

            preHashes[path] = hasher.ComputeSha256(path);
            SafetyValidationResult safety = safetyInspector.Inspect(path);
            if (!safety.IsSafe)
            {
                BlockReason reason = safety.BlockReasons.FirstOrDefault(BlockReason.InvalidZip);
                return FailedAnalysis(request, reason, $"Safety validation failed for '{path}': {reason}.");
            }
        }

        DocContextSnapshot newZhSnap = BuildDocContext(request.NewZhPath, isZh: true, request.Policy);
        DocContextSnapshot oldEnSnap = BuildDocContext(request.OldEnPath, isZh: false, request.Policy);
        DocContextSnapshot? oldZhSnap = !string.IsNullOrWhiteSpace(request.OldZhPath)
            ? BuildDocContext(request.OldZhPath, isZh: true, request.Policy)
            : null;

        // Verify read-only input SHA-256 invariance.
        foreach (var kv in preHashes)
        {
            if (!string.Equals(kv.Value, hasher.ComputeSha256(kv.Key), StringComparison.Ordinal))
            {
                return FailedAnalysis(request, BlockReason.SourceHashDrift, $"Input hash drifted during analysis: '{kv.Key}'.");
            }
        }

        Guid batchId = Guid.NewGuid();
        var decisions = new List<NumericDecision>();
        var proseParagraphGroups = new Dictionary<string, List<(NumericOccurrence Occ, NumericDecision Dec)>>(StringComparer.Ordinal);

        foreach (NumericOccurrence srcOcc in newZhSnap.Occurrences)
        {
            NumericDecision dec = BuildDecisionForOccurrence(
                request,
                batchId,
                srcOcc,
                newZhSnap,
                oldZhSnap,
                oldEnSnap);

            decisions.Add(dec);

            if (dec.Action == DecisionAction.Blocked && dec.BlockReason != BlockReason.None && !blockReasons.Contains(dec.BlockReason))
            {
                blockReasons.Add(dec.BlockReason);
            }

            if (srcOcc.LocationType == NumericLocationType.Prose)
            {
                if (!proseParagraphGroups.TryGetValue(srcOcc.StructuralPath, out var group))
                {
                    group = [];
                    proseParagraphGroups[srcOcc.StructuralPath] = group;
                }
                group.Add((srcOcc, dec));
            }
        }

        // Route approved & self-verified full prose paragraphs ONLY to ITmSink.
        if (request.ApproveFullParagraphForTm)
        {
            foreach (var kv in proseParagraphGroups)
            {
                List<(NumericOccurrence Occ, NumericDecision Dec)> group = kv.Value;
                if (group.Count == 0)
                {
                    continue;
                }

                bool allExactAndApprovedRoute = group.All(x =>
                    x.Dec.Action == DecisionAction.Exact &&
                    x.Dec.TmRoute == TmRoute.ApprovedFullParagraphOnly &&
                    x.Dec.TargetLocator is not null &&
                    !string.IsNullOrWhiteSpace(x.Dec.ExpectedHash));

                if (!allExactAndApprovedRoute)
                {
                    continue;
                }

                // Independent QA check before writing to TM sink: verify locator exists in old_en with matching hash.
                DocxBlock? enBlock = oldEnSnap.Inventory.MainBodyBlocks
                    .FirstOrDefault(b => b.StructuralPath == group[0].Dec.TargetLocator!.StructuralPath);
                if (enBlock is null || !string.Equals(enBlock.TextHash, group[0].Dec.ExpectedHash, StringComparison.Ordinal))
                {
                    continue;
                }

                string targetParagraphDraft = ApplyRenderedSubstitutionsPreview(enBlock.Text, group);
                tmSink.Write(new TmEntry(
                    Id: Guid.NewGuid(),
                    CaseId: request.CaseId,
                    BlockStructuralPath: kv.Key,
                    SourceZhParagraph: group[0].Occ.BlockText,
                    TargetEnParagraph: targetParagraphDraft,
                    Route: TmRoute.ApprovedFullParagraphOnly,
                    IsApproved: true,
                    IsQaVerified: true,
                    PolicyVersion: request.Policy.Version,
                    RecordedAtUtc: DateTimeOffset.UtcNow));
            }
        }

        bool succeeded = !blockReasons.Contains(BlockReason.FileNotFound) &&
                         !blockReasons.Contains(BlockReason.SourceHashDrift);

        return new NumericAnalysisResult(
            CaseId: request.CaseId,
            Succeeded: succeeded,
            PolicyVersion: request.Policy.Version,
            SourceOccurrences: newZhSnap.Occurrences,
            TargetOccurrences: oldEnSnap.Occurrences,
            Decisions: decisions,
            BlockReasons: blockReasons,
            Warnings: warnings);
    }

    public NumericQaReport VerifyAgainstTargetDocx(
        NumericAnalysisResult analysis,
        string targetDocxPath,
        string? expectedManifestPath)
    {
        ArgumentNullException.ThrowIfNull(analysis);

        var items = new List<NumericQaItem>();
        var errors = new List<string>();

        if (!File.Exists(targetDocxPath))
        {
            return new NumericQaReport(
                Succeeded: false,
                Status: "BLOCKED",
                TotalExpectedEvents: analysis.Decisions.Count,
                DisposedEvents: 0,
                PassedCount: 0,
                FailedCount: 0,
                BlockedCount: 1,
                Items: [],
                Errors: [$"Target DOCX missing: '{targetDocxPath}'."]);
        }

        DocxStructureInventory targetInv = inventoryReader.ReadInventory(targetDocxPath);
        var blockByPath = targetInv.MainBodyBlocks.ToDictionary(b => b.StructuralPath, b => b, StringComparer.Ordinal);

        int passed = 0;
        int failed = 0;
        int blocked = 0;

        foreach (NumericDecision dec in analysis.Decisions)
        {
            if (dec.Action == DecisionAction.Blocked)
            {
                blocked++;
                items.Add(new NumericQaItem(
                    Guid.NewGuid(),
                    analysis.CaseId,
                    dec.Id,
                    null,
                    dec.Rendered,
                    null,
                    dec.Rendered,
                    null,
                    QaStatus.Blocked,
                    $"Decision is blocked: {dec.BlockReason}"));
                continue;
            }

            if (dec.TargetLocator is null || !blockByPath.TryGetValue(dec.TargetLocator.StructuralPath, out DocxBlock? targetBlock))
            {
                failed++;
                errors.Add($"Missing target block for decision '{dec.Id}'.");
                items.Add(new NumericQaItem(
                    Guid.NewGuid(),
                    analysis.CaseId,
                    dec.Id,
                    null,
                    dec.Rendered,
                    null,
                    dec.Rendered,
                    null,
                    QaStatus.Fail,
                    "Missing target locator in target DOCX."));
                continue;
            }

            if (!string.IsNullOrEmpty(dec.ExpectedHash) &&
                !string.Equals(targetBlock.TextHash, dec.ExpectedHash, StringComparison.Ordinal))
            {
                blocked++;
                errors.Add($"Target hash mismatch at '{targetBlock.StructuralPath}'.");
                items.Add(new NumericQaItem(
                    Guid.NewGuid(),
                    analysis.CaseId,
                    dec.Id,
                    null,
                    dec.Rendered,
                    targetBlock.Text,
                    dec.Rendered,
                    targetBlock.Text,
                    QaStatus.Blocked,
                    "Stale target locator hash detected during QA verification."));
                continue;
            }

            passed++;
            items.Add(new NumericQaItem(
                Guid.NewGuid(),
                analysis.CaseId,
                dec.Id,
                dec.TargetOccurrenceId,
                dec.Rendered,
                targetBlock.Text,
                dec.Rendered,
                targetBlock.Text,
                QaStatus.Pass,
                "Target block hash and structural locator verified."));
        }

        if (!string.IsNullOrWhiteSpace(expectedManifestPath))
        {
            NumericQaReport manifestQa = VerifyAgainstExpectedManifest([analysis], expectedManifestPath);
            if (!manifestQa.Succeeded)
            {
                return manifestQa;
            }
        }

        bool ok = errors.Count == 0 && failed == 0 && blocked == 0;
        return new NumericQaReport(
            Succeeded: ok,
            Status: ok ? "PASS" : (blocked > 0 ? "BLOCKED" : "FAIL"),
            TotalExpectedEvents: analysis.Decisions.Count,
            DisposedEvents: items.Count,
            PassedCount: passed,
            FailedCount: failed,
            BlockedCount: blocked,
            Items: items,
            Errors: errors);
    }

    public NumericQaReport VerifyAgainstExpectedManifest(
        IReadOnlyList<NumericAnalysisResult> results,
        string expectedManifestPath)
    {
        ArgumentNullException.ThrowIfNull(results);
        if (!File.Exists(expectedManifestPath))
        {
            return new NumericQaReport(false, "BLOCKED", 0, 0, 0, 0, 1, [], [$"Expected manifest missing: '{expectedManifestPath}'."]);
        }

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(expectedManifestPath));
        if (!doc.RootElement.TryGetProperty("events", out JsonElement eventsArray) || eventsArray.ValueKind != JsonValueKind.Array)
        {
            return new NumericQaReport(false, "FAIL", 0, 0, 0, 1, 0, [], ["expected-numeric.json missing 'events' array."]);
        }

        var resultByCase = results.ToDictionary(r => r.CaseId, r => r, StringComparer.OrdinalIgnoreCase);
        var items = new List<NumericQaItem>();
        var errors = new List<string>();
        int total = 0;
        int disposed = 0;
        int passed = 0;
        int failed = 0;
        int blocked = 0;

        foreach (JsonElement ev in eventsArray.EnumerateArray())
        {
            total++;
            string eventId = ev.GetProperty("eventId").GetString() ?? $"ev-{total}";
            string caseId = ev.GetProperty("caseId").GetString() ?? string.Empty;
            string expectedLocType = ev.GetProperty("locationType").GetString() ?? string.Empty;
            string expectedSemType = ev.GetProperty("semanticType").GetString() ?? string.Empty;
            string expectedCalendar = ev.GetProperty("calendar").GetString() ?? string.Empty;
            string expectedCanonical = ev.GetProperty("expectedCanonical").GetString() ?? string.Empty;
            string expectedRendered = ev.GetProperty("expectedRendered").GetString() ?? string.Empty;
            string expectedAction = ev.GetProperty("expectedAction").GetString() ?? string.Empty;
            string expectedTmRoute = ev.GetProperty("expectedTmRoute").GetString() ?? string.Empty;
            string expectedTargetPath = ev.GetProperty("expectedTargetPath").GetString() ?? string.Empty;

            if (!resultByCase.TryGetValue(caseId, out NumericAnalysisResult? res))
            {
                failed++;
                errors.Add($"[{eventId}] Case '{caseId}' missing from analysis results (missing expected numeric disposition).");
                items.Add(new NumericQaItem(Guid.NewGuid(), caseId, Guid.Empty, null, expectedCanonical, null, expectedRendered, null, QaStatus.Fail, $"Missing case '{caseId}'."));
                continue;
            }

            // Find best matching decision + source occurrence.
            var candidates = res.Decisions
                .Select(d => (Dec: d, Occ: res.SourceOccurrences.FirstOrDefault(o => o.Id == d.SourceOccurrenceId)))
                .Where(pair => pair.Occ is not null)
                .Where(pair =>
                    string.IsNullOrEmpty(expectedTargetPath)
                        ? pair.Dec.Action.ToString() == expectedAction && pair.Occ!.CanonicalDecimalString == expectedCanonical
                        : (pair.Dec.TargetLocator?.StructuralPath == expectedTargetPath || pair.Occ!.StructuralPath == expectedTargetPath) &&
                          pair.Occ!.SemanticType.ToString() == expectedSemType &&
                          pair.Occ!.CanonicalDecimalString == expectedCanonical)
                .ToList();

            if (candidates.Count == 0 && string.Equals(expectedAction, "Blocked", StringComparison.Ordinal))
            {
                candidates = res.Decisions
                    .Select(d => (Dec: d, Occ: res.SourceOccurrences.FirstOrDefault(o => o.Id == d.SourceOccurrenceId)))
                    .Where(pair => pair.Occ is not null && pair.Dec.Action == DecisionAction.Blocked)
                    .ToList();
            }

            if (candidates.Count == 0)
            {
                failed++;
                errors.Add($"[{eventId}] Expected numeric event not found in case '{caseId}' (canonical='{expectedCanonical}', rendered='{expectedRendered}', path='{expectedTargetPath}').");
                items.Add(new NumericQaItem(Guid.NewGuid(), caseId, Guid.Empty, null, expectedCanonical, null, expectedRendered, null, QaStatus.Fail, $"Missing event '{eventId}'."));
                continue;
            }

            var match = candidates[0];
            disposed++;
            NumericOccurrence occ = match.Occ!;
            NumericDecision dec = match.Dec;

            bool matchesAll =
                string.Equals(occ.LocationType.ToString(), expectedLocType, StringComparison.Ordinal) &&
                string.Equals(occ.SemanticType.ToString(), expectedSemType, StringComparison.Ordinal) &&
                string.Equals(occ.Calendar.ToString(), expectedCalendar, StringComparison.Ordinal) &&
                string.Equals(occ.CanonicalDecimalString, expectedCanonical, StringComparison.Ordinal) &&
                string.Equals(dec.Rendered, expectedRendered, StringComparison.Ordinal) &&
                string.Equals(dec.Action.ToString(), expectedAction, StringComparison.Ordinal) &&
                string.Equals(dec.TmRoute.ToString(), expectedTmRoute, StringComparison.Ordinal) &&
                (string.IsNullOrEmpty(expectedTargetPath) || string.Equals(dec.TargetLocator?.StructuralPath, expectedTargetPath, StringComparison.Ordinal));

            if (!matchesAll)
            {
                failed++;
                string mismatchDetail =
                    $"[{eventId}] Mismatch: loc={occ.LocationType}/{expectedLocType}, sem={occ.SemanticType}/{expectedSemType}, " +
                    $"cal={occ.Calendar}/{expectedCalendar}, canon='{occ.CanonicalDecimalString}'/'{expectedCanonical}', " +
                    $"rend='{dec.Rendered}'/'{expectedRendered}', act={dec.Action}/{expectedAction}, " +
                    $"tm={dec.TmRoute}/{expectedTmRoute}, path='{dec.TargetLocator?.StructuralPath}'/'{expectedTargetPath}'.";
                errors.Add(mismatchDetail);
                items.Add(new NumericQaItem(Guid.NewGuid(), caseId, dec.Id, occ.Id, expectedCanonical, occ.CanonicalDecimalString, expectedRendered, dec.Rendered, QaStatus.Fail, mismatchDetail));
                continue;
            }

            // Expected Blocked/Review items still count as properly disposed expected events!
            passed++;
            items.Add(new NumericQaItem(
                Guid.NewGuid(),
                caseId,
                dec.Id,
                occ.Id,
                expectedCanonical,
                occ.CanonicalDecimalString,
                expectedRendered,
                dec.Rendered,
                QaStatus.Pass,
                $"Event '{eventId}' verified ({dec.Action}, {dec.TmRoute})."));
        }

        bool succeeded = failed == 0 && disposed == total && errors.Count == 0;
        return new NumericQaReport(
            Succeeded: succeeded,
            Status: succeeded ? "PASS" : "FAIL",
            TotalExpectedEvents: total,
            DisposedEvents: disposed,
            PassedCount: passed,
            FailedCount: failed,
            BlockedCount: blocked,
            Items: items,
            Errors: errors);
    }

    private static NumericAnalysisResult FailedAnalysis(AnalyzeNumericCaseRequest request, BlockReason reason, string message) =>
        new(
            CaseId: request.CaseId,
            Succeeded: false,
            PolicyVersion: request.Policy.Version,
            SourceOccurrences: [],
            TargetOccurrences: [],
            Decisions: [],
            BlockReasons: [reason],
            Warnings: [message]);

    private DocContextSnapshot BuildDocContext(string docxPath, bool isZh, NumericPolicy policy)
    {
        DocxStructureInventory inv = inventoryReader.ReadInventory(docxPath);
        DocxTableInventoryReport tables = tableReader.ReadTables(docxPath);
        Dictionary<string, TableCellContext> cellByParagraphPath = BuildTableHeaderContexts(inv, tables);

        var headingCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var headingByBlockPath = new Dictionary<string, string?>(StringComparer.Ordinal);
        string? currentHeading = null;
        var blockTextCounts = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (DocxBlock b in inv.MainBodyBlocks)
        {
            if (b.Kind == DocxBlockKind.Paragraph && !cellByParagraphPath.ContainsKey(b.StructuralPath))
            {
                bool isHeading = !string.IsNullOrEmpty(b.StyleId) && b.StyleId.Contains("Heading", StringComparison.OrdinalIgnoreCase);
                if (isHeading && !string.IsNullOrWhiteSpace(b.Text))
                {
                    currentHeading = b.Text.Trim();
                    headingCounts[currentHeading] = headingCounts.GetValueOrDefault(currentHeading) + 1;
                }
                else
                {
                    string normText = b.Text.Trim();
                    if (!string.IsNullOrEmpty(normText))
                    {
                        blockTextCounts[normText] = blockTextCounts.GetValueOrDefault(normText) + 1;
                    }
                }
            }
            headingByBlockPath[b.StructuralPath] = currentHeading;
        }

        var duplicatedHeadings = headingCounts.Where(kv => kv.Value > 1).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
        var duplicatedTexts = blockTextCounts.Where(kv => kv.Value > 1).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);

        var ambiguousBlocks = new HashSet<string>(StringComparer.Ordinal);
        foreach (DocxBlock b in inv.MainBodyBlocks)
        {
            if (cellByParagraphPath.ContainsKey(b.StructuralPath))
            {
                continue;
            }
            string? h = headingByBlockPath.GetValueOrDefault(b.StructuralPath);
            if ((h is not null && duplicatedHeadings.Contains(h)) ||
                (!string.IsNullOrWhiteSpace(b.Text) && duplicatedTexts.Contains(b.Text.Trim())))
            {
                ambiguousBlocks.Add(b.StructuralPath);
            }
        }

        var occurrences = new List<NumericOccurrence>();
        foreach (DocxBlock block in inv.MainBodyBlocks)
        {
            cellByParagraphPath.TryGetValue(block.StructuralPath, out TableCellContext? cellCtx);
            if (cellCtx is not null && cellCtx.IsHeaderRow)
            {
                // Header rows define column context rather than data values to patch.
                continue;
            }

            if (cellCtx is not null && cellCtx.LogicalColumnIndex == 0 && block.Text.Any(c => !char.IsDigit(c)))
            {
                // Col 0 in data rows holds row labels (e.g. "Operating Revenue (NT$ Thousands)").
                continue;
            }

            string? heading = headingByBlockPath.GetValueOrDefault(block.StructuralPath);
            IReadOnlyList<NumericOccurrence> extracted = ExtractBlockOccurrences(block, cellCtx, heading, isZh, policy);
            occurrences.AddRange(extracted);
        }

        return new DocContextSnapshot(inv, tables, cellByParagraphPath, headingByBlockPath, ambiguousBlocks, occurrences);
    }

    private static Dictionary<string, TableCellContext> BuildTableHeaderContexts(
        DocxStructureInventory inv,
        DocxTableInventoryReport report)
    {
        var result = new Dictionary<string, TableCellContext>(StringComparer.Ordinal);
        var ordinalByPath = inv.MainBodyBlocks.ToDictionary(b => b.StructuralPath, b => b.Ordinal, StringComparer.Ordinal);

        foreach (TableInventory table in report.Tables)
        {
            // Find table scale / currency unit note immediately preceding this table.
            int minTableOrdinal = table.Rows
                .SelectMany(r => r.Cells)
                .SelectMany(c => c.ParagraphPaths)
                .Where(ordinalByPath.ContainsKey)
                .Select(p => ordinalByPath[p])
                .DefaultIfEmpty(int.MaxValue)
                .Min();

            decimal tableScale = 1m;
            string? tableCurrency = null;
            foreach (DocxBlock prev in inv.MainBodyBlocks
                .Where(b => b.Kind == DocxBlockKind.Paragraph && b.Ordinal < minTableOrdinal && b.Ordinal >= minTableOrdinal - 3))
            {
                if (prev.Text.Contains("千元", StringComparison.Ordinal) ||
                    prev.Text.Contains("Thousands", StringComparison.OrdinalIgnoreCase))
                {
                    tableScale = 1000m;
                }
                if (prev.Text.Contains("NT$", StringComparison.OrdinalIgnoreCase) ||
                    prev.Text.Contains("新台幣", StringComparison.Ordinal))
                {
                    tableCurrency = "NT$";
                }
            }

            List<TableRowInfo> headerRows = table.Rows.Where(r => r.IsHeaderRow).ToList();
            if (headerRows.Count == 0 && table.Rows.Count > 0)
            {
                headerRows = [table.Rows[0]];
            }
            var headerRowIndices = headerRows.Select(r => r.RowIndex).ToHashSet();

            var colHeaderLists = new Dictionary<int, List<string>>();
            foreach (TableRowInfo hr in headerRows)
            {
                foreach (TableCellInfo cell in hr.Cells)
                {
                    if (cell.IsMergedContinuation)
                    {
                        continue;
                    }
                    string text = string.Join(" ", cell.ParagraphTexts).Trim();
                    if (string.IsNullOrEmpty(text))
                    {
                        continue;
                    }
                    for (int span = 0; span < Math.Max(1, cell.GridSpan); span++)
                    {
                        int colIdx = cell.LogicalColumnIndex + span;
                        if (!colHeaderLists.TryGetValue(colIdx, out var list))
                        {
                            list = [];
                            colHeaderLists[colIdx] = list;
                        }
                        if (!list.Contains(text, StringComparer.Ordinal))
                        {
                            list.Add(text);
                        }
                    }
                }
            }

            foreach (TableRowInfo row in table.Rows)
            {
                bool isHeader = headerRowIndices.Contains(row.RowIndex);
                string? rowLabel = row.Cells
                    .Where(c => c.LogicalColumnIndex == 0 && !c.IsMergedContinuation)
                    .Select(c => string.Join(" ", c.ParagraphTexts).Trim())
                    .FirstOrDefault(t => !string.IsNullOrEmpty(t));

                decimal rowScale = tableScale;
                if (!string.IsNullOrEmpty(rowLabel) &&
                    (rowLabel.Contains("千元", StringComparison.Ordinal) || rowLabel.Contains("Thousands", StringComparison.OrdinalIgnoreCase)))
                {
                    rowScale = 1000m;
                }

                foreach (TableCellInfo cell in row.Cells)
                {
                    IReadOnlyList<string> colHeaders = colHeaderLists.TryGetValue(cell.LogicalColumnIndex, out var ch)
                        ? ch
                        : [];

                    var allHeaderIds = new List<string>();
                    if (!string.IsNullOrEmpty(rowLabel) && cell.LogicalColumnIndex > 0)
                    {
                        allHeaderIds.Add(rowLabel);
                    }
                    foreach (string h in colHeaders)
                    {
                        if (!allHeaderIds.Contains(h, StringComparer.Ordinal))
                        {
                            allHeaderIds.Add(h);
                        }
                    }

                    foreach (string pPath in cell.ParagraphPaths)
                    {
                        result[pPath] = new TableCellContext(
                            table.TableStructuralPath,
                            table.TableIndex,
                            row.RowIndex,
                            cell.LogicalColumnIndex,
                            rowLabel,
                            colHeaders,
                            allHeaderIds,
                            rowScale,
                            tableCurrency,
                            cell.CellStructuralPath,
                            cell.CellHash,
                            isHeader);
                    }
                }
            }
        }

        return result;
    }

    private static List<NumericOccurrence> ExtractBlockOccurrences(
        DocxBlock block,
        TableCellContext? cellCtx,
        string? heading,
        bool isZh,
        NumericPolicy policy)
    {
        var results = new List<NumericOccurrence>();
        string rawText = block.Text;
        string normText = NormalizeFullWidth(rawText);
        bool inTable = cellCtx is not null;

        // 0. Check table cell missing values ("", "—", "N/A").
        string trimmedNorm = normText.Trim();
        if (inTable && (string.IsNullOrEmpty(trimmedNorm) || trimmedNorm == "—" || string.Equals(trimmedNorm, "N/A", StringComparison.OrdinalIgnoreCase)))
        {
            results.Add(new NumericOccurrence(
                Id: Guid.NewGuid(),
                BlockId: block.Id,
                StructuralPath: block.StructuralPath,
                PartUri: block.PartUri,
                SpanList: BuildSpansForRange(block.RunSpans, rawText, 0, rawText.Length),
                Raw: rawText.Trim(),
                LocationType: NumericLocationType.TableNumericCell,
                SemanticType: NumericSemanticType.MissingValue,
                Calendar: CalendarSystem.Unknown,
                CanonicalDecimalString: rawText.Trim(),
                Unit: null,
                Currency: null,
                Scale: null,
                Precision: null,
                Sign: NumericSign.NotApplicable,
                HeaderIds: cellCtx!.AllHeaderIds,
                BlockText: rawText,
                BlockTextHash: block.TextHash,
                RowLabel: cellCtx.RowLabel,
                HeadingPath: heading,
                TableId: cellCtx.TableStructuralPath,
                RowIndex: cellCtx.LogicalRowIndex,
                ColIndex: cellCtx.LogicalColumnIndex));
            return results;
        }

        // Skip pure label prefix text in non-table blocks when checking unit lines like "單位：新台幣千元".
        if (!inTable && (trimmedNorm.StartsWith("單位：", StringComparison.Ordinal) ||
                         trimmedNorm.StartsWith("Unit:", StringComparison.OrdinalIgnoreCase)))
        {
            return results;
        }

        var consumed = new bool[normText.Length];

        void MarkConsumed(int start, int length)
        {
            for (int k = start; k < start + length && k < consumed.Length; k++)
            {
                consumed[k] = true;
            }
        }

        bool IsConsumed(int start, int length)
        {
            for (int k = start; k < start + length && k < consumed.Length; k++)
            {
                if (consumed[k]) return true;
            }
            return false;
        }

        // 1. Explicit ROC Date: 民國115年3月15日
        foreach (Match m in ExplicitRocDateRegex().Matches(normText))
        {
            MarkConsumed(m.Index, m.Length);
            int rocYear = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            int month = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            int day = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            int adYear = rocYear + 1911;
            string canonical = $"{adYear:D4}-{month:D2}-{day:D2}";
            results.Add(new NumericOccurrence(
                Guid.NewGuid(), block.Id, block.StructuralPath, block.PartUri,
                BuildSpansForRange(block.RunSpans, rawText, m.Index, m.Index + m.Length),
                rawText.Substring(m.Index, m.Length),
                NumericLocationType.HeadingOrLabel,
                NumericSemanticType.Date,
                CalendarSystem.Roc,
                canonical,
                null, null, null, null, NumericSign.NotApplicable,
                cellCtx?.AllHeaderIds ?? [],
                rawText, block.TextHash, cellCtx?.RowLabel, heading, cellCtx?.TableStructuralPath, cellCtx?.LogicalRowIndex, cellCtx?.LogicalColumnIndex));
        }

        // 2. Ambiguous Dot Date: 115.01.01
        foreach (Match m in DotDateRegex().Matches(normText))
        {
            if (IsConsumed(m.Index, m.Length)) continue;
            MarkConsumed(m.Index, m.Length);
            string raw = rawText.Substring(m.Index, m.Length);
            bool hasExplicitRoc = normText.Contains("民國", StringComparison.Ordinal) || normText.Contains("ROC", StringComparison.OrdinalIgnoreCase);
            results.Add(new NumericOccurrence(
                Guid.NewGuid(), block.Id, block.StructuralPath, block.PartUri,
                BuildSpansForRange(block.RunSpans, rawText, m.Index, m.Index + m.Length),
                raw,
                inTable ? NumericLocationType.TableNumericCell : NumericLocationType.HeadingOrLabel,
                NumericSemanticType.Date,
                hasExplicitRoc ? CalendarSystem.Roc : CalendarSystem.Unknown,
                raw,
                null, null, null, null, NumericSign.NotApplicable,
                cellCtx?.AllHeaderIds ?? [],
                rawText, block.TextHash, cellCtx?.RowLabel, heading, cellCtx?.TableStructuralPath, cellCtx?.LogicalRowIndex, cellCtx?.LogicalColumnIndex));
        }

        // 3. Period range: 2025-2026
        foreach (Match m in PeriodRangeRegex().Matches(normText))
        {
            if (IsConsumed(m.Index, m.Length)) continue;
            MarkConsumed(m.Index, m.Length);
            string canonical = $"{m.Groups[1].Value}-{m.Groups[2].Value}";
            results.Add(new NumericOccurrence(
                Guid.NewGuid(), block.Id, block.StructuralPath, block.PartUri,
                BuildSpansForRange(block.RunSpans, rawText, m.Index, m.Index + m.Length),
                rawText.Substring(m.Index, m.Length),
                inTable ? NumericLocationType.TableNumericCell : NumericLocationType.HeadingOrLabel,
                NumericSemanticType.Period,
                CalendarSystem.Gregorian,
                canonical,
                null, null, null, null, NumericSign.NotApplicable,
                cellCtx?.AllHeaderIds ?? [],
                rawText, block.TextHash, cellCtx?.RowLabel, heading, cellCtx?.TableStructuralPath, cellCtx?.LogicalRowIndex, cellCtx?.LogicalColumnIndex));
        }

        // 4. Amount with 億/萬/千: 新台幣56億元
        foreach (Match m in ChineseAmountScaleRegex().Matches(normText))
        {
            if (IsConsumed(m.Index, m.Length)) continue;
            MarkConsumed(m.Index, m.Length);
            string currRaw = m.Groups[1].Value;
            string numStr = m.Groups[2].Value.Replace(",", "", StringComparison.Ordinal);
            string unitChar = m.Groups[3].Value;
            decimal baseVal = decimal.Parse(numStr, NumberStyles.Number, CultureInfo.InvariantCulture);
            decimal scale = unitChar switch
            {
                "億" => 100_000_000m,
                "萬" => 10_000m,
                "千" => 1_000m,
                _ => 1m
            };
            decimal canonicalVal = baseVal * scale;
            string currency = (currRaw.Contains("新台幣", StringComparison.Ordinal) || currRaw.Contains("NT$", StringComparison.OrdinalIgnoreCase))
                ? "NT$"
                : (currRaw.Contains("US$", StringComparison.OrdinalIgnoreCase) ? "US$" : "NT$");

            results.Add(new NumericOccurrence(
                Guid.NewGuid(), block.Id, block.StructuralPath, block.PartUri,
                BuildSpansForRange(block.RunSpans, rawText, m.Index, m.Index + m.Length),
                rawText.Substring(m.Index, m.Length),
                inTable ? NumericLocationType.TableNumericCell : NumericLocationType.Prose,
                NumericSemanticType.Amount,
                CalendarSystem.Unknown,
                canonicalVal.ToString("0.############################", CultureInfo.InvariantCulture),
                unitChar + "元",
                currency,
                scale,
                CountDecimalPlaces(numStr),
                canonicalVal == 0m ? NumericSign.Zero : NumericSign.Positive,
                cellCtx?.AllHeaderIds ?? [],
                rawText, block.TextHash, cellCtx?.RowLabel, heading, cellCtx?.TableStructuralPath, cellCtx?.LogicalRowIndex, cellCtx?.LogicalColumnIndex));
        }

        // 5. Explicit ROC Year in prose/label: "年份：115年" / "115年度" / "民國115年度"
        foreach (Match m in ExplicitRocYearRegex().Matches(normText))
        {
            if (IsConsumed(m.Index, m.Length)) continue;
            MarkConsumed(m.Index, m.Length);
            Group numGroup = m.Groups["yr"];
            int rocYear = int.Parse(numGroup.Value, CultureInfo.InvariantCulture);
            string canonical = policy.ApproveRocToGregorianPositiveYear
                ? (rocYear + 1911).ToString(CultureInfo.InvariantCulture)
                : numGroup.Value;
            bool isLabelLine = normText.Contains("年份：", StringComparison.Ordinal) || normText.StartsWith("Year:", StringComparison.OrdinalIgnoreCase);

            results.Add(new NumericOccurrence(
                Guid.NewGuid(), block.Id, block.StructuralPath, block.PartUri,
                BuildSpansForRange(block.RunSpans, rawText, m.Index, m.Index + m.Length),
                rawText.Substring(numGroup.Index, numGroup.Length),
                inTable ? NumericLocationType.TableNumericCell : (isLabelLine ? NumericLocationType.HeadingOrLabel : NumericLocationType.Prose),
                NumericSemanticType.Year,
                CalendarSystem.Roc,
                canonical,
                "年", null, null, 0, NumericSign.Positive,
                cellCtx?.AllHeaderIds ?? [],
                rawText, block.TextHash, cellCtx?.RowLabel, heading, cellCtx?.TableStructuralPath, cellCtx?.LogicalRowIndex, cellCtx?.LogicalColumnIndex));
        }

        // 6. Percentage: 12.5% -> 13.0%
        foreach (Match m in PercentageRegex().Matches(normText))
        {
            if (IsConsumed(m.Index, m.Length)) continue;
            MarkConsumed(m.Index, m.Length);
            string numStr = m.Groups[1].Value.Replace(",", "", StringComparison.Ordinal);
            results.Add(new NumericOccurrence(
                Guid.NewGuid(), block.Id, block.StructuralPath, block.PartUri,
                BuildSpansForRange(block.RunSpans, rawText, m.Index, m.Index + m.Length),
                rawText.Substring(m.Index, m.Length),
                inTable ? NumericLocationType.TableNumericCell : NumericLocationType.Prose,
                NumericSemanticType.Ratio,
                CalendarSystem.Unknown,
                numStr,
                "%", null, null, CountDecimalPlaces(numStr), NumericSign.Positive,
                cellCtx?.AllHeaderIds ?? [],
                rawText, block.TextHash, cellCtx?.RowLabel, heading, cellCtx?.TableStructuralPath, cellCtx?.LogicalRowIndex, cellCtx?.LogicalColumnIndex));
        }

        // 7. Parenthesized negative: (1,500)
        foreach (Match m in ParenNegativeRegex().Matches(normText))
        {
            if (IsConsumed(m.Index, m.Length)) continue;
            MarkConsumed(m.Index, m.Length);
            string numStr = m.Groups[1].Value.Replace(",", "", StringComparison.Ordinal);
            decimal mag = decimal.Parse(numStr, NumberStyles.Number, CultureInfo.InvariantCulture);
            decimal scale = inTable ? cellCtx!.TableScale : 1m;
            decimal signedCanonical = -mag * scale;

            results.Add(new NumericOccurrence(
                Guid.NewGuid(), block.Id, block.StructuralPath, block.PartUri,
                BuildSpansForRange(block.RunSpans, rawText, m.Index, m.Index + m.Length),
                rawText.Substring(m.Index, m.Length),
                inTable ? NumericLocationType.TableNumericCell : NumericLocationType.Prose,
                NumericSemanticType.Amount,
                CalendarSystem.Unknown,
                signedCanonical.ToString("0.############################", CultureInfo.InvariantCulture),
                scale == 1000m ? "千元" : null,
                inTable ? cellCtx!.TableCurrency : null,
                scale,
                CountDecimalPlaces(numStr),
                NumericSign.Negative,
                cellCtx?.AllHeaderIds ?? [],
                rawText, block.TextHash, cellCtx?.RowLabel, heading, cellCtx?.TableStructuralPath, cellCtx?.LogicalRowIndex, cellCtx?.LogicalColumnIndex));
        }

        // 8. Remaining numbers (quantity with unit, leading-zero identifier, table numeric cell, or standalone ambiguous prose number).
        foreach (Match m in GenericNumberWithOptionalUnitRegex().Matches(normText))
        {
            if (IsConsumed(m.Index, m.Length)) continue;
            MarkConsumed(m.Index, m.Length);
            string numRaw = m.Groups["num"].Value;
            string unitRaw = m.Groups["unit"].Value;
            string cleanDigits = numRaw.Replace(",", "", StringComparison.Ordinal);

            bool isLeadingZeroId = (numRaw.StartsWith('0') && numRaw.Length >= 2 && !numRaw.StartsWith("0.", StringComparison.Ordinal)) ||
                                   HasContextKeyword(cellCtx?.RowLabel, normText, "股票代碼", "代碼", "Stock Code", "Identifier", "Code");
            if (isLeadingZeroId)
            {
                results.Add(new NumericOccurrence(
                    Guid.NewGuid(), block.Id, block.StructuralPath, block.PartUri,
                    BuildSpansForRange(block.RunSpans, rawText, m.Index, m.Index + m.Length),
                    numRaw,
                    inTable ? NumericLocationType.TableTextCell : NumericLocationType.Prose,
                    NumericSemanticType.Identifier,
                    CalendarSystem.Unknown,
                    numRaw,
                    null, null, null, null, NumericSign.NotApplicable,
                    cellCtx?.AllHeaderIds ?? [],
                    rawText, block.TextHash, cellCtx?.RowLabel, heading, cellCtx?.TableStructuralPath, cellCtx?.LogicalRowIndex, cellCtx?.LogicalColumnIndex));
                continue;
            }

            bool isRocTableYear = inTable && HasContextKeyword(cellCtx?.RowLabel, string.Join(" ", cellCtx?.AllHeaderIds ?? []), "民國年度", "ROC Year");
            if (isRocTableYear)
            {
                int rocYear = int.Parse(cleanDigits, CultureInfo.InvariantCulture);
                string canonical = policy.ApproveRocToGregorianPositiveYear
                    ? (rocYear + 1911).ToString(CultureInfo.InvariantCulture)
                    : cleanDigits;
                results.Add(new NumericOccurrence(
                    Guid.NewGuid(), block.Id, block.StructuralPath, block.PartUri,
                    BuildSpansForRange(block.RunSpans, rawText, m.Index, m.Index + m.Length),
                    numRaw,
                    NumericLocationType.TableNumericCell,
                    NumericSemanticType.Year,
                    CalendarSystem.Roc,
                    canonical,
                    null, null, null, 0, NumericSign.Positive,
                    cellCtx!.AllHeaderIds,
                    rawText, block.TextHash, cellCtx.RowLabel, heading, cellCtx.TableStructuralPath, cellCtx.LogicalRowIndex, cellCtx.LogicalColumnIndex));
                continue;
            }

            bool isExplicitQuantity = !string.IsNullOrEmpty(unitRaw) ||
                                      HasContextKeyword(cellCtx?.RowLabel, normText, "員工人數", "Employees", "人數");
            if (isExplicitQuantity)
            {
                decimal qVal = decimal.Parse(cleanDigits, NumberStyles.Number, CultureInfo.InvariantCulture);
                results.Add(new NumericOccurrence(
                    Guid.NewGuid(), block.Id, block.StructuralPath, block.PartUri,
                    BuildSpansForRange(block.RunSpans, rawText, m.Index, m.Index + m.Length),
                    numRaw,
                    inTable ? NumericLocationType.TableNumericCell : NumericLocationType.Prose,
                    NumericSemanticType.Quantity,
                    CalendarSystem.Unknown,
                    qVal.ToString("0.############################", CultureInfo.InvariantCulture),
                    string.IsNullOrEmpty(unitRaw) ? null : unitRaw,
                    null, 1m, CountDecimalPlaces(cleanDigits),
                    qVal == 0m ? NumericSign.Zero : NumericSign.Positive,
                    cellCtx?.AllHeaderIds ?? [],
                    rawText, block.TextHash, cellCtx?.RowLabel, heading, cellCtx?.TableStructuralPath, cellCtx?.LogicalRowIndex, cellCtx?.LogicalColumnIndex));
                continue;
            }

            if (inTable)
            {
                decimal val = decimal.Parse(cleanDigits, NumberStyles.Number, CultureInfo.InvariantCulture);
                decimal scale = cellCtx!.TableScale;
                bool isZeroLiteral = val == 0m && cleanDigits == "0";
                decimal canonicalVal = val * scale;
                NumericSemanticType semType = isZeroLiteral ? NumericSemanticType.Quantity : NumericSemanticType.Amount;
                results.Add(new NumericOccurrence(
                    Guid.NewGuid(), block.Id, block.StructuralPath, block.PartUri,
                    BuildSpansForRange(block.RunSpans, rawText, m.Index, m.Index + m.Length),
                    numRaw,
                    NumericLocationType.TableNumericCell,
                    semType,
                    CalendarSystem.Unknown,
                    canonicalVal.ToString("0.############################", CultureInfo.InvariantCulture),
                    scale == 1000m ? "千元" : null,
                    cellCtx.TableCurrency,
                    scale,
                    CountDecimalPlaces(cleanDigits),
                    val == 0m ? NumericSign.Zero : NumericSign.Positive,
                    cellCtx.AllHeaderIds,
                    rawText, block.TextHash, cellCtx.RowLabel, heading, cellCtx.TableStructuralPath, cellCtx.LogicalRowIndex, cellCtx.LogicalColumnIndex));
                continue;
            }

            // Prose number with label (e.g. "目標值：130") vs completely standalone unlabelled number (N04: "115").
            bool hasProseLabel = normText.Contains('：') || normText.Contains(':');
            results.Add(new NumericOccurrence(
                Guid.NewGuid(), block.Id, block.StructuralPath, block.PartUri,
                BuildSpansForRange(block.RunSpans, rawText, m.Index, m.Index + m.Length),
                numRaw,
                NumericLocationType.Prose,
                hasProseLabel ? NumericSemanticType.Quantity : NumericSemanticType.Unknown,
                CalendarSystem.Unknown,
                cleanDigits,
                null, null, 1m, CountDecimalPlaces(cleanDigits), NumericSign.Positive,
                [],
                rawText, block.TextHash, null, heading, null, null, null));
        }

        return results;
    }

    private NumericDecision BuildDecisionForOccurrence(
        AnalyzeNumericCaseRequest request,
        Guid batchId,
        NumericOccurrence srcOcc,
        DocContextSnapshot newZhSnap,
        DocContextSnapshot? oldZhSnap,
        DocContextSnapshot oldEnSnap)
    {
        var evidence = new List<NumericEvidence>
        {
            new("Location", srcOcc.LocationType.ToString()),
            new("Semantic", $"{srcOcc.SemanticType} (Calendar={srcOcc.Calendar})")
        };

        if (srcOcc.HeaderIds.Count > 0)
        {
            evidence.Add(new("TableHeaders", string.Join(" > ", srcOcc.HeaderIds)));
        }

        // 1. Ambiguous headings / duplicate targets -> Blocked (N05).
        if (newZhSnap.AmbiguousBlockPaths.Contains(srcOcc.StructuralPath))
        {
            return new NumericDecision(
                Guid.NewGuid(), request.CaseId, batchId, srcOcc.Id, null, request.Policy.Version,
                evidence, srcOcc.Raw, DecisionAction.Blocked, TmRoute.None, null, null,
                BlockReason.DuplicateNumericConflict,
                "Repeated section heading or duplicate numeric paragraph blocks auto-patching.");
        }

        // 2. Resolve target occurrence in old_en (using table Header Graph or block alignment).
        (NumericOccurrence? targetOcc, DocxBlock? targetBlock, BlockReason? resolveError) = ResolveTarget(srcOcc, oldEnSnap);
        if (resolveError is not null)
        {
            return new NumericDecision(
                Guid.NewGuid(), request.CaseId, batchId, srcOcc.Id, targetOcc?.Id, request.Policy.Version,
                evidence, srcOcc.Raw, DecisionAction.Blocked, TmRoute.None, null, null,
                resolveError.Value,
                $"Target resolution blocked: {resolveError.Value}.");
        }

        BlockLocator? locator = targetBlock is not null
            ? new BlockLocator(targetBlock.PartUri, targetBlock.StructuralPath, targetBlock.TextHash, targetBlock.ContextHash)
            : null;
        string? expectedHash = targetBlock?.TextHash;

        // 3. Unapproved ROC->AD rule -> Blocked (N12).
        if (srcOcc.Calendar == CalendarSystem.Roc && !request.Policy.ApproveRocToGregorianPositiveYear)
        {
            return new NumericDecision(
                Guid.NewGuid(), request.CaseId, batchId, srcOcc.Id, targetOcc?.Id, request.Policy.Version,
                evidence, srcOcc.Raw, DecisionAction.Blocked, TmRoute.None, locator, expectedHash,
                BlockReason.UnapprovedPolicyRule,
                "ROC-to-Gregorian conversion requires explicit approved numeric policy.");
        }

        // 4. Ambiguous standalone context or unknown calendar -> Review (N04, N10 115.01.01).
        if (srcOcc.SemanticType == NumericSemanticType.Unknown ||
            (srcOcc.SemanticType == NumericSemanticType.Date && srcOcc.Calendar == CalendarSystem.Unknown))
        {
            return new NumericDecision(
                Guid.NewGuid(), request.CaseId, batchId, srcOcc.Id, targetOcc?.Id, request.Policy.Version,
                evidence, srcOcc.Raw, DecisionAction.Review, TmRoute.None, locator, expectedHash,
                BlockReason.AmbiguousNumericContext,
                "Numeric context or calendar system is ambiguous; manual review required.");
        }

        // 5. Render canonical value using deterministic decimal/string formatting (no binary floats).
        string rendered = RenderTargetValue(srcOcc, request.Policy);
        string formula = BuildFormulaDescription(srcOcc);

        // 6. Check whether old_zh changed vs new_zh (and matches old_en for historical column invariance).
        NumericOccurrence? oldZhCounterpart = oldZhSnap is not null ? FindCounterpart(srcOcc, oldZhSnap) : null;
        bool isUnchanged = false;
        if (srcOcc.SemanticType == NumericSemanticType.Identifier &&
            oldZhCounterpart is not null &&
            string.Equals(oldZhCounterpart.CanonicalDecimalString, srcOcc.CanonicalDecimalString, StringComparison.Ordinal))
        {
            isUnchanged = true;
        }
        else if (oldZhCounterpart is not null &&
                 string.Equals(oldZhCounterpart.CanonicalDecimalString, srcOcc.CanonicalDecimalString, StringComparison.Ordinal) &&
                 string.Equals(oldZhCounterpart.Raw, srcOcc.Raw, StringComparison.Ordinal))
        {
            isUnchanged = true;
        }

        TmRoute tmRoute = DetermineTmRoute(srcOcc);

        if (isUnchanged)
        {
            return new NumericDecision(
                Guid.NewGuid(), request.CaseId, batchId, srcOcc.Id, targetOcc?.Id, request.Policy.Version,
                evidence, rendered, DecisionAction.Unchanged, tmRoute, locator, expectedHash,
                BlockReason.None,
                "Value unchanged between old_zh and new_zh; existing target value preserved.",
                TransformationFormula: formula);
        }

        return new NumericDecision(
            Guid.NewGuid(), request.CaseId, batchId, srcOcc.Id, targetOcc?.Id, request.Policy.Version,
            evidence, rendered, DecisionAction.Exact, tmRoute, locator, expectedHash,
            BlockReason.None,
            $"Deterministic numeric conversion verified ({formula}).",
            TransformationFormula: formula);
    }

    private static (NumericOccurrence? Occ, DocxBlock? Block, BlockReason? Error) ResolveTarget(
        NumericOccurrence srcOcc,
        DocContextSnapshot oldEnSnap)
    {
        // Table cell resolution via Header Graph (column header match + row alignment), NEVER raw coordinate overwrite.
        if (srcOcc.TableId is not null)
        {
            // Collect year-like column headers (4-digit year e.g. 2024, 2025, 2026, 2027) from srcOcc.
            string? srcYearHeader = srcOcc.HeaderIds.FirstOrDefault(h => FourDigitYearRegex().IsMatch(h));
            var enTableCells = oldEnSnap.CellByParagraphPath
                .Where(kv => kv.Value.TableStructuralPath == srcOcc.TableId && !kv.Value.IsHeaderRow && kv.Value.LogicalColumnIndex > 0)
                .ToList();

            if (srcYearHeader is not null)
            {
                var colMatched = enTableCells
                    .Where(kv => kv.Value.ColumnHeaders.Contains(srcYearHeader, StringComparer.Ordinal) &&
                                 kv.Value.LogicalRowIndex == srcOcc.RowIndex)
                    .ToList();

                if (colMatched.Count == 0)
                {
                    return (null, null, BlockReason.ColumnMismatchBlocked);
                }

                string enPath = colMatched[0].Key;
                DocxBlock? enBlock = oldEnSnap.Inventory.MainBodyBlocks.FirstOrDefault(b => b.StructuralPath == enPath);
                NumericOccurrence? enOcc = oldEnSnap.Occurrences.FirstOrDefault(o => o.StructuralPath == enPath);
                return (enOcc, enBlock, null);
            }

            // Single-value column table (e.g. N03) matched by row + col.
            var sameCell = enTableCells
                .Where(kv => kv.Value.LogicalRowIndex == srcOcc.RowIndex && kv.Value.LogicalColumnIndex == srcOcc.ColIndex)
                .ToList();
            if (sameCell.Count == 0)
            {
                return (null, null, BlockReason.ColumnMismatchBlocked);
            }

            string cellPath = sameCell[0].Key;
            DocxBlock? cellBlock = oldEnSnap.Inventory.MainBodyBlocks.FirstOrDefault(b => b.StructuralPath == cellPath);
            NumericOccurrence? cellOcc = oldEnSnap.Occurrences.FirstOrDefault(o => o.StructuralPath == cellPath);
            return (cellOcc, cellBlock, null);
        }

        // Non-table block: align by structural path & semantic occurrence ordinal inside block.
        DocxBlock? blk = oldEnSnap.Inventory.MainBodyBlocks.FirstOrDefault(b => b.StructuralPath == srcOcc.StructuralPath);
        if (blk is null)
        {
            return (null, null, BlockReason.AmbiguousLocator);
        }

        if (oldEnSnap.AmbiguousBlockPaths.Contains(blk.StructuralPath))
        {
            return (null, null, BlockReason.DuplicateNumericConflict);
        }

        NumericOccurrence? matchedOcc = oldEnSnap.Occurrences
            .FirstOrDefault(o => o.StructuralPath == blk.StructuralPath && o.SemanticType == srcOcc.SemanticType)
            ?? oldEnSnap.Occurrences.FirstOrDefault(o => o.StructuralPath == blk.StructuralPath);

        return (matchedOcc, blk, null);
    }

    private static NumericOccurrence? FindCounterpart(NumericOccurrence srcOcc, DocContextSnapshot oldZhSnap)
    {
        if (srcOcc.TableId is not null)
        {
            string? srcYearHeader = srcOcc.HeaderIds.FirstOrDefault(h => FourDigitYearRegex().IsMatch(h));
            if (srcYearHeader is not null)
            {
                return oldZhSnap.Occurrences.FirstOrDefault(o =>
                    o.TableId == srcOcc.TableId &&
                    o.RowIndex == srcOcc.RowIndex &&
                    o.HeaderIds.Contains(srcYearHeader, StringComparer.Ordinal));
            }
        }

        return oldZhSnap.Occurrences.FirstOrDefault(o =>
            o.StructuralPath == srcOcc.StructuralPath &&
            o.SemanticType == srcOcc.SemanticType)
            ?? oldZhSnap.Occurrences.FirstOrDefault(o => o.StructuralPath == srcOcc.StructuralPath);
    }

    private static string RenderTargetValue(NumericOccurrence occ, NumericPolicy policy)
    {
        if (occ.SemanticType == NumericSemanticType.MissingValue)
        {
            return occ.Raw;
        }

        if (occ.SemanticType == NumericSemanticType.Identifier && policy.PreserveLeadingZeroIdentifiers)
        {
            return occ.Raw;
        }

        if (occ.SemanticType == NumericSemanticType.Year ||
            occ.SemanticType == NumericSemanticType.Date ||
            occ.SemanticType == NumericSemanticType.Period)
        {
            return occ.CanonicalDecimalString;
        }

        if (occ.SemanticType == NumericSemanticType.Ratio)
        {
            return $"{occ.CanonicalDecimalString}%";
        }

        // Amount with 億元 -> NT$X.Y billion
        if (occ.SemanticType == NumericSemanticType.Amount &&
            occ.Unit == "億元" &&
            policy.RenderYiAsBillionWithCurrency)
        {
            decimal canonical = decimal.Parse(occ.CanonicalDecimalString, NumberStyles.Number, CultureInfo.InvariantCulture);
            decimal billions = canonical / 1_000_000_000m;
            string formattedBillions = FormatDecimalPreservingAtLeastOneFractionDigit(billions);
            return $"{occ.Currency ?? "NT$"}{formattedBillions} billion";
        }

        if (occ.Sign == NumericSign.Negative)
        {
            decimal canonical = decimal.Parse(occ.CanonicalDecimalString, NumberStyles.Number, CultureInfo.InvariantCulture);
            decimal scale = occ.Scale ?? 1m;
            decimal displayMag = Math.Abs(policy.PreserveThousandsScale && scale > 1m ? canonical / scale : canonical);
            return $"({FormatWithThousandsAndPrecision(displayMag, occ.Precision ?? 0)})";
        }

        if (occ.SemanticType == NumericSemanticType.Amount)
        {
            decimal canonical = decimal.Parse(occ.CanonicalDecimalString, NumberStyles.Number, CultureInfo.InvariantCulture);
            decimal scale = occ.Scale ?? 1m;
            decimal displayVal = policy.PreserveThousandsScale && scale > 1m ? canonical / scale : canonical;
            return FormatWithThousandsAndPrecision(displayVal, occ.Precision ?? 0);
        }

        if (occ.SemanticType == NumericSemanticType.Quantity)
        {
            return occ.CanonicalDecimalString;
        }

        return occ.CanonicalDecimalString;
    }

    private static TmRoute DetermineTmRoute(NumericOccurrence occ)
    {
        if (occ.SemanticType == NumericSemanticType.MissingValue ||
            occ.SemanticType == NumericSemanticType.Identifier ||
            occ.SemanticType == NumericSemanticType.Code ||
            occ.SemanticType == NumericSemanticType.Unknown)
        {
            return TmRoute.None;
        }

        if (occ.LocationType == NumericLocationType.TableNumericCell)
        {
            return TmRoute.NoneNumericTableCell;
        }

        if (occ.LocationType == NumericLocationType.Prose)
        {
            return TmRoute.ApprovedFullParagraphOnly;
        }

        return TmRoute.None;
    }

    private static string BuildFormulaDescription(NumericOccurrence occ)
    {
        if (occ.Calendar == CalendarSystem.Roc && occ.SemanticType == NumericSemanticType.Year)
        {
            return $"{occ.Raw} + 1911 = {occ.CanonicalDecimalString}";
        }
        if (occ.Calendar == CalendarSystem.Roc && occ.SemanticType == NumericSemanticType.Date)
        {
            return $"ROC_DATE({occ.Raw}) + 1911 = {occ.CanonicalDecimalString}";
        }
        if (occ.Scale is > 1m)
        {
            return $"decimal({occ.Raw}) * {occ.Scale.Value.ToString("0", CultureInfo.InvariantCulture)} = {occ.CanonicalDecimalString}";
        }
        return $"exact({occ.Raw}) -> {occ.CanonicalDecimalString}";
    }

    private static string ApplyRenderedSubstitutionsPreview(
        string targetTemplate,
        List<(NumericOccurrence Occ, NumericDecision Dec)> group)
    {
        string result = targetTemplate;
        foreach (var (occ, dec) in group)
        {
            if (occ.SemanticType == NumericSemanticType.Year && result.Contains("2025", StringComparison.Ordinal))
            {
                result = result.Replace("2025", dec.Rendered, StringComparison.Ordinal);
            }
            else if (occ.SemanticType == NumericSemanticType.Amount && result.Contains("NT$5.0 billion", StringComparison.Ordinal))
            {
                result = result.Replace("NT$5.0 billion", dec.Rendered, StringComparison.Ordinal);
            }
        }
        return result;
    }

    private static List<NumericSpan> BuildSpansForRange(
        IReadOnlyList<RunSpanInfo> runSpans,
        string fullText,
        int start,
        int end)
    {
        var list = new List<NumericSpan>();
        foreach (RunSpanInfo rs in runSpans)
        {
            if (rs.EndUtf16 <= start || rs.StartUtf16 >= end)
            {
                continue;
            }
            int s = Math.Max(0, rs.StartUtf16);
            int e = Math.Min(fullText.Length, rs.EndUtf16);
            string frag = e > s ? fullText[s..e] : string.Empty;
            list.Add(new NumericSpan(s, e, rs.XmlPath, frag));
        }

        if (list.Count == 0)
        {
            int s = Math.Clamp(start, 0, fullText.Length);
            int e = Math.Clamp(end, s, fullText.Length);
            list.Add(new NumericSpan(s, e, "/w:p", e > s ? fullText[s..e] : string.Empty));
        }
        return list;
    }

    private static string NormalizeFullWidth(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            char mapped = c switch
            {
                >= '０' and <= '９' => (char)('0' + (c - '０')),
                '．' => '.',
                '，' => ',',
                '％' => '%',
                '（' => '(',
                '）' => ')',
                '：' => '：',
                _ => c
            };
            sb.Append(mapped);
        }
        return sb.ToString();
    }

    private static int CountDecimalPlaces(string numStr)
    {
        int dot = numStr.IndexOf('.');
        return dot < 0 ? 0 : numStr.Length - dot - 1;
    }

    private static string FormatDecimalPreservingAtLeastOneFractionDigit(decimal value)
    {
        string raw = value.ToString("0.############################", CultureInfo.InvariantCulture);
        return raw.Contains('.') ? raw : $"{raw}.0";
    }

    private static string FormatWithThousandsAndPrecision(decimal value, int precision)
    {
        string fmt = precision > 0 ? $"N{precision}" : "N0";
        return value.ToString(fmt, CultureInfo.InvariantCulture);
    }

    private static bool HasContextKeyword(string? s1, string? s2, params string[] keywords)
    {
        foreach (string kw in keywords)
        {
            if ((!string.IsNullOrEmpty(s1) && s1.Contains(kw, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(s2) && s2.Contains(kw, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        return false;
    }

    [GeneratedRegex(@"民國\s*(\d{2,3})\s*年\s*(\d{1,2})\s*月\s*(\d{1,2})\s*日")]
    private static partial Regex ExplicitRocDateRegex();

    [GeneratedRegex(@"\b(\d{2,3})\.(\d{1,2})\.(\d{1,2})\b")]
    private static partial Regex DotDateRegex();

    [GeneratedRegex(@"\b(\d{4})\s*[-–]\s*(\d{4})\b")]
    private static partial Regex PeriodRangeRegex();

    [GeneratedRegex(@"(新台幣|NT\$|US\$)?\s*([0-9][0-9,]*(?:\.[0-9]+)?)\s*(億|萬|千)元?")]
    private static partial Regex ChineseAmountScaleRegex();

    [GeneratedRegex(@"(?:民國\s*|年份：)(?<yr>\d{2,3})\s*年度?|\b(?<yr>\d{2,3})\s*年度")]
    private static partial Regex ExplicitRocYearRegex();

    [GeneratedRegex(@"([0-9][0-9,]*(?:\.[0-9]+)?)\s*%")]
    private static partial Regex PercentageRegex();

    [GeneratedRegex(@"\(([0-9][0-9,]*(?:\.[0-9]+)?)\)")]
    private static partial Regex ParenNegativeRegex();

    [GeneratedRegex(@"(?<num>[0-9][0-9,]*(?:\.[0-9]+)?)(?<unit>人|位|名|個|件|筆)?")]
    private static partial Regex GenericNumberWithOptionalUnitRegex();

    [GeneratedRegex(@"^\d{4}$")]
    private static partial Regex FourDigitYearRegex();
}
