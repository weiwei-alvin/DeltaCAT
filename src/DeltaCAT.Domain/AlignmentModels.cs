namespace DeltaCAT.Domain;

public enum DiffKind
{
    Unchanged,
    Modified,
    Added,
    Deleted,
    Moved,
    Split,
    Merged,
    Excluded,
    Blocked
}

public enum AlignmentStatus
{
    AutoReady,
    NeedsReview,
    Confirmed,
    Excluded,
    Blocked
}

public sealed record DiffBlockRef(
    string StructuralPath,
    int Ordinal,
    string? StyleId,
    string? HeadingPath,
    string Text,
    string TextHash,
    string ContextHash);

public sealed record AlignmentCandidate(
    Guid DiffId,
    DiffKind Kind,
    AlignmentStatus Status,
    double Confidence,
    string AlignmentMethod,
    IReadOnlyList<DiffBlockRef> OldZhBlocks,
    IReadOnlyList<DiffBlockRef> NewZhBlocks,
    IReadOnlyList<DiffBlockRef> OldEnBlocks,
    BlockReason BlockReason,
    string Reason,
    bool CanAutoEmitPatch,
    BlockLocator? ProposedPatchLocator);

public sealed record AlignmentReport(
    Guid ReportId,
    string? OldZhPath,
    bool OldZhPresent,
    string NewZhPath,
    string OldEnPath,
    string? ComparisonPath,
    IReadOnlyList<string> ExcludeSectionPatterns,
    bool HasBlockingItems,
    IReadOnlyList<AlignmentCandidate> Items,
    IReadOnlyList<BlockReason> GlobalBlockReasons,
    IReadOnlyList<string> Warnings);

public sealed record ManualConfirmationEntry(
    Guid DiffId,
    IReadOnlyList<string> ConfirmedNewZhPaths,
    IReadOnlyList<string> ConfirmedOldEnPaths,
    IReadOnlyDictionary<string, string> ExpectedOldEnHashes,
    string ConfirmedBy,
    string? Rationale = null);

public sealed record ManualConfirmationRequest(
    Guid ReportId,
    IReadOnlyList<ManualConfirmationEntry> Confirmations);

public sealed record ConfirmedAlignmentItem(
    Guid DiffId,
    DiffKind Kind,
    string ConfirmedBy,
    DateTimeOffset ConfirmedAtUtc,
    IReadOnlyList<string> NewZhPaths,
    IReadOnlyList<BlockLocator> VerifiedTargetLocators);

public sealed record ConfirmedAlignmentResult(
    bool Succeeded,
    string Status,
    IReadOnlyList<ConfirmedAlignmentItem> ConfirmedItems,
    IReadOnlyList<BlockReason> BlockReasons,
    IReadOnlyList<string> Errors);
