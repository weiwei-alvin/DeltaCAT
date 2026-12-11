namespace DeltaCAT.Domain;

public enum NumericLocationType
{
    Prose,
    HeadingOrLabel,
    TableNumericCell,
    TableTextCell,
    TableHeader,
    HeaderFooter,
    Footnote,
    Field,
    GraphicText,
    Unknown
}

public enum NumericSemanticType
{
    Quantity,
    Amount,
    Ratio,
    PercentagePoint,
    Year,
    Date,
    Period,
    Code,
    Identifier,
    Range,
    PageNumber,
    MissingValue,
    Formula,
    Unknown
}

public enum CalendarSystem
{
    Unknown,
    Gregorian,
    Roc,
    Fiscal
}

public enum NumericSign
{
    Positive,
    Negative,
    Zero,
    NotApplicable
}

public enum DecisionAction
{
    Exact,
    Review,
    Blocked,
    Unchanged,
    Excluded
}

public enum TmRoute
{
    None,
    ApprovedFullParagraphOnly,
    NoneNumericTableCell,
    DelexicalizedTemplate
}

public enum QaStatus
{
    Pass,
    Fail,
    Blocked
}

public sealed record NumericSpan(
    int StartUtf16,
    int EndUtf16,
    string XmlPath,
    string RawFragment);

public sealed record NumericOccurrence(
    Guid Id,
    string BlockId,
    string StructuralPath,
    string PartUri,
    IReadOnlyList<NumericSpan> SpanList,
    string Raw,
    NumericLocationType LocationType,
    NumericSemanticType SemanticType,
    CalendarSystem Calendar,
    string CanonicalDecimalString,
    string? Unit,
    string? Currency,
    decimal? Scale,
    int? Precision,
    NumericSign Sign,
    IReadOnlyList<string> HeaderIds,
    string BlockText,
    string BlockTextHash,
    string? RowLabel = null,
    string? HeadingPath = null,
    string? TableId = null,
    int? RowIndex = null,
    int? ColIndex = null);

public sealed record NumericPolicy(
    string Id,
    string ProjectId,
    string Version,
    string Scope,
    bool ApproveRocToGregorianPositiveYear,
    bool RenderYiAsBillionWithCurrency,
    bool PreserveThousandsScale,
    bool PreserveTrailingDecimalZeros,
    bool PreserveLeadingZeroIdentifiers,
    string? ApprovedBy);

public sealed record NumericEvidence(
    string Source,
    string Detail);

public sealed record NumericDecision(
    Guid Id,
    string CaseId,
    Guid BatchId,
    Guid? SourceOccurrenceId,
    Guid? TargetOccurrenceId,
    string PolicyVersion,
    IReadOnlyList<NumericEvidence> Evidence,
    string Rendered,
    DecisionAction Action,
    TmRoute TmRoute,
    BlockLocator? TargetLocator,
    string? ExpectedHash,
    BlockReason BlockReason,
    string Reason,
    string? TargetDraftText = null,
    string? TransformationFormula = null);

public sealed record NumericQaItem(
    Guid Id,
    string CaseId,
    Guid DecisionId,
    Guid? ActualOccurrenceId,
    string? ExpectedCanonical,
    string? ActualCanonical,
    string? ExpectedRendered,
    string? ActualRendered,
    QaStatus Status,
    string Reason);

public sealed record NumericQaReport(
    bool Succeeded,
    string Status,
    int TotalExpectedEvents,
    int DisposedEvents,
    int PassedCount,
    int FailedCount,
    int BlockedCount,
    IReadOnlyList<NumericQaItem> Items,
    IReadOnlyList<string> Errors);

public sealed record TmEntry(
    Guid Id,
    string CaseId,
    string BlockStructuralPath,
    string SourceZhParagraph,
    string TargetEnParagraph,
    TmRoute Route,
    bool IsApproved,
    bool IsQaVerified,
    string PolicyVersion,
    DateTimeOffset RecordedAtUtc);

public interface ITmSink
{
    IReadOnlyList<TmEntry> Entries { get; }
    void Write(TmEntry entry);
}

public sealed record AnalyzeNumericCaseRequest(
    string CaseId,
    string? OldZhPath,
    string NewZhPath,
    string OldEnPath,
    NumericPolicy Policy,
    bool ApproveFullParagraphForTm = false);

public sealed record NumericAnalysisResult(
    string CaseId,
    bool Succeeded,
    string PolicyVersion,
    IReadOnlyList<NumericOccurrence> SourceOccurrences,
    IReadOnlyList<NumericOccurrence> TargetOccurrences,
    IReadOnlyList<NumericDecision> Decisions,
    IReadOnlyList<BlockReason> BlockReasons,
    IReadOnlyList<string> Warnings);
