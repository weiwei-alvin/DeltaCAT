using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DeltaCAT.Domain;

namespace DeltaCAT.Application;

public sealed record NaturalLanguageCellSeed(
    string TableStructuralPath,
    int LogicalRowIndex,
    int LogicalColumnIndex,
    string SourceZhText,
    string SuggestedEnText,
    double Confidence = 0.85,
    bool RequiresManualConfirmation = true);

public sealed record LoadNumericTableReviewRequest(
    Guid ProjectId,
    string CaseId,
    string? OldZhPath,
    string NewZhPath,
    string OldEnPath,
    NumericPolicy Policy,
    IReadOnlyList<NaturalLanguageCellSeed>? NaturalLanguageSeeds = null);

public sealed record NumericTableReviewActionOutcome(
    bool Succeeded,
    NumericTableReviewSession Session,
    NumericTableReviewItem? Item,
    AuditEventRecord? AuditEvent,
    string Message);

public sealed record ApplyNumericTableReviewRequest(
    NumericTableReviewSession Session,
    string OutputDocxPath,
    OutputMode Mode,
    string Actor,
    bool AllowPartialDraftWithoutResolvingAllBlockers = false,
    bool RouteVerifiedProseToTm = false);

public sealed record NumericTableApplyResult(
    bool Succeeded,
    NumericTableReviewSession UpdatedSession,
    TransactionalExportResult ExportResult,
    NumericTableQaReport? QaReport,
    IReadOnlyList<AuditEventRecord> AuditEvents,
    string Message);

public sealed partial class NumericTableReviewUseCase(
    IFileHasher hasher,
    IDocxInventoryReader inventoryReader,
    ITableInventoryReader tableReader,
    IRevisionProjector revisionProjector,
    NumericIntelligenceUseCase nieUseCase,
    TransactionalExportUseCase exportUseCase,
    ITmSink tmSink,
    ApplyPatchPlanUseCase? applyPatchUseCase = null)
{
    private sealed record IndexedTableCell(
        TableInventory Table,
        TableRowInfo Row,
        TableCellInfo Cell,
        string? RowLabel,
        IReadOnlyList<string> ColumnHeaders,
        string MergeSpanSummary,
        decimal TableScale,
        string? TableCurrency,
        int ParagraphIndex,
        string ParagraphPath);

    public NumericTableReviewSession LoadReviewSession(LoadNumericTableReviewRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Policy);

        string newZhFull = Path.GetFullPath(request.NewZhPath);
        string oldEnFull = Path.GetFullPath(request.OldEnPath);
        string? oldZhFull = string.IsNullOrWhiteSpace(request.OldZhPath) ? null : Path.GetFullPath(request.OldZhPath);

        string sourceSha = File.Exists(newZhFull) ? hasher.ComputeSha256(newZhFull) : string.Empty;
        string targetSha = File.Exists(oldEnFull) ? hasher.ComputeSha256(oldEnFull) : string.Empty;

        // Analyze strictly without writing to TM; TM routing is gated by approval + independent post-update QA.
        NumericAnalysisResult nieResult = nieUseCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
            request.CaseId,
            oldZhFull,
            newZhFull,
            oldEnFull,
            request.Policy,
            ApproveFullParagraphForTm: false));

        if (!File.Exists(newZhFull) || !File.Exists(oldEnFull))
        {
            var emptyTables = new DocxTableInventoryReport(string.Empty, string.Empty, []);
            return new NumericTableReviewSession(
                Guid.NewGuid(), request.ProjectId, request.CaseId, oldZhFull, newZhFull, oldEnFull,
                sourceSha, targetSha, request.Policy, nieResult, emptyTables, emptyTables,
                [], nieResult.BlockReasons, nieResult.Warnings);
        }

        DocxStructureInventory newZhInv = inventoryReader.ReadInventory(newZhFull);
        DocxStructureInventory oldEnInv = inventoryReader.ReadInventory(oldEnFull);
        DocxTableInventoryReport srcTables = tableReader.ReadTables(newZhFull);
        DocxTableInventoryReport tgtTables = tableReader.ReadTables(oldEnFull);

        Dictionary<string, IndexedTableCell> srcCellByPara = BuildIndexedTableCells(newZhInv, srcTables);
        Dictionary<string, IndexedTableCell> tgtCellByPara = BuildIndexedTableCells(oldEnInv, tgtTables);
        Dictionary<string, DocxBlock> newZhBlockByPath = newZhInv.MainBodyBlocks.ToDictionary(b => b.StructuralPath, b => b, StringComparer.Ordinal);
        Dictionary<string, DocxBlock> oldEnBlockByPath = oldEnInv.MainBodyBlocks.ToDictionary(b => b.StructuralPath, b => b, StringComparer.Ordinal);

        var occById = nieResult.SourceOccurrences.ToDictionary(o => o.Id);
        var tgtOccById = nieResult.TargetOccurrences.ToDictionary(o => o.Id);
        var items = new List<NumericTableReviewItem>();
        var globalBlocks = new List<BlockReason>(nieResult.BlockReasons);
        var warnings = new List<string>(nieResult.Warnings);
        var coveredTargetCellPaths = new HashSet<string>(StringComparer.Ordinal);

        foreach (NumericDecision dec in nieResult.Decisions)
        {
            if (dec.SourceOccurrenceId is null || !occById.TryGetValue(dec.SourceOccurrenceId.Value, out NumericOccurrence? srcOcc))
            {
                continue;
            }

            NumericOccurrence? tgtOcc = dec.TargetOccurrenceId.HasValue && tgtOccById.TryGetValue(dec.TargetOccurrenceId.Value, out NumericOccurrence? foundTgtOcc)
                ? foundTgtOcc
                : null;

            newZhBlockByPath.TryGetValue(srcOcc.StructuralPath, out DocxBlock? srcBlock);
            DocxBlock? tgtBlock = dec.TargetLocator is not null && oldEnBlockByPath.TryGetValue(dec.TargetLocator.StructuralPath, out DocxBlock? foundTgtBlk)
                ? foundTgtBlk
                : null;

            srcCellByPara.TryGetValue(srcOcc.StructuralPath, out IndexedTableCell? srcCell);
            IndexedTableCell? tgtCell = dec.TargetLocator is not null && tgtCellByPara.TryGetValue(dec.TargetLocator.StructuralPath, out IndexedTableCell? foundTgtCell)
                ? foundTgtCell
                : null;

            bool isTable = srcOcc.TableId is not null || srcCell is not null || tgtCell is not null;
            NumericReviewItemKind kind = isTable
                ? (srcOcc.LocationType == NumericLocationType.TableTextCell && srcOcc.SemanticType != NumericSemanticType.Identifier
                    ? NumericReviewItemKind.TableNaturalLanguage
                    : NumericReviewItemKind.TablePureNumeric)
                : NumericReviewItemKind.ProseNumeric;

            if (tgtCell is not null)
            {
                coveredTargetCellPaths.Add(tgtCell.ParagraphPath);
            }

            // Build structural evidence (prefer target table cell when resolved, fallback to source table cell for blocked/mismatched cells).
            IndexedTableCell? displayCell = tgtCell ?? srcCell;
            TableCellStructureEvidence? tableStruct = displayCell is not null
                ? new TableCellStructureEvidence(
                    TableStructuralPath: displayCell.Table.TableStructuralPath,
                    TableIndex: displayCell.Table.TableIndex,
                    LogicalRowIndex: displayCell.Cell.LogicalRowIndex,
                    LogicalColumnIndex: displayCell.Cell.LogicalColumnIndex,
                    RowLabel: tgtCell?.RowLabel ?? srcCell?.RowLabel ?? srcOcc.RowLabel,
                    ColumnHeaders: displayCell.ColumnHeaders,
                    GridSpan: displayCell.Cell.GridSpan,
                    VerticalMerge: displayCell.Cell.VerticalMerge,
                    IsMergedContinuation: displayCell.Cell.IsMergedContinuation,
                    MergeSpanSummary: displayCell.MergeSpanSummary,
                    CellStructuralPath: displayCell.Cell.CellStructuralPath,
                    CellHash: displayCell.Cell.CellHash,
                    HasNestedTables: displayCell.Table.HasNestedTables || (srcCell?.Table.HasNestedTables ?? false),
                    HasIrregularGrid: displayCell.Table.HasIrregularGrid || (srcCell?.Table.HasIrregularGrid ?? false),
                    TableScale: displayCell.TableScale,
                    TableCurrency: displayCell.TableCurrency)
                : null;

            // Fail-closed gate checks on structure, scale, missing values, and NIE decisions.
            bool isBlocked = dec.Action == DecisionAction.Blocked;
            BlockReason blockReason = dec.BlockReason;
            string reason = dec.Reason;
            bool requiresManual = dec.Action == DecisionAction.Review;

            if (tableStruct is not null && (tableStruct.HasNestedTables || tableStruct.HasIrregularGrid))
            {
                isBlocked = true;
                blockReason = tableStruct.HasNestedTables
                    ? BlockReason.NestedTableUnsupported
                    : BlockReason.IrregularTableGrid;
                reason = tableStruct.HasNestedTables
                    ? $"Table '{tableStruct.TableStructuralPath}' contains nested tables and is blocked."
                    : $"Table '{tableStruct.TableStructuralPath}' has an irregular grid and is blocked.";
            }

            if (!isBlocked && srcCell is not null && tgtCell is not null && srcCell.TableScale != tgtCell.TableScale)
            {
                requiresManual = true;
                blockReason = BlockReason.AmbiguousNumericContext;
                reason = $"Scale mismatch between source ({srcCell.TableScale:0}) and target ({tgtCell.TableScale:0}); manual confirmation required.";
                warnings.Add($"[{request.CaseId}] Scale mismatch at {tgtCell.Cell.CellStructuralPath}.");
            }

            if (!isBlocked && srcOcc.SemanticType == NumericSemanticType.MissingValue && dec.Action != DecisionAction.Unchanged)
            {
                requiresManual = true;
                if (blockReason == BlockReason.None)
                {
                    blockReason = BlockReason.MissingValueMismatch;
                }
                reason = $"Missing-value marker '{srcOcc.Raw}' differs from baseline '{tgtBlock?.Text ?? ""}' — confirm explicitly without conflating 0, blank, —, or N/A.";
            }

            // Enforce zero table-numeric TM pollution.
            TmRoute safeTmRoute = kind == NumericReviewItemKind.TablePureNumeric
                ? (srcOcc.SemanticType is NumericSemanticType.MissingValue or NumericSemanticType.Identifier
                    ? TmRoute.None
                    : TmRoute.NoneNumericTableCell)
                : (kind == NumericReviewItemKind.TableNaturalLanguage
                    ? TmRoute.DelexicalizedTemplate
                    : dec.TmRoute);

            // Resolve exact replacement span in old_en.
            string oldEnBlockText = tgtBlock?.Text ?? string.Empty;
            string oldEnRawValue = tgtOcc?.Raw ?? oldEnBlockText;
            int? spanStart = null;
            int? spanEnd = null;
            bool isFullBlock = isTable;

            if (!isTable && tgtBlock is not null)
            {
                (spanStart, spanEnd, string matchedSlice, bool ambiguousSpan) = ResolveProseTargetSpan(
                    oldEnBlockText, tgtOcc, srcOcc, dec.Rendered);
                oldEnRawValue = matchedSlice;
                if (ambiguousSpan && !isBlocked)
                {
                    requiresManual = true;
                    blockReason = BlockReason.AmbiguousNumericContext;
                    reason = "Multiple or unclear target spans in prose paragraph; manual confirmation required.";
                }
            }
            else if (isTable && tgtBlock is not null)
            {
                spanStart = 0;
                spanEnd = oldEnBlockText.Length;
                oldEnRawValue = oldEnBlockText;
            }

            CellLocator? cellLocator = tgtCell is not null && tgtBlock is not null
                ? new CellLocator(
                    PartUri: tgtBlock.PartUri,
                    TableStructuralPath: tgtCell.Table.TableStructuralPath,
                    LogicalRowIndex: tgtCell.Cell.LogicalRowIndex,
                    LogicalColumnIndex: tgtCell.Cell.LogicalColumnIndex,
                    ParagraphIndex: tgtCell.ParagraphIndex,
                    ExpectedCellHash: tgtCell.Cell.CellHash,
                    ExpectedTextHash: tgtBlock.TextHash)
                : null;

            NumericReviewDisposition disposition;
            PatchLifecycleStatus patchStatus;
            if (isBlocked)
            {
                disposition = NumericReviewDisposition.Blocked;
                patchStatus = PatchLifecycleStatus.Blocked;
                if (blockReason != BlockReason.None && !globalBlocks.Contains(blockReason))
                {
                    globalBlocks.Add(blockReason);
                }
            }
            else if (requiresManual)
            {
                disposition = NumericReviewDisposition.NeedsManualConfirmation;
                patchStatus = PatchLifecycleStatus.Pending;
            }
            else if (dec.Action == DecisionAction.Unchanged)
            {
                disposition = NumericReviewDisposition.Unchanged;
                patchStatus = PatchLifecycleStatus.Pending;
            }
            else
            {
                disposition = NumericReviewDisposition.Pending;
                patchStatus = PatchLifecycleStatus.Pending;
            }

            string suggestedText = dec.Rendered;
            PatchPreview preview = BuildItemPreview(
                oldEnBlockText,
                oldEnRawValue,
                suggestedText,
                dec.TargetLocator?.StructuralPath ?? srcOcc.StructuralPath,
                isFullBlock);

            var evidenceList = new List<NumericEvidence>(dec.Evidence);
            if (tableStruct is not null)
            {
                evidenceList.Add(new NumericEvidence("RowLabel", tableStruct.RowLabel ?? "(none)"));
                evidenceList.Add(new NumericEvidence("MergeSpan", tableStruct.MergeSpanSummary));
                if (tableStruct.TableScale is > 1m)
                {
                    evidenceList.Add(new NumericEvidence("TableScale", $"{tableStruct.TableScale.Value:0} ({tableStruct.TableCurrency ?? "no-currency"})"));
                }
            }

            items.Add(new NumericTableReviewItem(
                Id: Guid.NewGuid(),
                ProjectId: request.ProjectId,
                CaseId: request.CaseId,
                DecisionId: dec.Id,
                SourceOccurrenceId: srcOcc.Id,
                TargetOccurrenceId: tgtOcc?.Id,
                Kind: kind,
                LocationType: srcOcc.LocationType,
                SemanticType: srcOcc.SemanticType,
                Calendar: srcOcc.Calendar,
                Sign: srcOcc.Sign,
                Unit: srcOcc.Unit,
                Currency: srcOcc.Currency ?? tableStruct?.TableCurrency,
                Scale: srcOcc.Scale ?? tableStruct?.TableScale,
                Precision: srcOcc.Precision,
                SourceZhText: srcBlock?.Text ?? srcOcc.BlockText,
                SourceRawValue: srcOcc.Raw,
                CanonicalDecimalString: srcOcc.CanonicalDecimalString,
                OldEnBlockText: oldEnBlockText,
                OldEnRawValue: oldEnRawValue,
                SuggestedTargetText: suggestedText,
                ApprovedTargetText: suggestedText,
                NieAction: dec.Action,
                TmRoute: safeTmRoute,
                RequiresManualConfirmation: requiresManual,
                IsBlocked: isBlocked,
                BlockReason: blockReason,
                Reason: reason,
                TransformationFormula: dec.TransformationFormula,
                Evidence: evidenceList,
                TableStructure: tableStruct,
                TargetLocator: dec.TargetLocator,
                CellLocator: cellLocator,
                TargetSpanStartUtf16: spanStart,
                TargetSpanEndUtf16: spanEnd,
                IsFullBlockReplacement: isFullBlock,
                Disposition: disposition,
                PatchStatus: patchStatus,
                RevisionNo: 0,
                ActivePatchId: null,
                ApprovalFingerprint: null,
                Preview: preview));
        }

        // Surface explicit natural-language table seeds or auto-detected natural-language data cells (e.g. merged prose cells in tables).
        AddNaturalLanguageTableItems(
            request,
            srcTables,
            tgtTables,
            oldEnBlockByPath,
            tgtCellByPara,
            coveredTargetCellPaths,
            items,
            globalBlocks);

        return new NumericTableReviewSession(
            SessionId: Guid.NewGuid(),
            ProjectId: request.ProjectId,
            CaseId: request.CaseId,
            OldZhPath: oldZhFull,
            NewZhPath: newZhFull,
            OldEnPath: oldEnFull,
            SourceFileSha256: sourceSha,
            TargetFileSha256: targetSha,
            Policy: request.Policy,
            NieAnalysis: nieResult,
            SourceTables: srcTables,
            TargetTables: tgtTables,
            Items: items,
            GlobalBlockReasons: globalBlocks.Distinct().ToArray(),
            Warnings: warnings.Distinct(StringComparer.Ordinal).ToArray());
    }

    public NumericTableReviewActionOutcome ConfirmItem(
        NumericTableReviewSession session,
        Guid itemId,
        string? targetText,
        string actor,
        bool explicitConfirmation = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        NumericTableReviewItem? item = session.Items.FirstOrDefault(i => i.Id == itemId);
        if (item is null)
        {
            return new NumericTableReviewActionOutcome(false, session, null, null, $"Review item '{itemId}' not found.");
        }

        if (item.IsBlocked)
        {
            return new NumericTableReviewActionOutcome(false, session, item, null,
                $"Item is blocked ({item.BlockReason}): cannot approve without resolving structural or column blocker.");
        }

        if (item.RequiresManualConfirmation && !explicitConfirmation)
        {
            return new NumericTableReviewActionOutcome(false, session, item, null,
                "Ambiguous, missing-value, scale-unclear, or natural-language item requires explicit manual confirmation.");
        }

        string effectiveTarget = targetText ?? item.SuggestedTargetText;
        bool allowsEmpty = item.SemanticType == NumericSemanticType.MissingValue && string.IsNullOrEmpty(item.SourceRawValue);
        if (string.IsNullOrWhiteSpace(effectiveTarget) && !allowsEmpty)
        {
            return new NumericTableReviewActionOutcome(false, session, item, null,
                "Target value cannot be empty unless explicitly confirming a blank missing-value cell.");
        }

        string? validationError = ValidateSemanticTarget(item, effectiveTarget, session.Policy);
        if (validationError is not null)
        {
            return new NumericTableReviewActionOutcome(false, session, item, null, validationError);
        }

        // Verify live hashes on disk before binding approval fingerprint.
        string liveSourceSha = File.Exists(session.NewZhPath) ? hasher.ComputeSha256(session.NewZhPath) : string.Empty;
        if (!string.Equals(liveSourceSha, session.SourceFileSha256, StringComparison.Ordinal))
        {
            return new NumericTableReviewActionOutcome(false, session, item, null,
                "Upstream source DOCX hash drifted; reload session before approving.");
        }

        string liveOldEnHash = item.TargetLocator?.ExpectedTextHash ?? string.Empty;
        if (item.TargetLocator is not null && File.Exists(session.OldEnPath))
        {
            DocxStructureInventory liveInv = inventoryReader.ReadInventory(session.OldEnPath);
            DocxBlock? liveBlock = liveInv.MainBodyBlocks.FirstOrDefault(b => b.StructuralPath == item.TargetLocator.StructuralPath);
            if (liveBlock is null || !string.Equals(liveBlock.TextHash, item.TargetLocator.ExpectedTextHash, StringComparison.Ordinal))
            {
                NumericTableReviewItem stale = item with
                {
                    Disposition = NumericReviewDisposition.StaleInvalidated,
                    PatchStatus = PatchLifecycleStatus.Voided,
                    ApprovalFingerprint = null
                };
                return new NumericTableReviewActionOutcome(false, ReplaceItem(session, stale), stale, null,
                    $"Target block '{item.TargetLocator.StructuralPath}' drifted; approval rejected.");
            }
            liveOldEnHash = liveBlock.TextHash;
        }

        string approvedTextHash = ComputeUtf8Sha256(effectiveTarget);
        var fingerprint = new ApprovalFingerprint(liveSourceSha, liveOldEnHash, approvedTextHash);
        Guid patchId = Guid.NewGuid();
        int nextRev = item.RevisionNo + 1;

        PatchPreview preview = BuildItemPreview(
            item.OldEnBlockText,
            item.OldEnRawValue,
            effectiveTarget,
            item.TargetLocator?.StructuralPath ?? item.TableStructure?.CellStructuralPath ?? string.Empty,
            item.IsFullBlockReplacement);

        NumericTableReviewItem approved = item with
        {
            ApprovedTargetText = effectiveTarget,
            Disposition = NumericReviewDisposition.Approved,
            PatchStatus = PatchLifecycleStatus.Approved,
            RevisionNo = nextRev,
            ActivePatchId = patchId,
            ApprovalFingerprint = fingerprint,
            Preview = preview
        };

        var audit = new AuditEventRecord(
            Id: Guid.NewGuid(),
            ProjectId: session.ProjectId,
            EntityId: patchId,
            Action: item.Kind == NumericReviewItemKind.TablePureNumeric
                ? "NUMERIC_TABLE_APPROVED"
                : "NUMERIC_REVIEW_APPROVED",
            Actor: actor,
            TimeUtc: DateTimeOffset.UtcNow,
            BeforeHash: liveOldEnHash,
            AfterHash: approvedTextHash);

        return new NumericTableReviewActionOutcome(
            true,
            ReplaceItem(session, approved),
            approved,
            audit,
            $"Confirmed '{effectiveTarget}' (rev#{nextRev}, TM={approved.TmRoute}).");
    }

    public (NumericTableReviewSession UpdatedSession, IReadOnlyList<AuditEventRecord> Audits, int ApprovedCount, int SkippedCount)
        ApproveAllExact(NumericTableReviewSession session, string actor)
    {
        ArgumentNullException.ThrowIfNull(session);

        NumericTableReviewSession current = session;
        var audits = new List<AuditEventRecord>();
        int approved = 0;
        int skipped = 0;

        foreach (NumericTableReviewItem item in session.Items)
        {
            if (item.Disposition == NumericReviewDisposition.Pending &&
                item.NieAction == DecisionAction.Exact &&
                !item.RequiresManualConfirmation &&
                !item.IsBlocked)
            {
                NumericTableReviewActionOutcome outcome = ConfirmItem(current, item.Id, item.SuggestedTargetText, actor, explicitConfirmation: false);
                current = outcome.Session;
                if (outcome.Succeeded)
                {
                    approved++;
                    if (outcome.AuditEvent is not null)
                    {
                        audits.Add(outcome.AuditEvent);
                    }
                }
                else
                {
                    skipped++;
                }
            }
            else if (item.Disposition is NumericReviewDisposition.NeedsManualConfirmation or NumericReviewDisposition.Blocked)
            {
                skipped++;
            }
        }

        return (current, audits, approved, skipped);
    }

    public (NumericTableReviewSession UpdatedSession, IReadOnlyList<AuditEventRecord> Audits, int InvalidatedCount)
        ValidateFreshness(
            NumericTableReviewSession session,
            string liveSourceFileSha256,
            DocxStructureInventory liveTargetInventory,
            DocxTableInventoryReport liveTargetTables,
            string actor)
    {
        ArgumentNullException.ThrowIfNull(session);

        var blockByPath = liveTargetInventory.MainBodyBlocks.ToDictionary(b => b.StructuralPath, b => b, StringComparer.Ordinal);
        var cellByPath = BuildIndexedTableCells(liveTargetInventory, liveTargetTables);

        var updatedItems = new List<NumericTableReviewItem>(session.Items.Count);
        var audits = new List<AuditEventRecord>();
        int invalidated = 0;

        foreach (NumericTableReviewItem item in session.Items)
        {
            if (item.Disposition != NumericReviewDisposition.Approved || item.ApprovalFingerprint is null)
            {
                updatedItems.Add(item);
                continue;
            }

            bool sourceDrifted = !string.Equals(item.ApprovalFingerprint.SourceHash, liveSourceFileSha256, StringComparison.Ordinal);
            bool blockDrifted = item.TargetLocator is not null &&
                (!blockByPath.TryGetValue(item.TargetLocator.StructuralPath, out DocxBlock? blk) ||
                 !string.Equals(blk.TextHash, item.ApprovalFingerprint.OldTargetHash, StringComparison.Ordinal));
            bool cellDrifted = item.CellLocator is not null &&
                (!cellByPath.TryGetValue(item.TargetLocator?.StructuralPath ?? string.Empty, out IndexedTableCell? cellMeta) ||
                 !string.Equals(cellMeta.Cell.CellHash, item.CellLocator.ExpectedCellHash, StringComparison.Ordinal));

            if (!sourceDrifted && !blockDrifted && !cellDrifted)
            {
                updatedItems.Add(item);
                continue;
            }

            Guid voidedId = item.ActivePatchId ?? item.Id;
            updatedItems.Add(item with
            {
                Disposition = NumericReviewDisposition.StaleInvalidated,
                PatchStatus = PatchLifecycleStatus.Voided,
                ApprovalFingerprint = null
            });
            invalidated++;
            audits.Add(new AuditEventRecord(
                Guid.NewGuid(),
                session.ProjectId,
                voidedId,
                "NUMERIC_APPROVAL_STALE_INVALIDATED",
                actor,
                DateTimeOffset.UtcNow,
                item.ApprovalFingerprint.OldTargetHash,
                liveSourceFileSha256));
        }

        return (session with { Items = updatedItems }, audits, invalidated);
    }

    public NumericTableReviewActionOutcome ReopenItem(
        NumericTableReviewSession session,
        Guid itemId,
        string actor,
        string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        NumericTableReviewItem? item = session.Items.FirstOrDefault(i => i.Id == itemId);
        if (item is null)
        {
            return new NumericTableReviewActionOutcome(false, session, null, null, $"Review item '{itemId}' not found.");
        }

        Guid voidedId = item.ActivePatchId ?? item.Id;
        NumericTableReviewItem reopened = item with
        {
            Disposition = NumericReviewDisposition.Reopened,
            PatchStatus = PatchLifecycleStatus.Voided,
            ApprovalFingerprint = null
        };

        var audit = new AuditEventRecord(
            Guid.NewGuid(),
            session.ProjectId,
            voidedId,
            "NUMERIC_REVIEW_REOPENED_PATCH_VOIDED",
            actor,
            DateTimeOffset.UtcNow,
            item.ApprovalFingerprint?.ApprovedTargetTextHash,
            reason);

        return new NumericTableReviewActionOutcome(
            true,
            ReplaceItem(session, reopened),
            reopened,
            audit,
            $"Reopened item and voided patch ({voidedId:N}).");
    }

    public NumericTableApplyResult ApplyApprovedUpdates(ApplyNumericTableReviewRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        NumericTableReviewSession session = request.Session;
        var audits = new List<AuditEventRecord>();

        if (session.Items.Any(i => i.Disposition == NumericReviewDisposition.StaleInvalidated))
        {
            var staleRes = BlockedExport(request.OutputDocxPath, [BlockReason.StaleLocator],
                ["Cannot apply numeric/table update: one or more items are StaleInvalidated."]);
            return new NumericTableApplyResult(false, session, staleRes, null, audits, staleRes.Errors[0]);
        }

        if (!request.AllowPartialDraftWithoutResolvingAllBlockers)
        {
            var unresolved = session.Items.Where(i =>
                i.Disposition is NumericReviewDisposition.Blocked
                    or NumericReviewDisposition.NeedsManualConfirmation
                    or NumericReviewDisposition.Pending
                    or NumericReviewDisposition.Reopened).ToList();

            if (unresolved.Count > 0)
            {
                var blockedRes = BlockedExport(request.OutputDocxPath, [BlockReason.UnresolvedQaBlockers],
                    [$"Cannot publish: {unresolved.Count} item(s) remain unresolved ({string.Join(", ", unresolved.Select(u => u.Disposition).Distinct())})."]);
                return new NumericTableApplyResult(false, session, blockedRes, null, audits, blockedRes.Errors[0]);
            }
        }

        List<NumericTableReviewItem> approved = session.Items
            .Where(i => i.Disposition == NumericReviewDisposition.Approved && !i.IsBlocked)
            .ToList();

        if (approved.Count == 0)
        {
            var emptyRes = BlockedExport(request.OutputDocxPath, [BlockReason.RequiresManualConfirmation],
                ["No approved numeric or table items ready to apply."]);
            return new NumericTableApplyResult(false, session, emptyRes, null, audits, emptyRes.Errors[0]);
        }

        if (!File.Exists(session.NewZhPath) || !File.Exists(session.OldEnPath))
        {
            var missingRes = BlockedExport(request.OutputDocxPath, [BlockReason.FileNotFound],
                ["Source or target DOCX missing from disk."]);
            return new NumericTableApplyResult(false, session, missingRes, null, audits, missingRes.Errors[0]);
        }

        string liveSourceSha = hasher.ComputeSha256(session.NewZhPath);
        DocxStructureInventory liveTargetInv = inventoryReader.ReadInventory(session.OldEnPath);
        DocxTableInventoryReport liveTargetTables = tableReader.ReadTables(session.OldEnPath);
        var (freshSession, staleAudits, invalidatedCount) = ValidateFreshness(
            session, liveSourceSha, liveTargetInv, liveTargetTables, request.Actor);
        audits.AddRange(staleAudits);

        if (invalidatedCount > 0)
        {
            var driftRes = BlockedExport(request.OutputDocxPath, [BlockReason.StaleLocator],
                [$"Live freshness check invalidated {invalidatedCount} item(s) due to source or target drift."]);
            return new NumericTableApplyResult(false, freshSession, driftRes, null, audits, driftRes.Errors[0]);
        }

        var blockByPath = liveTargetInv.MainBodyBlocks.ToDictionary(b => b.StructuralPath, b => b, StringComparer.Ordinal);
        var cellPatches = new List<ReplaceCellTextPatch>();
        var textPatches = new List<ReplaceTextPatch>();

        foreach (NumericTableReviewItem item in approved)
        {
            Guid patchId = item.ActivePatchId ?? Guid.NewGuid();
            if (item.CellLocator is not null)
            {
                if (!blockByPath.TryGetValue(item.TargetLocator!.StructuralPath, out DocxBlock? liveBlock))
                {
                    var missingBlockRes = BlockedExport(request.OutputDocxPath, [BlockReason.StaleLocator],
                        [$"Target cell block '{item.TargetLocator.StructuralPath}' missing."]);
                    return new NumericTableApplyResult(false, freshSession, missingBlockRes, null, audits, missingBlockRes.Errors[0]);
                }

                cellPatches.Add(new ReplaceCellTextPatch(
                    patchId,
                    item.CellLocator,
                    0,
                    liveBlock.Text.Length,
                    liveBlock.Text,
                    item.ApprovedTargetText));
                continue;
            }

            if (item.TargetLocator is null || !blockByPath.TryGetValue(item.TargetLocator.StructuralPath, out DocxBlock? proseBlock))
            {
                var missingProseRes = BlockedExport(request.OutputDocxPath, [BlockReason.StaleLocator],
                    [$"Target prose block '{item.TargetLocator?.StructuralPath}' missing."]);
                return new NumericTableApplyResult(false, freshSession, missingProseRes, null, audits, missingProseRes.Errors[0]);
            }

            int start = item.TargetSpanStartUtf16 ?? 0;
            int end = item.TargetSpanEndUtf16 ?? proseBlock.Text.Length;
            if (item.IsFullBlockReplacement || start < 0 || end < start || end > proseBlock.Text.Length)
            {
                start = 0;
                end = proseBlock.Text.Length;
            }

            string slice = proseBlock.Text[start..end];
            textPatches.Add(new ReplaceTextPatch(
                patchId,
                new BlockLocator(proseBlock.PartUri, proseBlock.StructuralPath, proseBlock.TextHash, proseBlock.ContextHash),
                start,
                end,
                slice,
                item.ApprovedTargetText));
        }

        // Guard against overlapping text patches on the same prose paragraph.
        foreach (var grp in textPatches.GroupBy(p => p.Locator.StructuralPath, StringComparer.Ordinal))
        {
            var ordered = grp.OrderBy(p => p.StartUtf16).ToList();
            for (int i = 1; i < ordered.Count; i++)
            {
                if (ordered[i].StartUtf16 < ordered[i - 1].EndUtf16)
                {
                    var overlapRes = BlockedExport(request.OutputDocxPath, [BlockReason.ProtectedBoundaryCrossed],
                        [$"Overlapping numeric patches in '{grp.Key}'."]);
                    return new NumericTableApplyResult(false, freshSession, overlapRes, null, audits, overlapRes.Errors[0]);
                }
            }
        }

        var plan = new PatchPlan(
            PlanId: Guid.NewGuid(),
            SourceDocxPath: session.OldEnPath,
            OutputDocxPath: request.OutputDocxPath,
            Mode: request.Mode,
            Patches: textPatches,
            RevisionAuthor: request.Actor,
            RevisionTimestampUtc: DateTimeOffset.UtcNow,
            ReplaceCellPatches: cellPatches);

        string expectedOldEnSha = hasher.ComputeSha256(session.OldEnPath);
        TransactionalExportResult exportRes = exportUseCase.Execute(new TransactionalExportRequest(
            Plan: plan,
            DestinationPath: request.OutputDocxPath,
            ExpectedSourceSha256: expectedOldEnSha));

        if (!exportRes.Succeeded)
        {
            // Optionally allow fallback check visibility via applyPatchUseCase reference without bypassing transactional gate.
            _ = applyPatchUseCase;
            return new NumericTableApplyResult(
                false,
                freshSession,
                exportRes,
                null,
                audits,
                $"Export blocked: {string.Join("; ", exportRes.Errors)}");
        }

        // Independent post-update NIE QA verification.
        NumericTableQaReport qaReport = VerifyPostUpdateOutput(
            freshSession,
            request.OutputDocxPath,
            request.Mode,
            request.AllowPartialDraftWithoutResolvingAllBlockers);
        if (!qaReport.Succeeded)
        {
            var qaFailedExport = exportRes with
            {
                Succeeded = false,
                Status = "BLOCKED",
                BlockReasons = [BlockReason.NumericQaFailed],
                Errors = qaReport.Errors
            };
            return new NumericTableApplyResult(
                false,
                freshSession,
                qaFailedExport,
                qaReport,
                audits,
                $"Post-update independent NIE QA failed: {string.Join("; ", qaReport.Errors)}");
        }

        // Route ONLY approved & QA-verified full prose paragraphs to TM sink. NEVER route table pure-numeric cells.
        if (request.RouteVerifiedProseToTm)
        {
            RouteVerifiedProseParagraphsToTm(freshSession, request.OutputDocxPath);
            // Re-verify zero table-numeric TM pollution after routing.
            qaReport = VerifyPostUpdateOutput(
                freshSession,
                request.OutputDocxPath,
                request.Mode,
                request.AllowPartialDraftWithoutResolvingAllBlockers);
        }

        var appliedItems = freshSession.Items.Select(item =>
        {
            if (item.Disposition == NumericReviewDisposition.Approved && !item.IsBlocked)
            {
                audits.Add(new AuditEventRecord(
                    Guid.NewGuid(),
                    session.ProjectId,
                    item.ActivePatchId ?? item.Id,
                    request.Mode == OutputMode.Redline ? "NUMERIC_TABLE_APPLIED_REDLINE" : "NUMERIC_TABLE_APPLIED_TRACKED",
                    request.Actor,
                    DateTimeOffset.UtcNow,
                    expectedOldEnSha,
                    exportRes.PublishedSha256));

                return item with
                {
                    Disposition = NumericReviewDisposition.Applied,
                    PatchStatus = PatchLifecycleStatus.Applied
                };
            }
            return item;
        }).ToList();

        NumericTableReviewSession finalSession = freshSession with { Items = appliedItems };
        return new NumericTableApplyResult(
            true,
            finalSession,
            exportRes,
            qaReport,
            audits,
            $"Applied {approved.Count} approved item(s) in {request.Mode} mode; independent NIE QA PASSED ({qaReport.PassedCount}/{qaReport.TotalItems}, TM table-numeric entries: {qaReport.TableNumericTmEntryCount}).");
    }

    public NumericTableQaReport VerifyPostUpdateOutput(
        NumericTableReviewSession session,
        string outputDocxPath,
        OutputMode mode,
        bool allowPartialDraft = false)
    {
        ArgumentNullException.ThrowIfNull(session);

        var qaItems = new List<NumericTableQaCheckItem>();
        var errors = new List<string>();

        if (!File.Exists(outputDocxPath))
        {
            return new NumericTableQaReport(
                false, "BLOCKED", outputDocxPath, mode,
                session.Items.Count, 0, 0, session.Items.Count,
                ZeroTableNumericTmPollutionVerified: VerifyZeroTableNumericTmPollution().Verified,
                TmEntryCount: tmSink.Entries.Count,
                TableNumericTmEntryCount: VerifyZeroTableNumericTmPollution().TableCount,
                Items: [],
                Errors: [$"Output DOCX not found: '{outputDocxPath}'."]);
        }

        DocxStructureInventory outInv = inventoryReader.ReadInventory(outputDocxPath);
        DocxTableInventoryReport outTables = tableReader.ReadTables(outputDocxPath);
        RevisionProjectionResult outProj = revisionProjector.ProjectRevisions(outputDocxPath);

        var projByPath = outProj.Blocks.ToDictionary(b => b.StructuralPath, b => b, StringComparer.Ordinal);
        var outCellsByPara = BuildIndexedTableCells(outInv, outTables);

        int passed = 0;
        int failed = 0;
        int blocked = 0;

        foreach (NumericTableReviewItem item in session.Items)
        {
            string targetPath = item.TargetLocator?.StructuralPath ?? item.TableStructure?.CellStructuralPath ?? string.Empty;

            if (item.Disposition is NumericReviewDisposition.Blocked
                or NumericReviewDisposition.StaleInvalidated
                or NumericReviewDisposition.NeedsManualConfirmation
                or NumericReviewDisposition.Pending
                or NumericReviewDisposition.Reopened)
            {
                blocked++;
                string msg = $"Item '{targetPath}' is unresolved ({item.Disposition}: {item.BlockReason}).";
                if (!allowPartialDraft)
                {
                    errors.Add(msg);
                }
                qaItems.Add(new NumericTableQaCheckItem(
                    item.Id, targetPath, item.Kind, item.ApprovedTargetText, string.Empty, null,
                    false, false, false, false, false, false, QaStatus.Blocked, msg));
                continue;
            }

            if (string.IsNullOrEmpty(targetPath) || !projByPath.TryGetValue(targetPath, out ProjectedBlock? projBlock))
            {
                failed++;
                string msg = $"Target structural path '{targetPath}' missing in output DOCX.";
                errors.Add(msg);
                qaItems.Add(new NumericTableQaCheckItem(
                    item.Id, targetPath, item.Kind, item.ApprovedTargetText, string.Empty, null,
                    false, false, false, false, false, false, QaStatus.Fail, msg));
                continue;
            }

            string expectedText = item.Disposition == NumericReviewDisposition.Unchanged
                ? item.OldEnRawValue
                : item.ApprovedTargetText;
            string actualAccepted = projBlock.LatestText;
            string actualRejected = projBlock.OriginalText;

            bool rejectRestoresBaseline = mode != OutputMode.TrackRevisions ||
                string.Equals(actualRejected, item.OldEnBlockText, StringComparison.Ordinal);

            bool valueOk;
            bool unitOk;
            bool calendarOk;
            bool precisionOk;

            if (item.Kind == NumericReviewItemKind.TableNaturalLanguage)
            {
                valueOk = string.Equals(actualAccepted, expectedText, StringComparison.Ordinal);
                unitOk = true;
                calendarOk = true;
                precisionOk = true;
            }
            else if (item.TableStructure is not null)
            {
                // Table pure numeric cell: full cell text must match expected value and numeric semantics.
                (valueOk, unitOk, calendarOk, precisionOk) = VerifyNumericSemantics(item, expectedText, actualAccepted, session.Policy);
            }
            else
            {
                // Prose block: verify expected rendered value appears in accepted text and passes semantic checks.
                (valueOk, unitOk, calendarOk, precisionOk) = VerifyNumericSemantics(item, expectedText, actualAccepted, session.Policy, isProseSlice: true);
            }

            bool colSemOk = true;
            bool mergeOk = true;

            if (item.TableStructure is not null)
            {
                if (!outCellsByPara.TryGetValue(targetPath, out IndexedTableCell? outCell))
                {
                    colSemOk = false;
                    mergeOk = false;
                }
                else
                {
                    if (outCell.Table.HasNestedTables || outCell.Table.HasIrregularGrid)
                    {
                        mergeOk = false;
                    }
                    if (outCell.Cell.GridSpan != item.TableStructure.GridSpan ||
                        !string.Equals(outCell.Cell.VerticalMerge, item.TableStructure.VerticalMerge, StringComparison.Ordinal))
                    {
                        mergeOk = false;
                    }
                    if (outCell.Cell.LogicalRowIndex != item.TableStructure.LogicalRowIndex ||
                        outCell.Cell.LogicalColumnIndex != item.TableStructure.LogicalColumnIndex)
                    {
                        colSemOk = false;
                    }
                    if (item.TableStructure.ColumnHeaders.Count > 0 &&
                        !item.TableStructure.ColumnHeaders.SequenceEqual(outCell.ColumnHeaders, StringComparer.Ordinal))
                    {
                        colSemOk = false;
                    }
                    if (!string.IsNullOrEmpty(item.TableStructure.RowLabel) &&
                        !string.Equals(item.TableStructure.RowLabel, outCell.RowLabel, StringComparison.Ordinal))
                    {
                        colSemOk = false;
                    }
                }
            }

            if (!rejectRestoresBaseline)
            {
                valueOk = false;
            }

            bool allOk = valueOk && unitOk && calendarOk && precisionOk && colSemOk && mergeOk;
            if (allOk)
            {
                passed++;
                qaItems.Add(new NumericTableQaCheckItem(
                    item.Id, targetPath, item.Kind, expectedText, actualAccepted,
                    mode == OutputMode.TrackRevisions ? actualRejected : null,
                    valueOk, unitOk, calendarOk, precisionOk, colSemOk, mergeOk,
                    QaStatus.Pass,
                    "Verified value, unit, calendar, precision, column semantics, and merge preservation."));
            }
            else
            {
                failed++;
                var failDims = new List<string>();
                if (!valueOk) failDims.Add($"Value(expected='{expectedText}', actual='{actualAccepted}', reject='{actualRejected}')");
                if (!unitOk) failDims.Add("Unit");
                if (!calendarOk) failDims.Add("Calendar");
                if (!precisionOk) failDims.Add("Precision");
                if (!colSemOk) failDims.Add("ColumnSemantics");
                if (!mergeOk) failDims.Add("MergeStructure");
                string msg = $"QA mismatch at '{targetPath}': {string.Join(", ", failDims)}.";
                errors.Add(msg);
                qaItems.Add(new NumericTableQaCheckItem(
                    item.Id, targetPath, item.Kind, expectedText, actualAccepted,
                    mode == OutputMode.TrackRevisions ? actualRejected : null,
                    valueOk, unitOk, calendarOk, precisionOk, colSemOk, mergeOk,
                    QaStatus.Fail, msg));
            }
        }

        var (zeroTablePollution, tableTmCount) = VerifyZeroTableNumericTmPollution();
        if (!zeroTablePollution)
        {
            errors.Add($"Table-numeric TM pollution detected: {tableTmCount} forbidden TM entry(ies).");
        }

        bool succeeded = errors.Count == 0 &&
                         failed == 0 &&
                         (allowPartialDraft ? passed > 0 : blocked == 0) &&
                         zeroTablePollution;
        string status = succeeded ? "PASS" : (blocked > 0 && !allowPartialDraft ? "BLOCKED" : "FAIL");

        return new NumericTableQaReport(
            Succeeded: succeeded,
            Status: status,
            OutputDocxPath: outputDocxPath,
            Mode: mode,
            TotalItems: session.Items.Count,
            PassedCount: passed,
            FailedCount: failed,
            BlockedCount: blocked,
            ZeroTableNumericTmPollutionVerified: zeroTablePollution,
            TmEntryCount: tmSink.Entries.Count,
            TableNumericTmEntryCount: tableTmCount,
            Items: qaItems,
            Errors: errors);
    }

    private (bool Verified, int TableCount) VerifyZeroTableNumericTmPollution()
    {
        int bad = tmSink.Entries.Count(e =>
            e.Route != TmRoute.ApprovedFullParagraphOnly ||
            e.BlockStructuralPath.Contains("/w:tbl[", StringComparison.Ordinal) ||
            !e.IsApproved ||
            !e.IsQaVerified);
        return (bad == 0, bad);
    }

    private void RouteVerifiedProseParagraphsToTm(NumericTableReviewSession session, string outputDocxPath)
    {
        RevisionProjectionResult outProj = revisionProjector.ProjectRevisions(outputDocxPath);
        var projByPath = outProj.Blocks.ToDictionary(b => b.StructuralPath, b => b, StringComparer.Ordinal);

        var proseGroups = session.Items
            .Where(i => i.Kind == NumericReviewItemKind.ProseNumeric &&
                        i.LocationType == NumericLocationType.Prose &&
                        i.TargetLocator is not null)
            .GroupBy(i => i.TargetLocator!.StructuralPath, StringComparer.Ordinal);

        foreach (var group in proseGroups)
        {
            bool allEligible = group.All(i =>
                (i.Disposition == NumericReviewDisposition.Approved || i.Disposition == NumericReviewDisposition.Applied) &&
                i.TmRoute == TmRoute.ApprovedFullParagraphOnly &&
                !i.IsBlocked);

            if (!allEligible || !projByPath.TryGetValue(group.Key, out ProjectedBlock? blk))
            {
                continue;
            }

            tmSink.Write(new TmEntry(
                Id: Guid.NewGuid(),
                CaseId: session.CaseId,
                BlockStructuralPath: group.Key,
                SourceZhParagraph: group.First().SourceZhText,
                TargetEnParagraph: blk.LatestText,
                Route: TmRoute.ApprovedFullParagraphOnly,
                IsApproved: true,
                IsQaVerified: true,
                PolicyVersion: session.Policy.Version,
                RecordedAtUtc: DateTimeOffset.UtcNow));
        }
    }

    private static (bool ValueOk, bool UnitOk, bool CalendarOk, bool PrecisionOk) VerifyNumericSemantics(
        NumericTableReviewItem item,
        string expectedText,
        string actualText,
        NumericPolicy policy,
        bool isProseSlice = false)
    {
        if (item.SemanticType == NumericSemanticType.MissingValue)
        {
            bool exactMissing = isProseSlice
                ? actualText.Contains(expectedText, StringComparison.Ordinal)
                : string.Equals(actualText, expectedText, StringComparison.Ordinal);
            return (exactMissing, true, true, true);
        }

        string tokenToInspect;
        if (isProseSlice)
        {
            if (!actualText.Contains(expectedText, StringComparison.Ordinal))
            {
                return (false, false, false, false);
            }
            tokenToInspect = expectedText;
        }
        else
        {
            if (!string.Equals(actualText, expectedText, StringComparison.Ordinal))
            {
                return (false, false, false, false);
            }
            tokenToInspect = actualText;
        }

        bool valueOk = true;
        bool unitOk = true;
        bool calendarOk = true;
        bool precisionOk = true;

        if (item.SemanticType == NumericSemanticType.Ratio)
        {
            unitOk = tokenToInspect.Contains('%', StringComparison.Ordinal);
            if (item.Precision is > 0 && policy.PreserveTrailingDecimalZeros)
            {
                string digitsPart = tokenToInspect.Replace("%", "", StringComparison.Ordinal).Trim();
                precisionOk = CountDecimalPlaces(digitsPart) == item.Precision.Value;
            }
        }
        else if (item.SemanticType == NumericSemanticType.Identifier && policy.PreserveLeadingZeroIdentifiers)
        {
            if (item.SourceRawValue.StartsWith('0'))
            {
                valueOk = isProseSlice
                    ? actualText.Contains(item.SourceRawValue, StringComparison.Ordinal)
                    : tokenToInspect.StartsWith('0') && string.Equals(tokenToInspect, item.SourceRawValue, StringComparison.Ordinal);
            }
        }
        else if (item.SemanticType == NumericSemanticType.Year && item.Calendar == CalendarSystem.Roc && policy.ApproveRocToGregorianPositiveYear)
        {
            calendarOk = int.TryParse(tokenToInspect, NumberStyles.Integer, CultureInfo.InvariantCulture, out int yr) &&
                         yr >= 1912 &&
                         string.Equals(tokenToInspect, item.CanonicalDecimalString, StringComparison.Ordinal);
        }
        else if (item.SemanticType == NumericSemanticType.Date && item.Calendar == CalendarSystem.Roc && policy.ApproveRocToGregorianPositiveYear)
        {
            calendarOk = Regex.IsMatch(tokenToInspect, @"^\d{4}-\d{2}-\d{2}$");
        }
        else if (item.SemanticType == NumericSemanticType.Amount)
        {
            if (item.Sign == NumericSign.Negative)
            {
                valueOk = tokenToInspect.StartsWith('(') && tokenToInspect.EndsWith(')');
            }

            if (item.Unit == "億元" && policy.RenderYiAsBillionWithCurrency)
            {
                unitOk = tokenToInspect.Contains("billion", StringComparison.OrdinalIgnoreCase) &&
                         tokenToInspect.Contains(item.Currency ?? "NT$", StringComparison.OrdinalIgnoreCase);
            }
            else if (item.Scale == 1000m && policy.PreserveThousandsScale &&
                     TryParseSignedDecimal(tokenToInspect, out decimal renderedNum) &&
                     decimal.TryParse(item.CanonicalDecimalString, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal canonicalNum))
            {
                unitOk = renderedNum * 1000m == canonicalNum;
            }
        }

        return (valueOk, unitOk, calendarOk, precisionOk);
    }

    private static string? ValidateSemanticTarget(NumericTableReviewItem item, string effectiveTarget, NumericPolicy policy)
    {
        if (item.Kind == NumericReviewItemKind.TableNaturalLanguage)
        {
            return null;
        }

        if (item.SemanticType == NumericSemanticType.MissingValue)
        {
            if ((item.SourceRawValue == "—" || string.Equals(item.SourceRawValue, "N/A", StringComparison.OrdinalIgnoreCase)) &&
                string.Equals(effectiveTarget.Trim(), "0", StringComparison.Ordinal))
            {
                return $"Missing-value marker '{item.SourceRawValue}' cannot be conflated with numeric '0'.";
            }
            return null;
        }

        if (item.SemanticType == NumericSemanticType.Ratio)
        {
            if (!effectiveTarget.Contains('%', StringComparison.Ordinal))
            {
                return "Ratio target must preserve '%' unit.";
            }
            string numPart = effectiveTarget.Replace("%", "", StringComparison.Ordinal).Trim();
            if (item.Precision is > 0 && policy.PreserveTrailingDecimalZeros && CountDecimalPlaces(numPart) != item.Precision.Value)
            {
                return $"Ratio target '{effectiveTarget}' must preserve {item.Precision.Value} decimal place(s).";
            }
        }

        if (item.SemanticType == NumericSemanticType.Identifier &&
            policy.PreserveLeadingZeroIdentifiers &&
            item.SourceRawValue.StartsWith('0') &&
            !effectiveTarget.StartsWith('0'))
        {
            return $"Identifier '{item.SourceRawValue}' must preserve leading zero.";
        }

        if (item.SemanticType == NumericSemanticType.Amount &&
            item.Scale == 1000m &&
            policy.PreserveThousandsScale &&
            TryParseSignedDecimal(effectiveTarget, out decimal entered) &&
            decimal.TryParse(item.CanonicalDecimalString, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal canonical) &&
            canonical != 0m &&
            Math.Abs(entered) == Math.Abs(canonical))
        {
            return $"Value '{effectiveTarget}' violates table thousands scale policy (expected '{item.SuggestedTargetText}', not unscaled '{canonical}').";
        }

        return null;
    }

    private static void AddNaturalLanguageTableItems(
        LoadNumericTableReviewRequest request,
        DocxTableInventoryReport srcTables,
        DocxTableInventoryReport tgtTables,
        Dictionary<string, DocxBlock> oldEnBlockByPath,
        Dictionary<string, IndexedTableCell> tgtCellByPara,
        HashSet<string> coveredTargetCellPaths,
        List<NumericTableReviewItem> items,
        List<BlockReason> globalBlocks)
    {
        var tgtTableByPath = tgtTables.Tables.ToDictionary(t => t.TableStructuralPath, StringComparer.Ordinal);
        var srcTableByPath = srcTables.Tables.ToDictionary(t => t.TableStructuralPath, StringComparer.Ordinal);

        if (request.NaturalLanguageSeeds is not null)
        {
            foreach (NaturalLanguageCellSeed seed in request.NaturalLanguageSeeds)
            {
                if (!tgtTableByPath.TryGetValue(seed.TableStructuralPath, out TableInventory? tbl))
                {
                    continue;
                }
                TableCellInfo? cell = tbl.Rows
                    .ElementAtOrDefault(seed.LogicalRowIndex)?
                    .Cells.FirstOrDefault(c => c.LogicalColumnIndex == seed.LogicalColumnIndex);
                if (cell is null || cell.ParagraphPaths.Count == 0)
                {
                    continue;
                }
                string pPath = cell.ParagraphPaths[0];
                if (!oldEnBlockByPath.TryGetValue(pPath, out DocxBlock? blk) || !tgtCellByPara.TryGetValue(pPath, out IndexedTableCell? meta))
                {
                    continue;
                }

                coveredTargetCellPaths.Add(pPath);
                items.Add(BuildNaturalLanguageTableItem(
                    request.ProjectId,
                    request.CaseId,
                    seed.SourceZhText,
                    blk,
                    meta,
                    seed.SuggestedEnText,
                    seed.RequiresManualConfirmation,
                    globalBlocks));
            }
        }

        // Auto-detect non-header data cells with natural language prose (e.g., S06 merged text cells) not already handled as numeric cells.
        foreach (TableInventory tgtTbl in tgtTables.Tables)
        {
            srcTableByPath.TryGetValue(tgtTbl.TableStructuralPath, out TableInventory? srcTbl);
            foreach (TableRowInfo row in tgtTbl.Rows)
            {
                if (row.IsHeaderRow || row.RowIndex == 0)
                {
                    continue;
                }

                foreach (TableCellInfo cell in row.Cells)
                {
                    if (cell.IsMergedContinuation || cell.LogicalColumnIndex == 0 || cell.ParagraphPaths.Count == 0)
                    {
                        continue;
                    }

                    string pPath = cell.ParagraphPaths[0];
                    if (coveredTargetCellPaths.Contains(pPath))
                    {
                        continue;
                    }

                    string cellText = string.Join(" ", cell.ParagraphTexts).Trim();
                    if (!IsNaturalLanguageCellText(cellText))
                    {
                        continue;
                    }

                    if (!oldEnBlockByPath.TryGetValue(pPath, out DocxBlock? blk) || !tgtCellByPara.TryGetValue(pPath, out IndexedTableCell? meta))
                    {
                        continue;
                    }

                    string srcCellText = srcTbl?.Rows.ElementAtOrDefault(row.RowIndex)?
                        .Cells.FirstOrDefault(c => c.LogicalColumnIndex == cell.LogicalColumnIndex) is TableCellInfo srcCellInfo
                        ? string.Join(" ", srcCellInfo.ParagraphTexts).Trim()
                        : cellText;

                    items.Add(BuildNaturalLanguageTableItem(
                        request.ProjectId,
                        request.CaseId,
                        srcCellText,
                        blk,
                        meta,
                        suggestedEn: cellText,
                        requiresManual: true,
                        globalBlocks));
                }
            }
        }
    }

    private static NumericTableReviewItem BuildNaturalLanguageTableItem(
        Guid projectId,
        string caseId,
        string sourceZhText,
        DocxBlock tgtBlock,
        IndexedTableCell meta,
        string suggestedEn,
        bool requiresManual,
        List<BlockReason> globalBlocks)
    {
        bool isBlocked = meta.Table.HasNestedTables || meta.Table.HasIrregularGrid;
        BlockReason reason = isBlocked
            ? (meta.Table.HasNestedTables ? BlockReason.NestedTableUnsupported : BlockReason.IrregularTableGrid)
            : (requiresManual ? BlockReason.RequiresManualConfirmation : BlockReason.None);

        if (isBlocked && !globalBlocks.Contains(reason))
        {
            globalBlocks.Add(reason);
        }

        var tableStruct = new TableCellStructureEvidence(
            meta.Table.TableStructuralPath,
            meta.Table.TableIndex,
            meta.Cell.LogicalRowIndex,
            meta.Cell.LogicalColumnIndex,
            meta.RowLabel,
            meta.ColumnHeaders,
            meta.Cell.GridSpan,
            meta.Cell.VerticalMerge,
            meta.Cell.IsMergedContinuation,
            meta.MergeSpanSummary,
            meta.Cell.CellStructuralPath,
            meta.Cell.CellHash,
            meta.Table.HasNestedTables,
            meta.Table.HasIrregularGrid,
            meta.TableScale,
            meta.TableCurrency);

        var locator = new BlockLocator(tgtBlock.PartUri, tgtBlock.StructuralPath, tgtBlock.TextHash, tgtBlock.ContextHash);
        var cellLocator = new CellLocator(
            tgtBlock.PartUri,
            meta.Table.TableStructuralPath,
            meta.Cell.LogicalRowIndex,
            meta.Cell.LogicalColumnIndex,
            meta.ParagraphIndex,
            meta.Cell.CellHash,
            tgtBlock.TextHash);

        var disposition = isBlocked
            ? NumericReviewDisposition.Blocked
            : (requiresManual ? NumericReviewDisposition.NeedsManualConfirmation : NumericReviewDisposition.Pending);

        return new NumericTableReviewItem(
            Id: Guid.NewGuid(),
            ProjectId: projectId,
            CaseId: caseId,
            DecisionId: Guid.NewGuid(),
            SourceOccurrenceId: null,
            TargetOccurrenceId: null,
            Kind: NumericReviewItemKind.TableNaturalLanguage,
            LocationType: NumericLocationType.TableTextCell,
            SemanticType: NumericSemanticType.Unknown,
            Calendar: CalendarSystem.Unknown,
            Sign: NumericSign.NotApplicable,
            Unit: null,
            Currency: meta.TableCurrency,
            Scale: meta.TableScale,
            Precision: null,
            SourceZhText: sourceZhText,
            SourceRawValue: sourceZhText,
            CanonicalDecimalString: sourceZhText,
            OldEnBlockText: tgtBlock.Text,
            OldEnRawValue: tgtBlock.Text,
            SuggestedTargetText: suggestedEn,
            ApprovedTargetText: suggestedEn,
            NieAction: isBlocked ? DecisionAction.Blocked : DecisionAction.Review,
            TmRoute: TmRoute.DelexicalizedTemplate,
            RequiresManualConfirmation: requiresManual && !isBlocked,
            IsBlocked: isBlocked,
            BlockReason: reason,
            Reason: isBlocked
                ? $"Table '{meta.Table.TableStructuralPath}' is blocked ({reason})."
                : "Natural-language table cell follows text review flow (never routed as numeric TM).",
            TransformationFormula: null,
            Evidence:
            [
                new NumericEvidence("Location", NumericLocationType.TableTextCell.ToString()),
                new NumericEvidence("RowLabel", meta.RowLabel ?? "(none)"),
                new NumericEvidence("TableHeaders", string.Join(" > ", meta.ColumnHeaders)),
                new NumericEvidence("MergeSpan", meta.MergeSpanSummary)
            ],
            TableStructure: tableStruct,
            TargetLocator: locator,
            CellLocator: cellLocator,
            TargetSpanStartUtf16: 0,
            TargetSpanEndUtf16: tgtBlock.Text.Length,
            IsFullBlockReplacement: true,
            Disposition: disposition,
            PatchStatus: isBlocked ? PatchLifecycleStatus.Blocked : PatchLifecycleStatus.Pending,
            RevisionNo: 0,
            ActivePatchId: null,
            ApprovalFingerprint: null,
            Preview: BuildItemPreview(tgtBlock.Text, tgtBlock.Text, suggestedEn, tgtBlock.StructuralPath, isFullBlock: true));
    }

    private static Dictionary<string, IndexedTableCell> BuildIndexedTableCells(
        DocxStructureInventory inv,
        DocxTableInventoryReport report)
    {
        var result = new Dictionary<string, IndexedTableCell>(StringComparer.Ordinal);
        var ordinalByPath = inv.MainBodyBlocks.ToDictionary(b => b.StructuralPath, b => b.Ordinal, StringComparer.Ordinal);

        foreach (TableInventory table in report.Tables)
        {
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
                else if (prev.Text.Contains("百萬元", StringComparison.Ordinal) ||
                         prev.Text.Contains("Millions", StringComparison.OrdinalIgnoreCase))
                {
                    tableScale = 1_000_000m;
                }

                if (prev.Text.Contains("NT$", StringComparison.OrdinalIgnoreCase) ||
                    prev.Text.Contains("新台幣", StringComparison.Ordinal))
                {
                    tableCurrency = "NT$";
                }
                else if (prev.Text.Contains("US$", StringComparison.OrdinalIgnoreCase))
                {
                    tableCurrency = "US$";
                }
            }

            List<TableRowInfo> headerRows = table.Rows.Where(r => r.IsHeaderRow).ToList();
            if (headerRows.Count == 0 && table.Rows.Count > 0)
            {
                headerRows = [table.Rows[0]];
            }

            var colHeaderLists = new Dictionary<int, List<string>>();
            var colMergeNotes = new Dictionary<int, List<string>>();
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

                        if (cell.GridSpan > 1 || cell.VerticalMerge is not null)
                        {
                            if (!colMergeNotes.TryGetValue(colIdx, out var notes))
                            {
                                notes = [];
                                colMergeNotes[colIdx] = notes;
                            }
                            string desc = cell.GridSpan > 1 ? $"{text}:gridSpan={cell.GridSpan}" : $"{text}:vMerge={cell.VerticalMerge}";
                            if (!notes.Contains(desc, StringComparer.Ordinal))
                            {
                                notes.Add(desc);
                            }
                        }
                    }
                }
            }

            foreach (TableRowInfo row in table.Rows)
            {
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
                else if (!string.IsNullOrEmpty(rowLabel) &&
                         (rowLabel.Contains("百萬元", StringComparison.Ordinal) || rowLabel.Contains("Millions", StringComparison.OrdinalIgnoreCase)))
                {
                    rowScale = 1_000_000m;
                }

                foreach (TableCellInfo cell in row.Cells)
                {
                    IReadOnlyList<string> headers = colHeaderLists.TryGetValue(cell.LogicalColumnIndex, out var ch)
                        ? ch
                        : [];
                    string cellDesc = $"cell(gridSpan={cell.GridSpan}, vMerge={cell.VerticalMerge ?? "none"})";
                    string headerSpanDesc = colMergeNotes.TryGetValue(cell.LogicalColumnIndex, out var hNotes) && hNotes.Count > 0
                        ? $"; header({string.Join(", ", hNotes)})"
                        : string.Empty;
                    string mergeSummary = cellDesc + headerSpanDesc;

                    for (int pIdx = 0; pIdx < cell.ParagraphPaths.Count; pIdx++)
                    {
                        string pPath = cell.ParagraphPaths[pIdx];
                        result[pPath] = new IndexedTableCell(
                            table, row, cell, rowLabel, headers, mergeSummary,
                            rowScale, tableCurrency, pIdx, pPath);
                    }
                }
            }
        }

        return result;
    }

    private static (int? Start, int? End, string Slice, bool Ambiguous) ResolveProseTargetSpan(
        string oldEnBlockText,
        NumericOccurrence? tgtOcc,
        NumericOccurrence srcOcc,
        string rendered)
    {
        if (string.IsNullOrEmpty(oldEnBlockText))
        {
            return (null, null, string.Empty, true);
        }

        // Handle "NT$5.0 billion" / "US$5.0 billion" phrase expansion when source was Chinese 億元 amount.
        if (srcOcc.SemanticType == NumericSemanticType.Amount &&
            rendered.Contains("billion", StringComparison.OrdinalIgnoreCase))
        {
            MatchCollection phraseMatches = CurrencyBillionRegex().Matches(oldEnBlockText);
            if (phraseMatches.Count == 1)
            {
                Match m = phraseMatches[0];
                return (m.Index, m.Index + m.Length, m.Value, false);
            }
        }

        if (tgtOcc is not null && !string.IsNullOrEmpty(tgtOcc.Raw))
        {
            int first = oldEnBlockText.IndexOf(tgtOcc.Raw, StringComparison.Ordinal);
            if (first >= 0)
            {
                int second = oldEnBlockText.IndexOf(tgtOcc.Raw, first + tgtOcc.Raw.Length, StringComparison.Ordinal);
                if (second < 0)
                {
                    return (first, first + tgtOcc.Raw.Length, tgtOcc.Raw, false);
                }
                return (first, first + tgtOcc.Raw.Length, tgtOcc.Raw, true);
            }
        }

        if (tgtOcc is not null && tgtOcc.SpanList.Count > 0)
        {
            int start = tgtOcc.SpanList.Min(s => s.StartUtf16);
            int end = tgtOcc.SpanList.Max(s => s.EndUtf16);
            if (start >= 0 && end >= start && end <= oldEnBlockText.Length)
            {
                string slice = oldEnBlockText[start..end];
                if (!string.IsNullOrEmpty(slice))
                {
                    return (start, end, slice, false);
                }
            }
        }

        return (0, oldEnBlockText.Length, oldEnBlockText, true);
    }

    private static PatchPreview BuildItemPreview(
        string oldBlockText,
        string oldRawValue,
        string newValue,
        string structuralPath,
        bool isFullBlock)
    {
        string safeOld = isFullBlock ? oldBlockText : oldRawValue;
        string safeNew = newValue ?? string.Empty;
        return new PatchPreview(
            RedlinePreviewSummary: $"Redline (#FF0000): replace \"{safeOld}\" -> [RED FF0000] \"{safeNew}\" at {structuralPath}",
            TrackRevisionsPreviewSummary: $"TrackRevisions: <w:del>{safeOld}</w:del><w:ins>{safeNew}</w:ins> at {structuralPath}",
            OldText: safeOld,
            NewText: safeNew,
            TargetColorHex: "FF0000");
    }

    private static NumericTableReviewSession ReplaceItem(NumericTableReviewSession session, NumericTableReviewItem updated) =>
        session with
        {
            Items = session.Items.Select(i => i.Id == updated.Id ? updated : i).ToList()
        };

    private static TransactionalExportResult BlockedExport(
        string destPath,
        IReadOnlyList<BlockReason> reasons,
        IReadOnlyList<string> errors) =>
        new(
            Succeeded: false,
            Status: "BLOCKED",
            DestinationPath: destPath,
            StagingDirectoryUsed: string.Empty,
            StagingCleanedUp: true,
            SourcePreSha256: string.Empty,
            SourcePostSha256: string.Empty,
            PublishedSha256: null,
            ValidationNewErrorCount: 0,
            PartHashDiffs: [],
            BlockReasons: reasons,
            Errors: errors);

    private static bool IsNaturalLanguageCellText(string text)
    {
        if (string.IsNullOrWhiteSpace(text) ||
            text == "—" ||
            string.Equals(text, "N/A", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string stripped = text
            .Replace("NT$", "", StringComparison.OrdinalIgnoreCase)
            .Replace("US$", "", StringComparison.OrdinalIgnoreCase)
            .Replace("billion", "", StringComparison.OrdinalIgnoreCase);

        return NaturalLanguageLettersRegex().IsMatch(stripped);
    }

    private static bool TryParseSignedDecimal(string text, out decimal value)
    {
        string trimmed = text.Trim();
        bool neg = trimmed.StartsWith('(') && trimmed.EndsWith(')');
        string core = neg ? trimmed[1..^1] : trimmed;
        core = core.Replace(",", "", StringComparison.Ordinal)
                   .Replace("NT$", "", StringComparison.OrdinalIgnoreCase)
                   .Replace("US$", "", StringComparison.OrdinalIgnoreCase)
                   .Replace("%", "", StringComparison.Ordinal)
                   .Trim();
        if (decimal.TryParse(core, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsed))
        {
            value = neg ? -parsed : parsed;
            return true;
        }
        value = 0m;
        return false;
    }

    private static int CountDecimalPlaces(string numStr)
    {
        int dot = numStr.IndexOf('.');
        return dot < 0 ? 0 : numStr.Length - dot - 1;
    }

    private static string ComputeUtf8Sha256(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    [GeneratedRegex(@"(?:NT\$|US\$)\s*[0-9][0-9,]*(?:\.[0-9]+)?\s*billion", RegexOptions.IgnoreCase)]
    private static partial Regex CurrencyBillionRegex();

    [GeneratedRegex(@"[A-Za-z\u4E00-\u9FFF]{2,}")]
    private static partial Regex NaturalLanguageLettersRegex();
}
