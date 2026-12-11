namespace DeltaCAT.Domain;

public enum QaCategory
{
    Text,
    Numeric,
    Terminology,
    Image,
    Structure,
    Revision,
    Layout
}

public enum QaFindingSeverity
{
    Info,
    Warning,
    Blocking
}

public enum QaFindingDisposition
{
    Open,
    Resolved,
    Waived,
    Blocked
}

public enum DeliveryArtifactKind
{
    OutputDocx,
    ChangeReportJson,
    ChangeReportMarkdown,
    PendingTermsCsv,
    QaReportJson,
    WordVerificationTraceJson,
    DeliveryManifestJson
}

public enum BundleFaultInjectionKind
{
    None,
    SourceHashDriftBeforePublish,
    MidFlightValidationFailure,
    BundleWriteFailureAfterStage
}

public sealed record QaFindingItem(
    Guid Id,
    Guid ProjectId,
    QaCategory Category,
    QaFindingSeverity Severity,
    QaFindingDisposition Disposition,
    string Title,
    string Detail,
    string StructuralPath,
    string? PartUri = null,
    BlockReason BlockReason = BlockReason.None,
    Guid? SourceEntityId = null,
    string? ResolutionNote = null,
    string? ResolvedBy = null,
    DateTimeOffset? ResolvedAtUtc = null)
{
    public bool IsUnresolvedBlocker =>
        Severity == QaFindingSeverity.Blocking &&
        Disposition is QaFindingDisposition.Open or QaFindingDisposition.Blocked;
}

public sealed record QaCategorySummary(
    QaCategory Category,
    int TotalCount,
    int BlockingOpenCount,
    int WarningOpenCount,
    int ResolvedOrWaivedCount);

public sealed record QaAggregateReport(
    Guid ReportId,
    Guid ProjectId,
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<QaFindingItem> Findings,
    int BlockingOpenCount,
    int WarningCount,
    int ResolvedCount,
    bool CanPublishFormalDelivery,
    IReadOnlyList<QaCategorySummary> CategorySummaries,
    string Summary);

public sealed record ChangeReportEntry(
    string Category,
    string StructuralPath,
    string ActionOrKind,
    string Status,
    string BeforeSummary,
    string AfterSummary,
    string Detail);

public sealed record ChangeReportDocument(
    Guid ProjectId,
    string BatchName,
    OutputMode Mode,
    DateTimeOffset GeneratedAtUtc,
    string SourceDocxPath,
    string SourceSha256,
    string OutputDocxPath,
    string OutputSha256,
    int TotalChanges,
    int BlockingOpenCount,
    int WarningCount,
    int ResolvedCount,
    IReadOnlyList<ChangeReportEntry> Changes,
    IReadOnlyList<PartHashComparison> PartHashDiffs);

public sealed record DeliveryBundleArtifact(
    DeliveryArtifactKind Kind,
    string RelativePath,
    string FullPath,
    string Sha256,
    long ByteSize,
    string ContentType);

public sealed record WordVerificationTraceRecord(
    Guid TraceId,
    Guid ProjectId,
    Guid BundleId,
    string WordVersion,
    string WordBuild,
    string DocxPath,
    string DocxSha256,
    bool OpenedWithoutRepair,
    bool TrackRevisionsEnabled,
    int RevisionCount,
    bool AcceptAllVerified,
    bool RejectAllVerified,
    string AcceptOutcomeSummary,
    string RejectOutcomeSummary,
    IReadOnlyList<int> BeforeWinwordPids,
    IReadOnlyList<int> AfterWinwordPids,
    IReadOnlyList<int> NewLingeringWinwordPids,
    string TraceArtifactPath,
    string TraceArtifactSha256,
    DateTimeOffset VerifiedAtUtc,
    string VerifiedBy,
    string? Notes = null);

public sealed record DeliveryBundleManifest(
    Guid BundleId,
    Guid ProjectId,
    string BatchName,
    OutputMode Mode,
    string BundleDirectory,
    DateTimeOffset CreatedAtUtc,
    string CreatedBy,
    bool IsDraftOnly,
    string SourceDocxPath,
    string SourcePreSha256,
    string SourcePostSha256,
    string OutputDocxPath,
    string OutputDocxSha256,
    string QaReportPath,
    string ChangeReportJsonPath,
    string ChangeReportMarkdownPath,
    string PendingTermsCsvPath,
    string ManifestPath,
    int BlockingOpenCount,
    int WarningCount,
    int ResolvedCount,
    IReadOnlyList<DeliveryBundleArtifact> Artifacts,
    WordVerificationTraceRecord? WordVerificationTrace,
    IReadOnlyList<string> Errors);

public sealed record DeliverySnapshotRecord(
    Guid SnapshotId,
    Guid ProjectId,
    Guid BundleId,
    string BundleDirectory,
    string ManifestPath,
    string ManifestSha256,
    string OutputDocxPath,
    string OutputDocxSha256,
    string Status,
    bool IsDraftOnly,
    int BlockingOpenCount,
    int WarningCount,
    int ResolvedCount,
    Guid? WordTraceId,
    string? WordTraceArtifactPath,
    DateTimeOffset PublishedAtUtc,
    string PublishedBy);
