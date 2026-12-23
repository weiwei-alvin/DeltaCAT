namespace DeltaCAT.Domain;

public enum BatchLifecycleStatus
{
    Initialized,
    InReview,
    Confirmed,
    Delivered,
    RolledBack
}

public enum BatchSnapshotStatus
{
    Draft,
    Accepted,
    Superseded,
    RolledBack,
    Blocked
}

public enum DiffPricingCategory
{
    ReusedConfirmed,
    Added,
    Modified,
    Deleted,
    Repeated
}

public sealed record ConfirmedCarryForwardUnit(
    Guid UnitId,
    Guid BaselineSnapshotId,
    Guid SourceDiffId,
    string StructuralPath,
    string SourceZhText,
    string SourceZhHash,
    string ApprovedEnText,
    string ApprovedEnHash,
    string ApprovedBy,
    DateTimeOffset ConfirmedAtUtc,
    bool IsLockedCarriedForward = true);

public sealed record BatchSnapshotRecord(
    Guid SnapshotId,
    Guid ProjectId,
    Guid BatchId,
    Guid? ParentBatchId,
    Guid? BaselineSnapshotId,
    string BatchName,
    string SnapshotLabel,
    Guid? DocumentVersionId,
    string DocxPath,
    string DocxSha256,
    string? ManifestPath,
    string? ManifestSha256,
    BatchSnapshotStatus Status,
    bool IsExplicitlyAccepted,
    string? AcceptedBy,
    DateTimeOffset? AcceptedAtUtc,
    bool ContainsUnacceptedRevisions,
    int UnacceptedRevisionCount,
    IReadOnlyList<ConfirmedCarryForwardUnit> ConfirmedUnits,
    DateTimeOffset CreatedAtUtc,
    bool IsActive,
    string StateSha256);

public sealed record BatchLineageRecord(
    Guid BatchId,
    Guid ProjectId,
    Guid? ParentBatchId,
    Guid? BaselineSnapshotId,
    Guid? BaselineVersionId,
    string BatchName,
    BatchLifecycleStatus Status,
    DateTimeOffset CreatedAtUtc,
    string CreatedBy);

public sealed record PricingPolicyVersion(
    Guid PolicyId,
    Guid ProjectId,
    string PolicyVersion,
    string Currency,
    string Unit,
    decimal ReusedConfirmedRate,
    decimal AddedRate,
    decimal ModifiedRate,
    decimal DeletedRate,
    decimal RepeatedRate,
    bool IsClientConfirmed,
    string? ConfirmedBy,
    DateTimeOffset? ConfirmedAtUtc,
    string? Notes = null);

public sealed record TraceablePricingLineItem(
    Guid ChargeItemId,
    Guid BatchId,
    Guid ProjectId,
    Guid DiffId,
    DiffPricingCategory Category,
    DiffKind SourceDiffKind,
    string SourceStructuralPath,
    string SourceTextPreview,
    string SourceTextHash,
    string Unit,
    decimal Quantity,
    decimal Rate,
    decimal Amount,
    string Currency,
    string PolicyVersion,
    Guid ClientConfirmedPolicyId,
    Guid BaselineSnapshotId,
    bool IsCarriedForwardReuse,
    string TraceNote);

public sealed record BatchDiffPricingSummary(
    Guid LedgerId,
    Guid ProjectId,
    Guid BatchId,
    Guid ParentBatchId,
    Guid BaselineSnapshotId,
    Guid PolicyId,
    string PolicyVersion,
    string Currency,
    int ReusedConfirmedCount,
    int AddedCount,
    int ModifiedCount,
    int DeletedCount,
    int RepeatedCount,
    decimal ReusedConfirmedAmount,
    decimal AddedAmount,
    decimal ModifiedAmount,
    decimal DeletedAmount,
    decimal RepeatedAmount,
    decimal TotalBillableAmount,
    IReadOnlyList<TraceablePricingLineItem> LineItems,
    IReadOnlyList<ConfirmedCarryForwardUnit> CarriedForwardUnits,
    DateTimeOffset GeneratedAtUtc,
    string GeneratedBy);

public sealed record SnapshotRollbackRecord(
    Guid RollbackId,
    Guid ProjectId,
    Guid? BatchId,
    Guid FromSnapshotId,
    Guid RestoredSnapshotId,
    string Reason,
    string Actor,
    DateTimeOffset RolledBackAtUtc,
    string BeforeStateHash,
    string AfterStateHash,
    int RestoredConfirmedUnitCount,
    BatchSnapshotStatus RestoredStatus);
