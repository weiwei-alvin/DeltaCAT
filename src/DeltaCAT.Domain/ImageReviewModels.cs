using System.Text.Json.Serialization;

namespace DeltaCAT.Domain;

public enum ImageReviewDisposition
{
    Pending,
    ReplacementStaged,
    Confirmed,
    StaleInvalidated,
    Reopened,
    Applied,
    Blocked
}

public enum ImageObjectKind
{
    InlinePicture,
    FloatingAnchorPicture,
    TrackedRevisionPicture,
    LinkedExternalImage,
    ChartGraphic,
    SmartArtGraphic,
    VmlPicture,
    GroupedGraphic,
    UnsupportedFormat
}

public sealed record ImageBlockDetail(
    BlockReason BlockReason,
    string ReasonCode,
    string Explanation);

public sealed record ImageApprovalFingerprint(
    string SourceDocxSha256,
    string ExpectedMediaSha256,
    string? ExpectedRelationshipId,
    string ReplacementImagePath,
    string ReplacementImageSha256);

public sealed record ImagePreviewMetadata(
    string Label,
    string SourceUriOrPath,
    string ContentType,
    string FormatLabel,
    int? PixelWidth,
    int? PixelHeight,
    long ByteSize,
    string Sha256,
    string ExtentDisplay,
    string CropDisplay,
    string? RelationshipId,
    string? CopyOnWriteNote,
    [property: JsonIgnore] byte[]? PreviewBytes = null)
{
    public string PixelDimensionsDisplay =>
        PixelWidth.HasValue && PixelHeight.HasValue
            ? $"{PixelWidth.Value} × {PixelHeight.Value} px"
            : "N/A";
}

public sealed record ImageRelationshipNode(
    string MediaPartUri,
    string ContentType,
    string Sha256,
    long ByteSize,
    int ReferenceCount,
    IReadOnlyList<string> RelationshipIds,
    IReadOnlyList<string> ReferencingDrawingPaths,
    IReadOnlyList<string> ReferencingNames)
{
    public bool IsShared => ReferenceCount > 1;
}

public sealed record ImageReviewItem(
    Guid Id,
    Guid ProjectId,
    string PartUri,
    string DrawingPath,
    string? ContainingBlockPath,
    uint DocPrId,
    string? DocPrName,
    ImageObjectKind ObjectKind,
    DrawingPlacementKind Placement,
    long ExtentCx,
    long ExtentCy,
    ImageCropRect? SourceCrop,
    string? EmbedRelationshipId,
    string? LinkRelationshipId,
    string? TargetMediaPartUri,
    string? MediaContentType,
    string? MediaSha256,
    long MediaByteSize,
    int MediaReferenceCount,
    bool IsSharedResource,
    IReadOnlyList<string> SharedSiblingOccurrences,
    string RelationshipGraphSummary,
    bool IsInsideTrackedRevision,
    bool IsExternalLink,
    bool IsSupported,
    bool IsBlocked,
    IReadOnlyList<ImageBlockDetail> BlockReasons,
    ImageReviewDisposition Disposition,
    int RevisionNo,
    Guid? ActivePatchId,
    string? StagedReplacementPath,
    bool PreserveExtent,
    bool PreserveCrop,
    ImageApprovalFingerprint? ApprovalFingerprint,
    ImagePreviewMetadata BeforePreview,
    ImagePreviewMetadata? AfterPreview = null,
    string? LastApplyMessage = null);

public sealed record ImageInventoryReviewSession(
    Guid ProjectId,
    string SourceDocxPath,
    string SourceDocxSha256,
    IReadOnlyList<ImageReviewItem> Items,
    IReadOnlyList<ImageRelationshipNode> RelationshipGraph,
    int SupportedCount,
    int BlockedCount,
    int SharedMediaPartCount);
