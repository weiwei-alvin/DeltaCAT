namespace DeltaCAT.Domain;

public enum DrawingPlacementKind
{
    Inline,
    FloatingAnchor
}

public sealed record ImageCropRect(
    int? Left,
    int? Top,
    int? Right,
    int? Bottom);

public sealed record DrawingImageReference(
    string DrawingPath,
    string PartUri,
    DrawingPlacementKind Placement,
    uint DocPrId,
    string? DocPrName,
    long ExtentCx,
    long ExtentCy,
    ImageCropRect? SourceCrop,
    string? EmbedRelationshipId,
    string? LinkRelationshipId,
    string? TargetMediaPartUri,
    string? MediaContentType,
    string? MediaSha256,
    int MediaReferenceCount,
    bool IsInsideTrackedRevision,
    bool IsExternalLink);

public sealed record MediaPartSummary(
    string PartUri,
    string ContentType,
    string Sha256,
    long ByteSize,
    int ReferenceCount,
    IReadOnlyList<string> RelationshipIds);

public sealed record DocxImageInventoryReport(
    string FilePath,
    string FileSha256,
    IReadOnlyList<DrawingImageReference> Drawings,
    IReadOnlyList<MediaPartSummary> MediaParts);

public sealed record ImageLocator(
    string PartUri,
    string DrawingPath,
    uint DocPrId,
    string ExpectedMediaSha256,
    string? ExpectedRelationshipId = null);

public sealed record ReplaceImagePatch(
    Guid PatchId,
    ImageLocator Locator,
    string ReplacementImagePath,
    bool PreserveExtent = true,
    bool PreserveCrop = true);
