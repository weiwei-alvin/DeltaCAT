namespace DeltaCAT.Domain;

public enum NumericReviewItemKind
{
    TablePureNumeric,
    TableNaturalLanguage,
    ProseNumeric
}

public enum NumericReviewDisposition
{
    Pending,
    NeedsManualConfirmation,
    Approved,
    Unchanged,
    StaleInvalidated,
    Reopened,
    Applied,
    Blocked
}

public sealed record TableCellStructureEvidence(
    string TableStructuralPath,
    int TableIndex,
    int LogicalRowIndex,
    int LogicalColumnIndex,
    string? RowLabel,
    IReadOnlyList<string> ColumnHeaders,
    int GridSpan,
    string? VerticalMerge,
    bool IsMergedContinuation,
    string MergeSpanSummary,
    string CellStructuralPath,
    string CellHash,
    bool HasNestedTables,
    bool HasIrregularGrid,
    decimal? TableScale,
    string? TableCurrency);

public sealed record NumericTableReviewItem(
    Guid Id,
    Guid ProjectId,
    string CaseId,
    Guid DecisionId,
    Guid? SourceOccurrenceId,
    Guid? TargetOccurrenceId,
    NumericReviewItemKind Kind,
    NumericLocationType LocationType,
    NumericSemanticType SemanticType,
    CalendarSystem Calendar,
    NumericSign Sign,
    string? Unit,
    string? Currency,
    decimal? Scale,
    int? Precision,
    string SourceZhText,
    string SourceRawValue,
    string CanonicalDecimalString,
    string OldEnBlockText,
    string OldEnRawValue,
    string SuggestedTargetText,
    string ApprovedTargetText,
    DecisionAction NieAction,
    TmRoute TmRoute,
    bool RequiresManualConfirmation,
    bool IsBlocked,
    BlockReason BlockReason,
    string Reason,
    string? TransformationFormula,
    IReadOnlyList<NumericEvidence> Evidence,
    TableCellStructureEvidence? TableStructure,
    BlockLocator? TargetLocator,
    CellLocator? CellLocator,
    int? TargetSpanStartUtf16,
    int? TargetSpanEndUtf16,
    bool IsFullBlockReplacement,
    NumericReviewDisposition Disposition,
    PatchLifecycleStatus PatchStatus,
    int RevisionNo,
    Guid? ActivePatchId,
    ApprovalFingerprint? ApprovalFingerprint,
    PatchPreview Preview);

public sealed record NumericTableReviewSession(
    Guid SessionId,
    Guid ProjectId,
    string CaseId,
    string? OldZhPath,
    string NewZhPath,
    string OldEnPath,
    string SourceFileSha256,
    string TargetFileSha256,
    NumericPolicy Policy,
    NumericAnalysisResult NieAnalysis,
    DocxTableInventoryReport SourceTables,
    DocxTableInventoryReport TargetTables,
    IReadOnlyList<NumericTableReviewItem> Items,
    IReadOnlyList<BlockReason> GlobalBlockReasons,
    IReadOnlyList<string> Warnings);

public sealed record NumericTableQaCheckItem(
    Guid ReviewItemId,
    string StructuralPath,
    NumericReviewItemKind Kind,
    string ExpectedValue,
    string ActualAcceptedValue,
    string? ActualRejectedValue,
    bool ValuePassed,
    bool UnitPassed,
    bool CalendarPassed,
    bool PrecisionPassed,
    bool ColumnSemanticsPassed,
    bool MergeAndStructurePreserved,
    QaStatus Status,
    string Detail);

public sealed record NumericTableQaReport(
    bool Succeeded,
    string Status,
    string OutputDocxPath,
    OutputMode Mode,
    int TotalItems,
    int PassedCount,
    int FailedCount,
    int BlockedCount,
    bool ZeroTableNumericTmPollutionVerified,
    int TmEntryCount,
    int TableNumericTmEntryCount,
    IReadOnlyList<NumericTableQaCheckItem> Items,
    IReadOnlyList<string> Errors);
