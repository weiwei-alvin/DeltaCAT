namespace DeltaCAT.Domain;

public enum OutputMode
{
    Redline,
    TrackRevisions
}

public enum ColorConflictPolicy
{
    Block,
    OverwriteToRed,
    PreserveExisting
}

public enum PreExistingRevisionPolicy
{
    Block,
    KeepAndLayer,
    RequireBaseline
}

public enum InsertPosition
{
    Before,
    After
}

public sealed record BlockLocator(
    string PartUri,
    string StructuralPath,
    string ExpectedTextHash,
    string? ExpectedContextHash = null);

public sealed record ReplaceTextPatch(
    Guid PatchId,
    BlockLocator Locator,
    int StartUtf16,
    int EndUtf16,
    string ExpectedOriginalSlice,
    string ReplacementText,
    ColorConflictPolicy ConflictPolicy = ColorConflictPolicy.Block);

public sealed record InsertBlockPatch(
    Guid PatchId,
    BlockLocator AnchorLocator,
    InsertPosition Position,
    string Text,
    bool InheritStyle = true,
    bool InheritNumbering = true,
    string? ExplicitStyleId = null);

public sealed record DeleteBlockPatch(
    Guid PatchId,
    BlockLocator TargetLocator,
    string ExpectedText);

public sealed record PatchPlan(
    Guid PlanId,
    string SourceDocxPath,
    string OutputDocxPath,
    OutputMode Mode,
    IReadOnlyList<ReplaceTextPatch> Patches,
    string RevisionAuthor = "DeltaCAT",
    DateTimeOffset? RevisionTimestampUtc = null,
    PreExistingRevisionPolicy PreExistingPolicy = PreExistingRevisionPolicy.Block,
    bool BaselineRevisionAcknowledged = false,
    IReadOnlyList<InsertBlockPatch>? InsertBlocks = null,
    IReadOnlyList<DeleteBlockPatch>? DeleteBlocks = null,
    IReadOnlyList<ReplaceCellTextPatch>? ReplaceCellPatches = null,
    IReadOnlyList<TableStructureEditRequest>? TableStructureEdits = null,
    IReadOnlyList<ReplaceImagePatch>? ReplaceImagePatches = null)
{
    public IReadOnlyList<InsertBlockPatch> InsertBlocks { get; init; } = InsertBlocks ?? [];
    public IReadOnlyList<DeleteBlockPatch> DeleteBlocks { get; init; } = DeleteBlocks ?? [];
    public IReadOnlyList<ReplaceCellTextPatch> ReplaceCellPatches { get; init; } = ReplaceCellPatches ?? [];
    public IReadOnlyList<TableStructureEditRequest> TableStructureEdits { get; init; } = TableStructureEdits ?? [];
    public IReadOnlyList<ReplaceImagePatch> ReplaceImagePatches { get; init; } = ReplaceImagePatches ?? [];
}

public enum PatchOperationStatus
{
    Applied,
    NoOp,
    Blocked
}

public sealed record PatchItemOutcome(
    Guid PatchId,
    string StructuralPath,
    PatchOperationStatus Status,
    BlockReason BlockReason,
    string Message,
    bool TargetXmlModified);

public sealed record PartHashComparison(
    string PartUri,
    string SourceSha256,
    string OutputSha256,
    bool Changed);

public sealed record PatchExecutionResult(
    bool Succeeded,
    string Status,
    string SourceDocxPath,
    string SourcePreSha256,
    string SourcePostSha256,
    string? OutputDocxPath,
    string? OutputSha256,
    bool AnyTargetXmlModified,
    IReadOnlyList<PatchItemOutcome> ItemOutcomes,
    IReadOnlyList<PartHashComparison> PartHashes,
    IReadOnlyList<string> BaselineSdkErrors,
    IReadOnlyList<string> PostPatchSdkErrors,
    IReadOnlyList<string> NewSdkErrors,
    IReadOnlyList<BlockReason> BlockReasons,
    IReadOnlyList<string> Errors,
    int EmittedInsertionCount = 0,
    int EmittedDeletionCount = 0,
    bool TrackRevisionsSettingEnabled = false,
    int InsertedBlockCount = 0,
    int DeletedBlockCount = 0,
    IReadOnlyList<string>? DeletedParagraphTexts = null,
    int ReplacedCellCount = 0,
    int ReplacedImageCount = 0,
    IReadOnlyList<string>? CreatedMediaPartUris = null)
{
    public IReadOnlyList<string> DeletedParagraphTexts { get; init; } = DeletedParagraphTexts ?? [];
    public IReadOnlyList<string> CreatedMediaPartUris { get; init; } = CreatedMediaPartUris ?? [];
}
