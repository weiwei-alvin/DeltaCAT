using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml.Linq;
using DeltaCAT.Domain;

namespace DeltaCAT.Application;

public sealed record ImageReviewActionOutcome(
    bool Succeeded,
    ImageReviewItem Item,
    AuditEventRecord? AuditEvent,
    string Message);

public sealed record ApplyImageReplacementsRequest(
    Guid ProjectId,
    string SourceDocxPath,
    string OutputDocxPath,
    IReadOnlyList<ImageReviewItem> Items,
    string Actor,
    OutputMode Mode = OutputMode.Redline);

public sealed record ImageReplaceExecutionResult(
    PatchExecutionResult PatchResult,
    IReadOnlyList<ImageReviewItem> UpdatedItems,
    IReadOnlyList<AuditEventRecord> AuditEvents,
    ImageInventoryReviewSession? OutputSession);

public sealed class ImageReviewAndReplaceUseCase(
    IFileHasher hasher,
    IImageInventoryReader imageInventoryReader,
    ApplyPatchPlanUseCase applyPatchPlanUseCase)
{
    private static readonly XNamespace WNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace RNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace ONs = "urn:schemas-microsoft-com:office:office";
    private static readonly XNamespace ANs = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace CNs = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static readonly XNamespace DgmNs = "http://schemas.openxmlformats.org/drawingml/2006/diagram";
    private static readonly XNamespace WpgNs = "http://schemas.microsoft.com/office/word/2010/wordprocessingGroup";
    private static readonly XNamespace VNs = "urn:schemas-microsoft-com:vml";

    private static readonly HashSet<string> SupportedContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png",
        "image/jpeg",
        "image/jpg",
        "image/gif",
        "image/bmp",
        "image/x-ms-bmp",
        "image/tiff",
        "image/x-tiff"
    };

    private sealed record SupplementalDrawingInfo(
        string DrawingPath,
        string? ContainingBlockPath,
        bool IsChart,
        bool IsSmartArt,
        bool IsGrouped);

    private sealed record SupplementalVmlPictInfo(
        string PictPath,
        string? ContainingBlockPath,
        string? RelationshipId,
        string? ShapeName,
        bool IsGrouped);

    private sealed record RelEntry(string Id, string Target, bool IsExternal);

    private sealed record PackageSupplementalData(
        Dictionary<string, byte[]> MediaBytesByUri,
        Dictionary<string, RelEntry> RelsById,
        Dictionary<string, SupplementalDrawingInfo> DrawingsByPath,
        List<SupplementalVmlPictInfo> VmlPicts);

    public ImageInventoryReviewSession LoadInventoryForReview(Guid projectId, string sourceDocxPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDocxPath);

        DocxImageInventoryReport report = imageInventoryReader.ReadImages(sourceDocxPath);
        PackageSupplementalData supplemental = ReadPackageSupplementalData(report.FilePath);

        var mediaSummaryByUri = report.MediaParts.ToDictionary(m => m.PartUri, StringComparer.OrdinalIgnoreCase);

        // Pre-compute sibling list per target media URI (and per rId fallback) across all drawings.
        var drawingsByMediaUri = report.Drawings
            .Where(d => !string.IsNullOrWhiteSpace(d.TargetMediaPartUri))
            .GroupBy(d => d.TargetMediaPartUri!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var items = new List<ImageReviewItem>(report.Drawings.Count + supplemental.VmlPicts.Count);

        foreach (DrawingImageReference d in report.Drawings)
        {
            supplemental.DrawingsByPath.TryGetValue(d.DrawingPath, out SupplementalDrawingInfo? sup);
            mediaSummaryByUri.TryGetValue(d.TargetMediaPartUri ?? string.Empty, out MediaPartSummary? mediaSummary);

            byte[]? mediaBytes = null;
            if (!string.IsNullOrWhiteSpace(d.TargetMediaPartUri) &&
                supplemental.MediaBytesByUri.TryGetValue(d.TargetMediaPartUri, out byte[]? foundBytes))
            {
                mediaBytes = foundBytes;
            }

            RelEntry? relEntry = null;
            if (!string.IsNullOrWhiteSpace(d.LinkRelationshipId) &&
                supplemental.RelsById.TryGetValue(d.LinkRelationshipId, out RelEntry? linkRel))
            {
                relEntry = linkRel;
            }
            else if (!string.IsNullOrWhiteSpace(d.EmbedRelationshipId) &&
                     supplemental.RelsById.TryGetValue(d.EmbedRelationshipId, out RelEntry? embedRel))
            {
                relEntry = embedRel;
            }

            bool isExternalRel = d.IsExternalLink ||
                                 !string.IsNullOrWhiteSpace(d.LinkRelationshipId) ||
                                 (relEntry?.IsExternal == true);

            var blockReasons = new List<ImageBlockDetail>();

            if (isExternalRel)
            {
                blockReasons.Add(new ImageBlockDetail(
                    BlockReason.ExternalImageUnsupported,
                    "ExternalOrLinkedImage",
                    $"Image uses an external or linked relationship ({d.LinkRelationshipId ?? d.EmbedRelationshipId ?? "r:link"}) and cannot be automatically replaced."));
            }

            if (sup?.IsChart == true)
            {
                blockReasons.Add(new ImageBlockDetail(
                    BlockReason.ProtectedBoundaryCrossed,
                    "ChartGraphicUnsupported",
                    "Embedded chart graphic (c:chart) is not a replaceable raster image."));
            }

            if (sup?.IsSmartArt == true)
            {
                blockReasons.Add(new ImageBlockDetail(
                    BlockReason.ProtectedBoundaryCrossed,
                    "SmartArtGraphicUnsupported",
                    "SmartArt diagram (dgm:relIds) is not a replaceable raster image."));
            }

            if (sup?.IsGrouped == true)
            {
                blockReasons.Add(new ImageBlockDetail(
                    BlockReason.ProtectedBoundaryCrossed,
                    "GroupedGraphicUnsupported",
                    "Grouped drawing/shape (wpg:wgp) is unsupported for single-image replacement."));
            }

            if (d.Placement == DrawingPlacementKind.FloatingAnchor)
            {
                blockReasons.Add(new ImageBlockDetail(
                    BlockReason.FloatingImageUnsupported,
                    "FloatingAnchorUnsupported",
                    "Floating image (wp:anchor) is blocked; only inline (wp:inline) images support automatic replacement."));
            }

            if (d.IsInsideTrackedRevision)
            {
                blockReasons.Add(new ImageBlockDetail(
                    BlockReason.TrackedImageUnsupported,
                    "TrackedRevisionImageUnsupported",
                    "Image is wrapped inside a tracked revision (w:ins/w:del/w:moveFrom/w:moveTo) and is blocked."));
            }

            bool hasSupportedMediaType = IsSupportedRasterMedia(d.MediaContentType, mediaBytes);
            if (!isExternalRel && sup is not { IsChart: true } and not { IsSmartArt: true } and not { IsGrouped: true })
            {
                if (string.IsNullOrWhiteSpace(d.EmbedRelationshipId) || string.IsNullOrWhiteSpace(d.TargetMediaPartUri))
                {
                    blockReasons.Add(new ImageBlockDetail(
                        BlockReason.InvalidImageFormat,
                        "UnsupportedImageFormat",
                        "Drawing does not resolve to an embedded raster ImagePart."));
                }
                else if (!hasSupportedMediaType)
                {
                    blockReasons.Add(new ImageBlockDetail(
                        BlockReason.InvalidImageFormat,
                        "UnsupportedImageFormat",
                        $"Media content type '{d.MediaContentType ?? "unknown"}' is not a supported raster format (PNG/JPEG/GIF/BMP/TIFF)."));
                }
            }

            ImageObjectKind objKind = DetermineObjectKind(d, sup, isExternalRel, hasSupportedMediaType);
            bool isBlocked = blockReasons.Count > 0;
            bool isSupported = !isBlocked;

            List<string> siblings = [];
            if (!string.IsNullOrWhiteSpace(d.TargetMediaPartUri) &&
                drawingsByMediaUri.TryGetValue(d.TargetMediaPartUri, out List<DrawingImageReference>? allRefs))
            {
                foreach (DrawingImageReference other in allRefs)
                {
                    if (!string.Equals(other.DrawingPath, d.DrawingPath, StringComparison.Ordinal))
                    {
                        siblings.Add($"{other.DrawingPath} ({other.DocPrName ?? $"docPr#{other.DocPrId}"})");
                    }
                }
            }

            bool isShared = d.MediaReferenceCount > 1 || siblings.Count > 0;
            string relSummary = BuildRelationshipSummary(
                d.DrawingPath,
                d.DocPrName ?? $"docPr#{d.DocPrId}",
                d.EmbedRelationshipId ?? d.LinkRelationshipId,
                d.TargetMediaPartUri ?? relEntry?.Target,
                d.MediaReferenceCount,
                siblings.Count,
                blockReasons);

            ImagePreviewMetadata beforePreview = BuildBeforePreviewForDrawing(
                d,
                mediaSummary,
                mediaBytes,
                relEntry);

            items.Add(new ImageReviewItem(
                Id: Guid.NewGuid(),
                ProjectId: projectId,
                PartUri: d.PartUri,
                DrawingPath: d.DrawingPath,
                ContainingBlockPath: sup?.ContainingBlockPath,
                DocPrId: d.DocPrId,
                DocPrName: d.DocPrName,
                ObjectKind: objKind,
                Placement: d.Placement,
                ExtentCx: d.ExtentCx,
                ExtentCy: d.ExtentCy,
                SourceCrop: d.SourceCrop,
                EmbedRelationshipId: d.EmbedRelationshipId,
                LinkRelationshipId: d.LinkRelationshipId,
                TargetMediaPartUri: d.TargetMediaPartUri,
                MediaContentType: d.MediaContentType,
                MediaSha256: d.MediaSha256,
                MediaByteSize: mediaSummary?.ByteSize ?? mediaBytes?.LongLength ?? 0L,
                MediaReferenceCount: d.MediaReferenceCount,
                IsSharedResource: isShared,
                SharedSiblingOccurrences: siblings,
                RelationshipGraphSummary: relSummary,
                IsInsideTrackedRevision: d.IsInsideTrackedRevision,
                IsExternalLink: isExternalRel,
                IsSupported: isSupported,
                IsBlocked: isBlocked,
                BlockReasons: blockReasons,
                Disposition: isBlocked ? ImageReviewDisposition.Blocked : ImageReviewDisposition.Pending,
                RevisionNo: 0,
                ActivePatchId: null,
                StagedReplacementPath: null,
                PreserveExtent: true,
                PreserveCrop: true,
                ApprovalFingerprint: null,
                BeforePreview: beforePreview,
                AfterPreview: null,
                LastApplyMessage: null));
        }

        // Also surface any legacy VML <w:pict> objects as explicitly blocked review items.
        foreach (SupplementalVmlPictInfo vml in supplemental.VmlPicts)
        {
            RelEntry? vmlRel = null;
            if (!string.IsNullOrWhiteSpace(vml.RelationshipId))
            {
                supplemental.RelsById.TryGetValue(vml.RelationshipId, out vmlRel);
            }

            var blockReasons = new List<ImageBlockDetail>
            {
                new(
                    BlockReason.ProtectedBoundaryCrossed,
                    "VmlPictureUnsupported",
                    "Legacy VML image (w:pict / v:imagedata) is unsupported for automatic replacement.")
            };

            if (vml.IsGrouped)
            {
                blockReasons.Add(new ImageBlockDetail(
                    BlockReason.ProtectedBoundaryCrossed,
                    "GroupedGraphicUnsupported",
                    "VML image is inside a grouped v:group container and is blocked."));
            }

            if (vmlRel?.IsExternal == true)
            {
                blockReasons.Add(new ImageBlockDetail(
                    BlockReason.ExternalImageUnsupported,
                    "ExternalOrLinkedImage",
                    $"VML image uses an external relationship ({vmlRel.Id}) and is blocked."));
            }

            string targetUri = vmlRel is not null
                ? NormalizeRelTarget(vmlRel.Target)
                : "(VML inline shape)";

            byte[]? vmlBytes = null;
            if (vmlRel is not null && !vmlRel.IsExternal)
            {
                supplemental.MediaBytesByUri.TryGetValue(targetUri, out vmlBytes);
            }

            string sha = vmlBytes is not null
                ? Convert.ToHexStringLower(SHA256.HashData(vmlBytes))
                : string.Empty;

            var beforePreview = new ImagePreviewMetadata(
                Label: "Before (VML Legacy — Blocked)",
                SourceUriOrPath: targetUri,
                ContentType: "application/vml",
                FormatLabel: "VML (w:pict)",
                PixelWidth: null,
                PixelHeight: null,
                ByteSize: vmlBytes?.LongLength ?? 0L,
                Sha256: sha,
                ExtentDisplay: "VML shape bounds",
                CropDisplay: "None",
                RelationshipId: vml.RelationshipId,
                CopyOnWriteNote: "Blocked: automatic replacement disabled for legacy VML.",
                PreviewBytes: vmlBytes);

            items.Add(new ImageReviewItem(
                Id: Guid.NewGuid(),
                ProjectId: projectId,
                PartUri: "/word/document.xml",
                DrawingPath: vml.PictPath,
                ContainingBlockPath: vml.ContainingBlockPath,
                DocPrId: 0u,
                DocPrName: vml.ShapeName ?? "VmlPict",
                ObjectKind: ImageObjectKind.VmlPicture,
                Placement: DrawingPlacementKind.Inline,
                ExtentCx: 0L,
                ExtentCy: 0L,
                SourceCrop: null,
                EmbedRelationshipId: vml.RelationshipId,
                LinkRelationshipId: vmlRel?.IsExternal == true ? vml.RelationshipId : null,
                TargetMediaPartUri: targetUri,
                MediaContentType: "application/vml",
                MediaSha256: sha,
                MediaByteSize: vmlBytes?.LongLength ?? 0L,
                MediaReferenceCount: 1,
                IsSharedResource: false,
                SharedSiblingOccurrences: [],
                RelationshipGraphSummary: $"{vml.PictPath} ({vml.ShapeName ?? "VmlPict"}) ──[{vml.RelationshipId ?? "inline"}]──▶ {targetUri} [BLOCKED: VmlPictureUnsupported]",
                IsInsideTrackedRevision: false,
                IsExternalLink: vmlRel?.IsExternal == true,
                IsSupported: false,
                IsBlocked: true,
                BlockReasons: blockReasons,
                Disposition: ImageReviewDisposition.Blocked,
                RevisionNo: 0,
                ActivePatchId: null,
                StagedReplacementPath: null,
                PreserveExtent: true,
                PreserveCrop: true,
                ApprovalFingerprint: null,
                BeforePreview: beforePreview,
                AfterPreview: null,
                LastApplyMessage: null));
        }

        List<ImageRelationshipNode> graph = report.MediaParts
            .Select(m =>
            {
                List<DrawingImageReference> refs = drawingsByMediaUri.TryGetValue(m.PartUri, out var list) ? list : [];
                return new ImageRelationshipNode(
                    MediaPartUri: m.PartUri,
                    ContentType: m.ContentType,
                    Sha256: m.Sha256,
                    ByteSize: m.ByteSize,
                    ReferenceCount: m.ReferenceCount,
                    RelationshipIds: m.RelationshipIds,
                    ReferencingDrawingPaths: refs.Select(r => r.DrawingPath).ToArray(),
                    ReferencingNames: refs.Select(r => r.DocPrName ?? $"docPr#{r.DocPrId}").ToArray());
            })
            .ToList();

        return new ImageInventoryReviewSession(
            ProjectId: projectId,
            SourceDocxPath: report.FilePath,
            SourceDocxSha256: report.FileSha256,
            Items: items,
            RelationshipGraph: graph,
            SupportedCount: items.Count(i => i.IsSupported),
            BlockedCount: items.Count(i => i.IsBlocked),
            SharedMediaPartCount: graph.Count(g => g.IsShared));
    }

    public ImageReviewActionOutcome StageReplacement(
        ImageReviewItem item,
        string replacementImagePath,
        string actor,
        bool preserveExtent = true,
        bool preserveCrop = true)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item.IsBlocked || !item.IsSupported)
        {
            string reasons = string.Join("; ", item.BlockReasons.Select(b => $"{b.ReasonCode}: {b.Explanation}"));
            return new ImageReviewActionOutcome(
                false,
                item,
                null,
                $"Replacement blocked for unsupported image '{item.DocPrName ?? item.DrawingPath}': {reasons}");
        }

        if (string.IsNullOrWhiteSpace(replacementImagePath) || !File.Exists(replacementImagePath))
        {
            return new ImageReviewActionOutcome(
                false,
                item,
                null,
                $"Replacement image file not found: '{replacementImagePath}'.");
        }

        string fullPath = Path.GetFullPath(replacementImagePath);
        byte[] bytes = File.ReadAllBytes(fullPath);

        if (!TryInspectImageBytes(bytes, out string contentType, out string formatLabel, out int? width, out int? height))
        {
            return new ImageReviewActionOutcome(
                false,
                item,
                null,
                $"Unsupported or invalid replacement image format at '{fullPath}': must be valid PNG, JPEG, GIF, BMP, or TIFF.");
        }

        string sha256 = hasher.ComputeSha256(fullPath);
        string cowNote = item.IsSharedResource
            ? $"Copy-on-write: allocates new /word/media/imageN.{GetExtensionForFormat(formatLabel)} + new rId; keeps {item.TargetMediaPartUri} & sibling(s) [{string.Join(", ", item.SharedSiblingOccurrences)}] untouched."
            : $"Copy-on-write: allocates new /word/media/imageN.{GetExtensionForFormat(formatLabel)} + new rId; original {item.TargetMediaPartUri} preserved unmodified.";

        var afterPreview = new ImagePreviewMetadata(
            Label: "After (Staged Copy-on-Write Preview)",
            SourceUriOrPath: fullPath,
            ContentType: contentType,
            FormatLabel: formatLabel,
            PixelWidth: width,
            PixelHeight: height,
            ByteSize: bytes.LongLength,
            Sha256: sha256,
            ExtentDisplay: preserveExtent ? item.BeforePreview.ExtentDisplay : "Source image native extent",
            CropDisplay: preserveCrop ? item.BeforePreview.CropDisplay : "Reset (no crop)",
            RelationshipId: "(new rId on apply)",
            CopyOnWriteNote: cowNote,
            PreviewBytes: bytes);

        ImageReviewItem staged = item with
        {
            Disposition = ImageReviewDisposition.ReplacementStaged,
            StagedReplacementPath = fullPath,
            PreserveExtent = preserveExtent,
            PreserveCrop = preserveCrop,
            ApprovalFingerprint = null,
            AfterPreview = afterPreview
        };

        var audit = new AuditEventRecord(
            Id: Guid.NewGuid(),
            ProjectId: item.ProjectId,
            EntityId: item.Id,
            Action: "IMAGE_REPLACEMENT_STAGED",
            Actor: actor,
            TimeUtc: DateTimeOffset.UtcNow,
            BeforeHash: item.MediaSha256,
            AfterHash: sha256);

        return new ImageReviewActionOutcome(
            true,
            staged,
            audit,
            $"Staged {formatLabel} replacement ({width}x{height} px, {bytes.LongLength} B) for '{item.DocPrName ?? item.DrawingPath}'.");
    }

    public ImageReviewActionOutcome ConfirmReplacement(
        ImageReviewItem item,
        string actor,
        string currentSourceDocxSha256,
        string? currentMediaSha256)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item.IsBlocked || !item.IsSupported)
        {
            string reasons = string.Join("; ", item.BlockReasons.Select(b => b.ReasonCode));
            return new ImageReviewActionOutcome(
                false,
                item,
                null,
                $"Cannot confirm blocked image '{item.DocPrName ?? item.DrawingPath}' ({reasons}).");
        }

        if (string.IsNullOrWhiteSpace(item.StagedReplacementPath) || !File.Exists(item.StagedReplacementPath))
        {
            return new ImageReviewActionOutcome(
                false,
                item,
                null,
                "Stage a valid replacement image before confirming this reference.");
        }

        byte[] bytes = File.ReadAllBytes(item.StagedReplacementPath);
        if (!TryInspectImageBytes(bytes, out _, out _, out _, out _))
        {
            return new ImageReviewActionOutcome(
                false,
                item,
                null,
                $"Staged replacement file '{item.StagedReplacementPath}' is no longer a valid PNG/JPEG/GIF/BMP/TIFF image.");
        }

        if (!string.Equals(item.MediaSha256, currentMediaSha256, StringComparison.OrdinalIgnoreCase))
        {
            ImageReviewItem stale = item with
            {
                Disposition = ImageReviewDisposition.StaleInvalidated,
                ApprovalFingerprint = null
            };
            var staleAudit = new AuditEventRecord(
                Id: Guid.NewGuid(),
                ProjectId: item.ProjectId,
                EntityId: item.Id,
                Action: "IMAGE_APPROVAL_STALE_INVALIDATED",
                Actor: actor,
                TimeUtc: DateTimeOffset.UtcNow,
                BeforeHash: item.MediaSha256,
                AfterHash: currentMediaSha256);

            return new ImageReviewActionOutcome(
                false,
                stale,
                staleAudit,
                $"Target media SHA-256 drifted before confirmation (expected={item.MediaSha256}, live={currentMediaSha256}).");
        }

        string replacementSha = hasher.ComputeSha256(item.StagedReplacementPath);
        var fingerprint = new ImageApprovalFingerprint(
            SourceDocxSha256: currentSourceDocxSha256,
            ExpectedMediaSha256: currentMediaSha256 ?? string.Empty,
            ExpectedRelationshipId: item.EmbedRelationshipId,
            ReplacementImagePath: item.StagedReplacementPath,
            ReplacementImageSha256: replacementSha);

        Guid patchId = Guid.NewGuid();
        int nextRev = item.RevisionNo + 1;
        ImagePreviewMetadata? updatedAfter = item.AfterPreview is not null
            ? item.AfterPreview with { Label = $"After (Confirmed rev#{nextRev})" }
            : null;

        ImageReviewItem confirmed = item with
        {
            Disposition = ImageReviewDisposition.Confirmed,
            RevisionNo = nextRev,
            ActivePatchId = patchId,
            ApprovalFingerprint = fingerprint,
            AfterPreview = updatedAfter
        };

        var audit = new AuditEventRecord(
            Id: Guid.NewGuid(),
            ProjectId: item.ProjectId,
            EntityId: patchId,
            Action: "IMAGE_REPLACEMENT_CONFIRMED",
            Actor: actor,
            TimeUtc: DateTimeOffset.UtcNow,
            BeforeHash: currentMediaSha256,
            AfterHash: replacementSha);

        return new ImageReviewActionOutcome(
            true,
            confirmed,
            audit,
            $"Confirmed rev#{nextRev} for '{item.DocPrName ?? item.DrawingPath}' (patch={patchId:N}).");
    }

    public ImageReviewActionOutcome ValidateFreshness(
        ImageReviewItem item,
        string liveSourceDocxSha256,
        string? liveMediaSha256,
        string actor)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item.Disposition != ImageReviewDisposition.Confirmed || item.ApprovalFingerprint is null)
        {
            return new ImageReviewActionOutcome(true, item, null, "Item is not currently in Confirmed state.");
        }

        bool drifted =
            !string.Equals(item.ApprovalFingerprint.SourceDocxSha256, liveSourceDocxSha256, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(item.ApprovalFingerprint.ExpectedMediaSha256, liveMediaSha256, StringComparison.OrdinalIgnoreCase);

        if (!drifted)
        {
            return new ImageReviewActionOutcome(true, item, null, "Image confirmation hashes match live source DOCX.");
        }

        Guid voidedId = item.ActivePatchId ?? item.Id;
        ImageReviewItem invalidated = item with
        {
            Disposition = ImageReviewDisposition.StaleInvalidated,
            ApprovalFingerprint = null
        };

        var audit = new AuditEventRecord(
            Id: Guid.NewGuid(),
            ProjectId: item.ProjectId,
            EntityId: voidedId,
            Action: "IMAGE_APPROVAL_STALE_INVALIDATED",
            Actor: actor,
            TimeUtc: DateTimeOffset.UtcNow,
            BeforeHash: item.ApprovalFingerprint.ExpectedMediaSha256,
            AfterHash: liveMediaSha256);

        return new ImageReviewActionOutcome(
            false,
            invalidated,
            audit,
            "Source DOCX or target media SHA-256 drifted; confirmation invalidated.");
    }

    public ImageReviewActionOutcome ReopenItem(ImageReviewItem item, string actor, string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item.IsBlocked)
        {
            return new ImageReviewActionOutcome(
                false,
                item,
                null,
                $"Blocked image '{item.DocPrName ?? item.DrawingPath}' cannot be reopened for automatic replacement.");
        }

        Guid voidedId = item.ActivePatchId ?? item.Id;
        ImageReviewItem reopened = item with
        {
            Disposition = ImageReviewDisposition.Reopened,
            ApprovalFingerprint = null,
            AfterPreview = item.AfterPreview is not null
                ? item.AfterPreview with { Label = "After (Reopened — Unconfirmed)" }
                : null
        };

        var audit = new AuditEventRecord(
            Id: Guid.NewGuid(),
            ProjectId: item.ProjectId,
            EntityId: voidedId,
            Action: "IMAGE_REVIEW_REOPENED",
            Actor: actor,
            TimeUtc: DateTimeOffset.UtcNow,
            BeforeHash: item.ApprovalFingerprint?.ReplacementImageSha256,
            AfterHash: reason);

        return new ImageReviewActionOutcome(
            true,
            reopened,
            audit,
            $"Reopened '{item.DocPrName ?? item.DrawingPath}' and voided confirmation ({voidedId:N}).");
    }

    public ImageReplaceExecutionResult ApplyConfirmedReplacements(ApplyImageReplacementsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var updated = new List<ImageReviewItem>(request.Items);
        var audits = new List<AuditEventRecord>();

        if (string.IsNullOrWhiteSpace(request.SourceDocxPath) || !File.Exists(request.SourceDocxPath))
        {
            return new ImageReplaceExecutionResult(
                BuildBlockedPatchResult(request.SourceDocxPath, [BlockReason.FileNotFound], [$"Source DOCX not found: '{request.SourceDocxPath}'."]),
                updated,
                audits,
                null);
        }

        if (request.Items.Any(i => i.Disposition == ImageReviewDisposition.StaleInvalidated))
        {
            return new ImageReplaceExecutionResult(
                BuildBlockedPatchResult(request.SourceDocxPath, [BlockReason.StaleLocator], ["Cannot apply replacements: one or more items are StaleInvalidated."]),
                updated,
                audits,
                null);
        }

        // Fail closed if any confirmed item is somehow flagged as blocked.
        ImageReviewItem? confirmedBlocked = request.Items.FirstOrDefault(i => i.Disposition == ImageReviewDisposition.Confirmed && i.IsBlocked);
        if (confirmedBlocked is not null)
        {
            BlockReason[] reasons = confirmedBlocked.BlockReasons.Select(b => b.BlockReason).Distinct().ToArray();
            return new ImageReplaceExecutionResult(
                BuildBlockedPatchResult(
                    request.SourceDocxPath,
                    reasons.Length > 0 ? reasons : [BlockReason.ProtectedBoundaryCrossed],
                    [$"Confirmed item '{confirmedBlocked.DrawingPath}' is unsupported/blocked."]),
                updated,
                audits,
                null);
        }

        List<int> confirmedIndices = [];
        for (int i = 0; i < updated.Count; i++)
        {
            if (updated[i].Disposition == ImageReviewDisposition.Confirmed && !updated[i].IsBlocked)
            {
                confirmedIndices.Add(i);
            }
        }

        if (confirmedIndices.Count == 0)
        {
            return new ImageReplaceExecutionResult(
                BuildBlockedPatchResult(
                    request.SourceDocxPath,
                    [BlockReason.RequiresManualConfirmation],
                    ["No confirmed image replacements ready to apply. Confirm at least one supported reference first."]),
                updated,
                audits,
                null);
        }

        // Re-read live inventory to verify hashes and build exact ReplaceImagePatches ONLY for confirmed items.
        DocxImageInventoryReport liveInventory = imageInventoryReader.ReadImages(request.SourceDocxPath);
        var imagePatches = new List<ReplaceImagePatch>(confirmedIndices.Count);

        foreach (int idx in confirmedIndices)
        {
            ImageReviewItem item = updated[idx];
            DrawingImageReference? liveDrawing = liveInventory.Drawings.FirstOrDefault(d =>
                string.Equals(d.DrawingPath, item.DrawingPath, StringComparison.Ordinal) &&
                d.DocPrId == item.DocPrId);

            if (liveDrawing is null)
            {
                updated[idx] = item with { Disposition = ImageReviewDisposition.StaleInvalidated, ApprovalFingerprint = null };
                return new ImageReplaceExecutionResult(
                    BuildBlockedPatchResult(
                        request.SourceDocxPath,
                        [BlockReason.StaleLocator],
                        [$"Confirmed drawing '{item.DrawingPath}' (docPrId={item.DocPrId}) no longer exists in source DOCX."]),
                    updated,
                    audits,
                    null);
            }

            if (item.ApprovalFingerprint is not null)
            {
                bool srcDrifted = !string.Equals(item.ApprovalFingerprint.SourceDocxSha256, liveInventory.FileSha256, StringComparison.OrdinalIgnoreCase);
                bool mediaDrifted = !string.Equals(item.ApprovalFingerprint.ExpectedMediaSha256, liveDrawing.MediaSha256, StringComparison.OrdinalIgnoreCase);
                if (srcDrifted || mediaDrifted)
                {
                    updated[idx] = item with { Disposition = ImageReviewDisposition.StaleInvalidated, ApprovalFingerprint = null };
                    return new ImageReplaceExecutionResult(
                        BuildBlockedPatchResult(
                            request.SourceDocxPath,
                            [BlockReason.ImageHashMismatch],
                            [$"Source/media hash drifted at '{item.DrawingPath}' since confirmation."]),
                        updated,
                        audits,
                        null);
                }

                if (string.IsNullOrWhiteSpace(item.ApprovalFingerprint.ReplacementImagePath) ||
                    !File.Exists(item.ApprovalFingerprint.ReplacementImagePath))
                {
                    return new ImageReplaceExecutionResult(
                        BuildBlockedPatchResult(
                            request.SourceDocxPath,
                            [BlockReason.FileNotFound],
                            [$"Replacement image not found: '{item.ApprovalFingerprint.ReplacementImagePath}'."]),
                        updated,
                        audits,
                        null);
                }

                string liveRepSha = hasher.ComputeSha256(item.ApprovalFingerprint.ReplacementImagePath);
                if (!string.Equals(liveRepSha, item.ApprovalFingerprint.ReplacementImageSha256, StringComparison.OrdinalIgnoreCase))
                {
                    updated[idx] = item with { Disposition = ImageReviewDisposition.StaleInvalidated, ApprovalFingerprint = null };
                    return new ImageReplaceExecutionResult(
                        BuildBlockedPatchResult(
                            request.SourceDocxPath,
                            [BlockReason.ImageHashMismatch],
                            [$"Staged replacement image file '{item.ApprovalFingerprint.ReplacementImagePath}' changed since confirmation."]),
                        updated,
                        audits,
                        null);
                }
            }

            string replacementPath = item.ApprovalFingerprint?.ReplacementImagePath ?? item.StagedReplacementPath ?? string.Empty;
            string expectedSha = item.ApprovalFingerprint?.ExpectedMediaSha256 ?? item.MediaSha256 ?? string.Empty;
            string? expectedRelId = item.ApprovalFingerprint?.ExpectedRelationshipId ?? item.EmbedRelationshipId;

            imagePatches.Add(new ReplaceImagePatch(
                PatchId: item.ActivePatchId ?? Guid.NewGuid(),
                Locator: new ImageLocator(
                    PartUri: item.PartUri,
                    DrawingPath: item.DrawingPath,
                    DocPrId: item.DocPrId,
                    ExpectedMediaSha256: expectedSha,
                    ExpectedRelationshipId: expectedRelId),
                ReplacementImagePath: replacementPath,
                PreserveExtent: item.PreserveExtent,
                PreserveCrop: item.PreserveCrop));
        }

        var plan = new PatchPlan(
            PlanId: Guid.NewGuid(),
            SourceDocxPath: request.SourceDocxPath,
            OutputDocxPath: request.OutputDocxPath,
            Mode: request.Mode,
            Patches: [],
            RevisionAuthor: request.Actor,
            RevisionTimestampUtc: DateTimeOffset.UtcNow,
            ReplaceImagePatches: imagePatches);

        PatchExecutionResult patchResult = applyPatchPlanUseCase.Execute(plan);
        ImageInventoryReviewSession? outputSession = null;

        if (patchResult.Succeeded && !string.IsNullOrWhiteSpace(patchResult.OutputDocxPath) && File.Exists(patchResult.OutputDocxPath))
        {
            outputSession = LoadInventoryForReview(request.ProjectId, patchResult.OutputDocxPath);

            foreach (int idx in confirmedIndices)
            {
                ImageReviewItem item = updated[idx];
                ImageReviewItem? appliedOutputItem = outputSession.Items.FirstOrDefault(o =>
                    string.Equals(o.DrawingPath, item.DrawingPath, StringComparison.Ordinal) &&
                    o.DocPrId == item.DocPrId);

                PatchItemOutcome? outcome = patchResult.ItemOutcomes.FirstOrDefault(o => o.PatchId == item.ActivePatchId);
                string applyMsg = outcome?.Message ?? "Copy-on-write replacement applied.";

                ImagePreviewMetadata? finalAfter = item.AfterPreview is not null && appliedOutputItem is not null
                    ? item.AfterPreview with
                    {
                        Label = "After (Applied Copy-on-Write)",
                        SourceUriOrPath = appliedOutputItem.TargetMediaPartUri ?? item.AfterPreview.SourceUriOrPath,
                        RelationshipId = appliedOutputItem.EmbedRelationshipId ?? item.AfterPreview.RelationshipId,
                        ExtentDisplay = appliedOutputItem.BeforePreview.ExtentDisplay,
                        CropDisplay = appliedOutputItem.BeforePreview.CropDisplay
                    }
                    : item.AfterPreview;

                updated[idx] = item with
                {
                    Disposition = ImageReviewDisposition.Applied,
                    AfterPreview = finalAfter,
                    LastApplyMessage = applyMsg
                };

                audits.Add(new AuditEventRecord(
                    Id: Guid.NewGuid(),
                    ProjectId: request.ProjectId,
                    EntityId: item.ActivePatchId ?? item.Id,
                    Action: "IMAGE_REPLACEMENT_APPLIED",
                    Actor: request.Actor,
                    TimeUtc: DateTimeOffset.UtcNow,
                    BeforeHash: item.MediaSha256,
                    AfterHash: appliedOutputItem?.MediaSha256 ?? item.ApprovalFingerprint?.ReplacementImageSha256));
            }
        }

        return new ImageReplaceExecutionResult(patchResult, updated, audits, outputSession);
    }

    private static ImageObjectKind DetermineObjectKind(
        DrawingImageReference d,
        SupplementalDrawingInfo? sup,
        bool isExternalRel,
        bool hasSupportedMediaType)
    {
        if (isExternalRel)
        {
            return ImageObjectKind.LinkedExternalImage;
        }
        if (sup?.IsChart == true)
        {
            return ImageObjectKind.ChartGraphic;
        }
        if (sup?.IsSmartArt == true)
        {
            return ImageObjectKind.SmartArtGraphic;
        }
        if (sup?.IsGrouped == true)
        {
            return ImageObjectKind.GroupedGraphic;
        }
        if (d.IsInsideTrackedRevision)
        {
            return ImageObjectKind.TrackedRevisionPicture;
        }
        if (d.Placement == DrawingPlacementKind.FloatingAnchor)
        {
            return ImageObjectKind.FloatingAnchorPicture;
        }
        if (!hasSupportedMediaType || string.IsNullOrWhiteSpace(d.TargetMediaPartUri))
        {
            return ImageObjectKind.UnsupportedFormat;
        }
        return ImageObjectKind.InlinePicture;
    }

    private static string BuildRelationshipSummary(
        string drawingPath,
        string displayName,
        string? relId,
        string? mediaTarget,
        int refCount,
        int siblingCount,
        IReadOnlyList<ImageBlockDetail> blockReasons)
    {
        string targetDisplay = string.IsNullOrWhiteSpace(mediaTarget) ? "(no raster media part)" : mediaTarget;
        string relDisplay = string.IsNullOrWhiteSpace(relId) ? "none" : relId;
        string sharedTag = siblingCount > 0 || refCount > 1
            ? $" (SHARED ×{Math.Max(refCount, siblingCount + 1)}: {siblingCount} other occurrence(s))"
            : " (unique reference)";

        string statusTag = blockReasons.Count > 0
            ? $" [BLOCKED: {string.Join(", ", blockReasons.Select(b => b.ReasonCode))}]"
            : string.Empty;

        return $"{drawingPath} ({displayName}) ──[{relDisplay}]──▶ {targetDisplay}{sharedTag}{statusTag}";
    }

    private static ImagePreviewMetadata BuildBeforePreviewForDrawing(
        DrawingImageReference d,
        MediaPartSummary? mediaSummary,
        byte[]? mediaBytes,
        RelEntry? relEntry)
    {
        string extentDisplay = FormatExtent(d.ExtentCx, d.ExtentCy);
        string cropDisplay = FormatCrop(d.SourceCrop);

        int? width = null;
        int? height = null;
        string formatLabel = FormatLabelFromContentType(d.MediaContentType);

        if (mediaBytes is not null &&
            TryInspectImageBytes(mediaBytes, out _, out string detectedFmt, out int? w, out int? h))
        {
            formatLabel = detectedFmt;
            width = w;
            height = h;
        }

        string sourceTarget = d.TargetMediaPartUri ?? relEntry?.Target ?? "(no media part)";
        return new ImagePreviewMetadata(
            Label: "Before (Current Target)",
            SourceUriOrPath: sourceTarget,
            ContentType: d.MediaContentType ?? "unknown",
            FormatLabel: formatLabel,
            PixelWidth: width,
            PixelHeight: height,
            ByteSize: mediaSummary?.ByteSize ?? mediaBytes?.LongLength ?? 0L,
            Sha256: d.MediaSha256 ?? string.Empty,
            ExtentDisplay: extentDisplay,
            CropDisplay: cropDisplay,
            RelationshipId: d.EmbedRelationshipId ?? d.LinkRelationshipId,
            CopyOnWriteNote: d.MediaReferenceCount > 1
                ? $"Shared by {d.MediaReferenceCount} drawings; replacement uses copy-on-write."
                : "Single reference in document.",
            PreviewBytes: mediaBytes);
    }

    private static string FormatExtent(long cx, long cy)
    {
        if (cx <= 0 && cy <= 0)
        {
            return "Unspecified";
        }
        double ptW = cx / 12700.0;
        double ptH = cy / 12700.0;
        return string.Create(CultureInfo.InvariantCulture, $"{ptW:0.#} pt × {ptH:0.#} pt ({cx} × {cy} EMU)");
    }

    private static string FormatCrop(ImageCropRect? crop)
    {
        if (crop is null)
        {
            return "None";
        }
        static string Pct(int? val) => val.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{val.Value / 1000.0:0.#}%")
            : "0%";
        return $"L:{Pct(crop.Left)} T:{Pct(crop.Top)} R:{Pct(crop.Right)} B:{Pct(crop.Bottom)}";
    }

    private static string FormatLabelFromContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return "Unknown";
        }
        return contentType.ToLowerInvariant() switch
        {
            "image/png" => "PNG",
            "image/jpeg" or "image/jpg" => "JPEG",
            "image/gif" => "GIF",
            "image/bmp" or "image/x-ms-bmp" => "BMP",
            "image/tiff" or "image/x-tiff" => "TIFF",
            "image/svg+xml" => "SVG (Unsupported)",
            "image/x-emf" => "EMF (Unsupported)",
            "image/x-wmf" => "WMF (Unsupported)",
            "image/webp" => "WEBP (Unsupported)",
            _ => contentType
        };
    }

    private static string GetExtensionForFormat(string formatLabel) => formatLabel.ToUpperInvariant() switch
    {
        "PNG" => "png",
        "JPEG" => "jpg",
        "GIF" => "gif",
        "BMP" => "bmp",
        "TIFF" => "tiff",
        _ => "bin"
    };

    private static bool IsSupportedRasterMedia(string? contentType, byte[]? mediaBytes)
    {
        if (!string.IsNullOrWhiteSpace(contentType) && !SupportedContentTypes.Contains(contentType))
        {
            return false;
        }
        if (mediaBytes is not null && mediaBytes.Length > 0)
        {
            return TryInspectImageBytes(mediaBytes, out _, out _, out _, out _);
        }
        return !string.IsNullOrWhiteSpace(contentType) && SupportedContentTypes.Contains(contentType);
    }

    private static PackageSupplementalData ReadPackageSupplementalData(string filePath)
    {
        var mediaBytes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var rels = new Dictionary<string, RelEntry>(StringComparer.Ordinal);
        var drawingsByPath = new Dictionary<string, SupplementalDrawingInfo>(StringComparer.Ordinal);
        var vmlPicts = new List<SupplementalVmlPictInfo>();

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new PackageSupplementalData(mediaBytes, rels, drawingsByPath, vmlPicts);
        }

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string norm = "/" + entry.FullName.Replace('\\', '/').TrimStart('/');
                if (norm.StartsWith("/word/media/", StringComparison.OrdinalIgnoreCase) ||
                    norm.StartsWith("/media/", StringComparison.OrdinalIgnoreCase))
                {
                    using Stream s = entry.Open();
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    mediaBytes[norm] = ms.ToArray();
                }
            }

            ZipArchiveEntry? relsEntry = archive.GetEntry("word/_rels/document.xml.rels");
            if (relsEntry is not null)
            {
                using Stream rs = relsEntry.Open();
                XDocument relDoc = XDocument.Load(rs, LoadOptions.None);
                foreach (XElement relEl in relDoc.Descendants().Where(e => e.Name.LocalName == "Relationship"))
                {
                    string? id = relEl.Attribute("Id")?.Value;
                    string? target = relEl.Attribute("Target")?.Value;
                    string? mode = relEl.Attribute("TargetMode")?.Value;
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        bool isExt = string.Equals(mode, "External", StringComparison.OrdinalIgnoreCase);
                        rels[id] = new RelEntry(id, target ?? string.Empty, isExt);
                    }
                }
            }

            ZipArchiveEntry? docEntry = archive.GetEntry("word/document.xml");
            if (docEntry is not null)
            {
                using Stream ds = docEntry.Open();
                XDocument doc = XDocument.Load(ds, LoadOptions.None);
                XElement? body = doc.Root?.Element(WNs + "body");
                if (body is not null)
                {
                    var blockPathByPara = MapBlockPaths(body);

                    int drawingOrd = 0;
                    foreach (XElement drawing in body.Descendants(WNs + "drawing"))
                    {
                        drawingOrd++;
                        string drawingPath = $"/w:document/w:body//w:drawing[{drawingOrd}]";
                        string? blockPath = FindContainingBlockPath(drawing, blockPathByPara);

                        bool isChart = drawing.Descendants(CNs + "chart").Any() ||
                                       drawing.Descendants(ANs + "graphicData")
                                           .Any(gd => gd.Attribute("uri")?.Value.Contains("/chart", StringComparison.OrdinalIgnoreCase) == true);

                        bool isSmartArt = drawing.Descendants(DgmNs + "relIds").Any() ||
                                          drawing.Descendants(ANs + "graphicData")
                                              .Any(gd => gd.Attribute("uri")?.Value.Contains("/diagram", StringComparison.OrdinalIgnoreCase) == true);

                        bool isGrouped = drawing.Descendants(WpgNs + "wgp").Any() ||
                                         drawing.Descendants(ANs + "grpSp").Any() ||
                                         drawing.Descendants(ANs + "graphicData")
                                             .Any(gd => gd.Attribute("uri")?.Value.Contains("wordprocessingGroup", StringComparison.OrdinalIgnoreCase) == true);

                        drawingsByPath[drawingPath] = new SupplementalDrawingInfo(
                            drawingPath,
                            blockPath,
                            isChart,
                            isSmartArt,
                            isGrouped);
                    }

                    int pictOrd = 0;
                    foreach (XElement pict in body.Descendants(WNs + "pict"))
                    {
                        pictOrd++;
                        string pictPath = $"/w:document/w:body//w:pict[{pictOrd}]";
                        string? blockPath = FindContainingBlockPath(pict, blockPathByPara);

                        XElement? imgData = pict.Descendants().FirstOrDefault(e => e.Name.LocalName == "imagedata");
                        string? relId = imgData?.Attribute(RNs + "id")?.Value ??
                                        imgData?.Attribute(ONs + "relid")?.Value ??
                                        imgData?.Attribute(RNs + "pict")?.Value;

                        XElement? shape = pict.Descendants().FirstOrDefault(e => e.Name.LocalName is "shape" or "rect" or "oval" or "roundrect");
                        string? shapeName = shape?.Attribute("alt")?.Value ??
                                            shape?.Attribute("id")?.Value ??
                                            shape?.Attribute(ONs + "spid")?.Value;

                        bool isGrouped = pict.Descendants(VNs + "group").Any() ||
                                         pict.Ancestors(VNs + "group").Any();

                        vmlPicts.Add(new SupplementalVmlPictInfo(
                            pictPath,
                            blockPath,
                            relId,
                            shapeName,
                            isGrouped));
                    }
                }
            }
        }
        catch (InvalidDataException)
        {
            // If a test mocks IImageInventoryReader with a non-ZIP placeholder path, fall back cleanly.
        }

        return new PackageSupplementalData(mediaBytes, rels, drawingsByPath, vmlPicts);
    }

    private static Dictionary<XElement, string> MapBlockPaths(XElement body)
    {
        var map = new Dictionary<XElement, string>();
        int pOrd = 0;
        int tblOrd = 0;

        foreach (XElement child in body.Elements())
        {
            if (child.Name == WNs + "p")
            {
                pOrd++;
                map[child] = $"/w:document/w:body/w:p[{pOrd}]";
            }
            else if (child.Name == WNs + "tbl")
            {
                tblOrd++;
                string tblPath = $"/w:document/w:body/w:tbl[{tblOrd}]";
                int rowIdx = 0;
                foreach (XElement row in child.Elements(WNs + "tr"))
                {
                    int colIdx = 0;
                    foreach (XElement cell in row.Elements(WNs + "tc"))
                    {
                        int cellParaOrd = 0;
                        foreach (XElement cp in cell.Elements(WNs + "p"))
                        {
                            cellParaOrd++;
                            map[cp] = $"{tblPath}/w:tr[{rowIdx + 1}]/w:tc[{colIdx + 1}]/w:p[{cellParaOrd}]";
                        }
                        colIdx++;
                    }
                    rowIdx++;
                }
            }
        }

        return map;
    }

    private static string? FindContainingBlockPath(XElement el, Dictionary<XElement, string> blockPaths)
    {
        foreach (XElement anc in el.Ancestors())
        {
            if (anc.Name == WNs + "p" && blockPaths.TryGetValue(anc, out string? path))
            {
                return path;
            }
        }
        return null;
    }

    private static string NormalizeRelTarget(string target)
    {
        string trimmed = target.Replace('\\', '/').TrimStart('/');
        if (trimmed.StartsWith("word/", StringComparison.OrdinalIgnoreCase))
        {
            return "/" + trimmed;
        }
        return "/word/" + trimmed;
    }

    public static bool TryInspectImageBytes(
        byte[] bytes,
        out string contentType,
        out string formatLabel,
        out int? pixelWidth,
        out int? pixelHeight)
    {
        contentType = string.Empty;
        formatLabel = string.Empty;
        pixelWidth = null;
        pixelHeight = null;

        if (bytes is null || bytes.Length < 4)
        {
            return false;
        }

        // PNG: 89 50 4E 47 0D 0A 1A 0A + IHDR
        if (bytes.Length >= 24 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            contentType = "image/png";
            formatLabel = "PNG";
            if (bytes[12] == (byte)'I' && bytes[13] == (byte)'H' && bytes[14] == (byte)'D' && bytes[15] == (byte)'R')
            {
                pixelWidth = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4));
                pixelHeight = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4));
            }
            return true;
        }

        // JPEG: FF D8 FF
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            contentType = "image/jpeg";
            formatLabel = "JPEG";
            TryParseJpegDimensions(bytes, out pixelWidth, out pixelHeight);
            return true;
        }

        // GIF: GIF87a / GIF89a
        if (bytes.Length >= 10 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x38)
        {
            contentType = "image/gif";
            formatLabel = "GIF";
            pixelWidth = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(6, 2));
            pixelHeight = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8, 2));
            return true;
        }

        // BMP: BM
        if (bytes.Length >= 26 && bytes[0] == 0x42 && bytes[1] == 0x4D)
        {
            contentType = "image/bmp";
            formatLabel = "BMP";
            int dibSize = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(14, 4));
            if (dibSize >= 40)
            {
                pixelWidth = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(18, 4));
                pixelHeight = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(22, 4)));
            }
            else if (dibSize == 12 && bytes.Length >= 22)
            {
                pixelWidth = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(18, 2));
                pixelHeight = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(20, 2));
            }
            return true;
        }

        // TIFF: II*\0 or MM\0*
        if (bytes.Length >= 4 &&
            ((bytes[0] == 0x49 && bytes[1] == 0x49 && bytes[2] == 0x2A && bytes[3] == 0x00) ||
             (bytes[0] == 0x4D && bytes[1] == 0x4D && bytes[2] == 0x00 && bytes[3] == 0x2A)))
        {
            contentType = "image/tiff";
            formatLabel = "TIFF";
            return true;
        }

        return false;
    }

    private static void TryParseJpegDimensions(byte[] bytes, out int? width, out int? height)
    {
        width = null;
        height = null;
        int pos = 2;
        while (pos + 3 < bytes.Length)
        {
            if (bytes[pos] != 0xFF)
            {
                pos++;
                continue;
            }
            while (pos < bytes.Length && bytes[pos] == 0xFF)
            {
                pos++;
            }
            if (pos >= bytes.Length)
            {
                break;
            }
            byte marker = bytes[pos++];
            if (marker == 0xD8 || marker == 0xD9 || marker == 0x00 || (marker >= 0xD0 && marker <= 0xD7))
            {
                continue;
            }
            if (pos + 2 > bytes.Length)
            {
                break;
            }
            int segLen = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(pos, 2));
            if (segLen < 2 || pos + segLen > bytes.Length)
            {
                break;
            }
            bool isSof = marker is (>= 0xC0 and <= 0xC3) or (>= 0xC5 and <= 0xC7) or (>= 0xC9 and <= 0xCB) or (>= 0xCD and <= 0xCF);
            if (isSof && segLen >= 7)
            {
                height = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(pos + 3, 2));
                width = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(pos + 5, 2));
                return;
            }
            pos += segLen;
        }
    }

    private static PatchExecutionResult BuildBlockedPatchResult(
        string sourceDocxPath,
        IReadOnlyList<BlockReason> reasons,
        IReadOnlyList<string> errors) =>
        new(
            Succeeded: false,
            Status: "BLOCKED",
            SourceDocxPath: sourceDocxPath,
            SourcePreSha256: string.Empty,
            SourcePostSha256: string.Empty,
            OutputDocxPath: null,
            OutputSha256: null,
            AnyTargetXmlModified: false,
            ItemOutcomes: [],
            PartHashes: [],
            BaselineSdkErrors: [],
            PostPatchSdkErrors: [],
            NewSdkErrors: [],
            BlockReasons: reasons.Distinct().ToArray(),
            Errors: errors.Distinct().ToArray());
}
