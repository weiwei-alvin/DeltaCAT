namespace DeltaCAT.Domain;

public enum ExportFaultInjectionKind
{
    None,
    SourceHashDriftBeforePublish,
    MidFlightValidationFailure
}

public sealed record TransactionalExportRequest(
    PatchPlan Plan,
    string DestinationPath,
    string? ExpectedSourceSha256 = null,
    NumericAnalysisResult? NumericAnalysis = null,
    NumericQaReport? NumericQa = null,
    AlignmentReport? Alignment = null,
    IReadOnlySet<string>? AllowedMutatedPartUris = null,
    ExportFaultInjectionKind FaultInjection = ExportFaultInjectionKind.None);

public sealed record TransactionalExportResult(
    bool Succeeded,
    string Status,
    string DestinationPath,
    string StagingDirectoryUsed,
    bool StagingCleanedUp,
    string SourcePreSha256,
    string SourcePostSha256,
    string? PublishedSha256,
    int ValidationNewErrorCount,
    IReadOnlyList<PartHashComparison> PartHashDiffs,
    IReadOnlyList<BlockReason> BlockReasons,
    IReadOnlyList<string> Errors);
