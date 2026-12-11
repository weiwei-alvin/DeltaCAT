namespace DeltaCAT.Domain;

public enum ReviewDisposition
{
    Pending,
    NeedsManualInput,
    Approved,
    StaleInvalidated,
    Reopened,
    Applied,
    Blocked
}

public enum PatchLifecycleStatus
{
    Pending,
    Approved,
    Voided,
    Applied,
    Blocked
}

public enum ReviewOperationKind
{
    Modify,
    InsertBlock,
    DeleteBlock
}

public sealed record ApprovalFingerprint(
    string SourceHash,
    string OldTargetHash,
    string ApprovedTargetTextHash);

public sealed record PatchPreview(
    string RedlinePreviewSummary,
    string TrackRevisionsPreviewSummary,
    string OldText,
    string NewText,
    string TargetColorHex);

public sealed record TextReviewItem(
    Guid Id,
    Guid ProjectId,
    Guid DiffId,
    ReviewOperationKind OperationKind,
    string StructuralPath,
    string SourceZhText,
    string OldEnText,
    string SuggestedEnText,
    double Confidence,
    bool RequiresManualInput,
    bool IsLowConfidence,
    bool IsBlocked,
    BlockReason BlockReason,
    string? BlockMessage,
    ReviewDisposition Disposition,
    int RevisionNo,
    PatchLifecycleStatus PatchStatus,
    Guid? ActivePatchId,
    ApprovalFingerprint? ApprovalFingerprint,
    PatchPreview Preview,
    InsertPosition? InsertPosition = null,
    bool InheritStyle = true,
    bool InheritNumbering = true);
