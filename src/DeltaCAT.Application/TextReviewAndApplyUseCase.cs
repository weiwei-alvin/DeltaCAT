using System.Security.Cryptography;
using System.Text;
using DeltaCAT.Domain;

namespace DeltaCAT.Application;

public interface IReviewRepository
{
    void SaveReviewState(Guid projectId, IEnumerable<TextReviewItem> items, IEnumerable<AuditEventRecord> audits);
    IReadOnlyList<TextReviewItem> GetReviewItems(Guid projectId);
    IReadOnlyList<AuditEventRecord> GetAuditEvents(Guid projectId);
}

public sealed record ReviewActionOutcome(
    bool Succeeded,
    TextReviewItem Item,
    AuditEventRecord? AuditEvent,
    string Message);

public sealed record ApplyReviewDraftsRequest(
    Guid ProjectId,
    string SourceDocxPath,
    string OutputDocxPath,
    OutputMode Mode,
    IReadOnlyList<TextReviewItem> Items,
    string Actor,
    IReadOnlySet<string>? AllowedMutatedPartUris = null);

public sealed record ReviewApplyExecutionResult(
    TransactionalExportResult ExportResult,
    IReadOnlyList<TextReviewItem> UpdatedItems,
    IReadOnlyList<AuditEventRecord> AuditEvents);

public sealed class TextReviewAndApplyUseCase(
    IFileHasher hasher,
    IDocxInventoryReader inventoryReader,
    TransactionalExportUseCase exportUseCase)
{
    public TextReviewItem CreateReviewItem(
        Guid projectId,
        Guid diffId,
        ReviewOperationKind operationKind,
        string structuralPath,
        string sourceZhText,
        string oldEnText,
        string suggestedEnText,
        double confidence,
        bool isLowConfidence,
        bool isBlocked = false,
        BlockReason blockReason = BlockReason.None,
        string? blockMessage = null,
        InsertPosition? insertPosition = null,
        bool inheritStyle = true,
        bool inheritNumbering = true)
    {
        bool requiresManual = isLowConfidence && !isBlocked;
        ReviewDisposition disposition = isBlocked
            ? ReviewDisposition.Blocked
            : (requiresManual ? ReviewDisposition.NeedsManualInput : ReviewDisposition.Pending);
        PatchLifecycleStatus patchStatus = isBlocked ? PatchLifecycleStatus.Blocked : PatchLifecycleStatus.Pending;

        PatchPreview preview = BuildPreview(operationKind, oldEnText, suggestedEnText, structuralPath, insertPosition);

        return new TextReviewItem(
            Id: Guid.NewGuid(),
            ProjectId: projectId,
            DiffId: diffId,
            OperationKind: operationKind,
            StructuralPath: structuralPath,
            SourceZhText: sourceZhText,
            OldEnText: oldEnText,
            SuggestedEnText: suggestedEnText,
            Confidence: confidence,
            RequiresManualInput: requiresManual,
            IsLowConfidence: isLowConfidence,
            IsBlocked: isBlocked,
            BlockReason: blockReason,
            BlockMessage: blockMessage,
            Disposition: disposition,
            RevisionNo: 0,
            PatchStatus: patchStatus,
            ActivePatchId: null,
            ApprovalFingerprint: null,
            Preview: preview,
            InsertPosition: insertPosition,
            InheritStyle: inheritStyle,
            InheritNumbering: inheritNumbering);
    }

    public PatchPreview BuildPreview(
        ReviewOperationKind op,
        string oldText,
        string newText,
        string structuralPath,
        InsertPosition? insertPosition = null)
    {
        string safeOld = oldText ?? string.Empty;
        string safeNew = newText ?? string.Empty;

        return op switch
        {
            ReviewOperationKind.Modify => new PatchPreview(
                RedlinePreviewSummary: $"Redline (#FF0000): replace \"{safeOld}\" -> [RED FF0000] \"{safeNew}\" at {structuralPath}",
                TrackRevisionsPreviewSummary: $"TrackRevisions: <w:del>{safeOld}</w:del><w:ins>{safeNew}</w:ins> at {structuralPath}",
                OldText: safeOld,
                NewText: safeNew,
                TargetColorHex: "FF0000"),
            ReviewOperationKind.InsertBlock => new PatchPreview(
                RedlinePreviewSummary: $"Redline (#FF0000): insert {insertPosition ?? InsertPosition.After} {structuralPath} -> [RED FF0000] \"{safeNew}\"",
                TrackRevisionsPreviewSummary: $"TrackRevisions: <w:ins>{safeNew}</w:ins> ({insertPosition ?? InsertPosition.After} {structuralPath})",
                OldText: string.Empty,
                NewText: safeNew,
                TargetColorHex: "FF0000"),
            ReviewOperationKind.DeleteBlock => new PatchPreview(
                RedlinePreviewSummary: $"Redline: remove \"{safeOld}\" at {structuralPath} (adjacent blocks untouched)",
                TrackRevisionsPreviewSummary: $"TrackRevisions: <w:del>{safeOld}</w:del> at {structuralPath}",
                OldText: safeOld,
                NewText: string.Empty,
                TargetColorHex: "FF0000"),
            _ => new PatchPreview(string.Empty, string.Empty, safeOld, safeNew, "FF0000")
        };
    }

    public ReviewActionOutcome ApproveItem(
        TextReviewItem item,
        string? manualOrEditedEnText,
        string actor,
        string sourceHash,
        string oldTargetHash)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item.IsBlocked)
        {
            return new ReviewActionOutcome(false, item, null, $"Item is blocked ({item.BlockReason}): cannot approve.");
        }

        if ((item.IsLowConfidence || item.RequiresManualInput) && string.IsNullOrWhiteSpace(manualOrEditedEnText))
        {
            return new ReviewActionOutcome(
                false,
                item with { Disposition = ReviewDisposition.NeedsManualInput },
                null,
                "Low-confidence item requires explicit manual translator input before approval.");
        }

        string effectiveTarget = manualOrEditedEnText is not null
            ? manualOrEditedEnText
            : item.SuggestedEnText;

        string approvedTextHash = ComputeUtf8Sha256(effectiveTarget);
        var fingerprint = new ApprovalFingerprint(sourceHash, oldTargetHash, approvedTextHash);
        Guid patchId = Guid.NewGuid();
        int nextRev = item.RevisionNo + 1;
        PatchPreview preview = BuildPreview(item.OperationKind, item.OldEnText, effectiveTarget, item.StructuralPath, item.InsertPosition);

        TextReviewItem approved = item with
        {
            SuggestedEnText = effectiveTarget,
            Disposition = ReviewDisposition.Approved,
            RevisionNo = nextRev,
            PatchStatus = PatchLifecycleStatus.Approved,
            ActivePatchId = patchId,
            ApprovalFingerprint = fingerprint,
            Preview = preview
        };

        var audit = new AuditEventRecord(
            Id: Guid.NewGuid(),
            ProjectId: item.ProjectId,
            EntityId: patchId,
            Action: "REVIEW_APPROVED",
            Actor: actor,
            TimeUtc: DateTimeOffset.UtcNow,
            BeforeHash: oldTargetHash,
            AfterHash: approvedTextHash);

        return new ReviewActionOutcome(true, approved, audit, $"Approved rev#{nextRev} (patch={patchId:N}).");
    }

    public ReviewActionOutcome ValidateFreshness(
        TextReviewItem item,
        string liveSourceHash,
        string liveOldTargetHash,
        string actor)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Disposition != ReviewDisposition.Approved || item.ApprovalFingerprint is null)
        {
            return new ReviewActionOutcome(true, item, null, "Item not currently in Approved state.");
        }

        bool stale = !string.Equals(item.ApprovalFingerprint.SourceHash, liveSourceHash, StringComparison.Ordinal) ||
                     !string.Equals(item.ApprovalFingerprint.OldTargetHash, liveOldTargetHash, StringComparison.Ordinal);
        if (!stale)
        {
            return new ReviewActionOutcome(true, item, null, "Approval hashes match current source and target.");
        }

        Guid voidedId = item.ActivePatchId ?? item.Id;
        TextReviewItem invalidated = item with
        {
            Disposition = ReviewDisposition.StaleInvalidated,
            PatchStatus = PatchLifecycleStatus.Voided,
            ApprovalFingerprint = null
        };

        var audit = new AuditEventRecord(
            Id: Guid.NewGuid(),
            ProjectId: item.ProjectId,
            EntityId: voidedId,
            Action: "APPROVAL_STALE_INVALIDATED",
            Actor: actor,
            TimeUtc: DateTimeOffset.UtcNow,
            BeforeHash: item.ApprovalFingerprint.OldTargetHash,
            AfterHash: liveOldTargetHash);

        return new ReviewActionOutcome(false, invalidated, audit, "Upstream source or target changed; approval invalidated and patch voided.");
    }

    public ReviewActionOutcome ReopenItem(TextReviewItem item, string actor, string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        Guid voidedEntity = item.ActivePatchId ?? item.Id;

        TextReviewItem reopened = item with
        {
            Disposition = ReviewDisposition.Reopened,
            PatchStatus = PatchLifecycleStatus.Voided,
            ApprovalFingerprint = null
        };

        var audit = new AuditEventRecord(
            Id: Guid.NewGuid(),
            ProjectId: item.ProjectId,
            EntityId: voidedEntity,
            Action: "REVIEW_REOPENED_PATCH_VOIDED",
            Actor: actor,
            TimeUtc: DateTimeOffset.UtcNow,
            BeforeHash: item.ApprovalFingerprint?.ApprovedTargetTextHash,
            AfterHash: reason);

        return new ReviewActionOutcome(true, reopened, audit, $"Reopened item and voided old patch ({voidedEntity:N}).");
    }

    public ReviewApplyExecutionResult ApplyApprovedDrafts(ApplyReviewDraftsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var updated = new List<TextReviewItem>(request.Items);
        var audits = new List<AuditEventRecord>();

        if (request.Items.Any(i => i.Disposition == ReviewDisposition.StaleInvalidated))
        {
            var staleRes = new TransactionalExportResult(
                false, "BLOCKED", request.OutputDocxPath, string.Empty, true,
                string.Empty, string.Empty, null, 0, [],
                [BlockReason.StaleLocator], ["Cannot apply draft: one or more items are StaleInvalidated."]);
            return new ReviewApplyExecutionResult(staleRes, updated, audits);
        }

        List<TextReviewItem> approved = request.Items
            .Where(i => i.Disposition == ReviewDisposition.Approved && !i.IsBlocked)
            .ToList();

        if (approved.Count == 0)
        {
            var emptyRes = new TransactionalExportResult(
                false, "BLOCKED", request.OutputDocxPath, string.Empty, true,
                string.Empty, string.Empty, null, 0, [],
                [BlockReason.RequiresManualConfirmation], ["No approved review items ready to apply."]);
            return new ReviewApplyExecutionResult(emptyRes, updated, audits);
        }

        DocxStructureInventory srcInv = inventoryReader.ReadInventory(request.SourceDocxPath);
        var blockByPath = srcInv.MainBodyBlocks.ToDictionary(b => b.StructuralPath, b => b, StringComparer.Ordinal);

        var textPatches = new List<ReplaceTextPatch>();
        var insertPatches = new List<InsertBlockPatch>();
        var deletePatches = new List<DeleteBlockPatch>();

        foreach (TextReviewItem item in approved)
        {
            if (!blockByPath.TryGetValue(item.StructuralPath, out DocxBlock? targetBlock))
            {
                var missingRes = new TransactionalExportResult(
                    false, "BLOCKED", request.OutputDocxPath, string.Empty, true,
                    srcInv.FileSha256, srcInv.FileSha256, null, 0, [],
                    [BlockReason.StaleLocator], [$"Target structural path '{item.StructuralPath}' missing from source DOCX."]);
                return new ReviewApplyExecutionResult(missingRes, updated, audits);
            }

            if (item.ApprovalFingerprint is not null &&
                !string.Equals(item.ApprovalFingerprint.OldTargetHash, targetBlock.TextHash, StringComparison.Ordinal))
            {
                var driftRes = new TransactionalExportResult(
                    false, "BLOCKED", request.OutputDocxPath, string.Empty, true,
                    srcInv.FileSha256, srcInv.FileSha256, null, 0, [],
                    [BlockReason.StaleLocator], [$"Target hash drifted at '{item.StructuralPath}'."]);
                return new ReviewApplyExecutionResult(driftRes, updated, audits);
            }

            var locator = new BlockLocator("/word/document.xml", targetBlock.StructuralPath, targetBlock.TextHash, targetBlock.ContextHash);
            Guid patchId = item.ActivePatchId ?? Guid.NewGuid();

            switch (item.OperationKind)
            {
                case ReviewOperationKind.Modify:
                    textPatches.Add(new ReplaceTextPatch(
                        patchId,
                        locator,
                        0,
                        targetBlock.Text.Length,
                        targetBlock.Text,
                        item.SuggestedEnText));
                    break;
                case ReviewOperationKind.InsertBlock:
                    insertPatches.Add(new InsertBlockPatch(
                        patchId,
                        locator,
                        item.InsertPosition ?? InsertPosition.After,
                        item.SuggestedEnText,
                        item.InheritStyle,
                        item.InheritNumbering));
                    break;
                case ReviewOperationKind.DeleteBlock:
                    deletePatches.Add(new DeleteBlockPatch(
                        patchId,
                        locator,
                        targetBlock.Text));
                    break;
            }
        }

        var plan = new PatchPlan(
            PlanId: Guid.NewGuid(),
            SourceDocxPath: request.SourceDocxPath,
            OutputDocxPath: request.OutputDocxPath,
            Mode: request.Mode,
            Patches: textPatches,
            RevisionAuthor: request.Actor,
            RevisionTimestampUtc: DateTimeOffset.UtcNow,
            InsertBlocks: insertPatches,
            DeleteBlocks: deletePatches);

        string srcSha = hasher.ComputeSha256(request.SourceDocxPath);
        TransactionalExportResult exportRes = exportUseCase.Execute(new TransactionalExportRequest(
            Plan: plan,
            DestinationPath: request.OutputDocxPath,
            ExpectedSourceSha256: srcSha,
            AllowedMutatedPartUris: request.AllowedMutatedPartUris));

        if (exportRes.Succeeded)
        {
            for (int i = 0; i < updated.Count; i++)
            {
                if (updated[i].Disposition == ReviewDisposition.Approved && !updated[i].IsBlocked)
                {
                    updated[i] = updated[i] with
                    {
                        Disposition = ReviewDisposition.Applied,
                        PatchStatus = PatchLifecycleStatus.Applied
                    };
                    audits.Add(new AuditEventRecord(
                        Guid.NewGuid(),
                        request.ProjectId,
                        updated[i].ActivePatchId ?? updated[i].Id,
                        request.Mode == OutputMode.Redline ? "DRAFT_APPLIED_REDLINE" : "DRAFT_APPLIED_TRACKED",
                        request.Actor,
                        DateTimeOffset.UtcNow,
                        srcSha,
                        exportRes.PublishedSha256));
                }
            }
        }

        return new ReviewApplyExecutionResult(exportRes, updated, audits);
    }

    private static string ComputeUtf8Sha256(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
