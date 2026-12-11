using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Tests;

public sealed class TextReviewAndApplyTests : IDisposable
{
    private readonly string _rootDir;
    private readonly Sha256FileHasher _hasher = new();

    public TextReviewAndApplyTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"deltacat-t14-tdd-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_rootDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    private TextReviewAndApplyUseCase BuildUseCase()
    {
        var safety = new DocxSafetyInspector();
        var invReader = new OpenXmlDocxInventoryReader(safety, _hasher);
        var projector = new OpenXmlRevisionProjector(safety, _hasher);
        var redlineApply = new ApplyPatchPlanUseCase(_hasher, safety, new OpenXmlRedlinePatcher(safety, _hasher));
        var trackedApply = new ApplyPatchPlanUseCase(_hasher, safety, new OpenXmlTrackedRevisionPatcher(safety, _hasher));
        var exporter = new TransactionalExportUseCase(_hasher, safety, invReader, projector, redlineApply, trackedApply);
        return new TextReviewAndApplyUseCase(_hasher, invReader, exporter);
    }

    [Fact]
    public void LowConfidenceBlocking_StaleInvalidation_AndReopenVoidPatch_PersistSqliteAuditTrail()
    {
        string s10Dir = Path.Combine(_rootDir, "s10");
        SyntheticFixtureGenerator.GenerateS10Fixtures(s10Dir);
        string wsDir = Path.Combine(_rootDir, "ws-review");

        var safety = new DocxSafetyInspector();
        var repo = new LocalProjectRepository();
        var creator = new CreateProjectAndRegisterSourcesUseCase(_hasher, safety, repo);
        ProjectCreationResult created = creator.Execute(new CreateProjectRequest(
            wsDir,
            "T14-Review-Audit",
            [new DocumentInput("old_en", Path.Combine(s10Dir, "old_en.docx"))]));
        Assert.True(created.Succeeded);
        Guid projectId = created.Manifest!.ProjectId;

        TextReviewAndApplyUseCase useCase = BuildUseCase();
        var audits = new List<AuditEventRecord>();

        // 1. Low-confidence item MUST require explicit manual input before approval.
        TextReviewItem lowConf = useCase.CreateReviewItem(
            projectId,
            Guid.NewGuid(),
            ReviewOperationKind.Modify,
            "/w:document/w:body/w:p[2]",
            "供應鏈風險揭露更新。",
            "Supply chain risks remain stable.",
            suggestedEnText: "Supply chain risks updated.",
            confidence: 0.62,
            isLowConfidence: true);

        Assert.Equal(ReviewDisposition.NeedsManualInput, lowConf.Disposition);
        Assert.True(lowConf.RequiresManualInput);

        // Attempting to approve without explicit manual edit MUST stay unapproved/blocked.
        var noManualRes = useCase.ApproveItem(lowConf, manualOrEditedEnText: null, actor: "translator-1", sourceHash: "src-h1", oldTargetHash: "old-h1");
        Assert.False(noManualRes.Succeeded);
        Assert.Equal(ReviewDisposition.NeedsManualInput, noManualRes.Item.Disposition);

        // Explicit manual translation succeeds and binds hashes.
        var approvedRes = useCase.ApproveItem(lowConf, "Supply chain resilience disclosure updated.", "translator-1", "src-h1", "old-h1");
        Assert.True(approvedRes.Succeeded);
        Assert.Equal(ReviewDisposition.Approved, approvedRes.Item.Disposition);
        Assert.Equal(PatchLifecycleStatus.Approved, approvedRes.Item.PatchStatus);
        Assert.NotNull(approvedRes.Item.ApprovalFingerprint);
        audits.Add(approvedRes.AuditEvent!);

        // Preview shows Redline FF0000 and TrackRevisions w:ins/w:del.
        Assert.Contains("FF0000", approvedRes.Item.Preview.RedlinePreviewSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("w:ins", approvedRes.Item.Preview.TrackRevisionsPreviewSummary, StringComparison.OrdinalIgnoreCase);

        // 2. Upstream source hash change MUST invalidate approval as StaleInvalidated and void patch.
        var staleCheck = useCase.ValidateFreshness(approvedRes.Item, liveSourceHash: "src-h2-changed", liveOldTargetHash: "old-h1", actor: "system");
        Assert.Equal(ReviewDisposition.StaleInvalidated, staleCheck.Item.Disposition);
        Assert.Equal(PatchLifecycleStatus.Voided, staleCheck.Item.PatchStatus);
        audits.Add(staleCheck.AuditEvent!);

        // 3. Re-approve and then Reopen -> voids old patch and logs audit event.
        var reapproved = useCase.ApproveItem(staleCheck.Item, "Supply chain resilience disclosure v2.", "translator-1", "src-h2-changed", "old-h1");
        Assert.True(reapproved.Succeeded);
        Guid oldPatchId = reapproved.Item.ActivePatchId!.Value;
        audits.Add(reapproved.AuditEvent!);

        var reopened = useCase.ReopenItem(reapproved.Item, "translator-1", "Re-evaluating wording");
        Assert.Equal(ReviewDisposition.Reopened, reopened.Item.Disposition);
        Assert.Equal(PatchLifecycleStatus.Voided, reopened.Item.PatchStatus);
        Assert.Null(reopened.Item.ApprovalFingerprint);
        Assert.Equal(oldPatchId, reopened.AuditEvent!.EntityId);
        audits.Add(reopened.AuditEvent);

        // Persist into SQLite with foreign_keys=ON.
        repo.SaveReviewState(projectId, [reopened.Item], audits);
        IReadOnlyList<TextReviewItem> loadedItems = repo.GetReviewItems(projectId);
        Assert.Single(loadedItems);
        Assert.Equal(ReviewDisposition.Reopened, loadedItems[0].Disposition);
        Assert.Equal(PatchLifecycleStatus.Voided, loadedItems[0].PatchStatus);

        IReadOnlyList<AuditEventRecord> loadedAudits = repo.GetAuditEvents(projectId);
        Assert.Contains(loadedAudits, a => a.Action == "APPROVAL_STALE_INVALIDATED");
        Assert.Contains(loadedAudits, a => a.Action == "REVIEW_REOPENED_PATCH_VOIDED");
    }

    [Fact]
    public void ApplyApprovedDrafts_OnS05_ProducesValidRedlineAndTrackedOutputs_WithoutTouchingAdjacentParagraphs()
    {
        string s05Dir = Path.Combine(_rootDir, "s05");
        var hashes = SyntheticFixtureGenerator.GenerateS05Fixtures(s05Dir);
        string srcEn = Path.Combine(s05Dir, "old_en.docx");

        var safety = new DocxSafetyInspector();
        var invReader = new OpenXmlDocxInventoryReader(safety, _hasher);
        DocxStructureInventory inv = invReader.ReadInventory(srcEn);
        DocxBlock p2 = inv.MainBodyBlocks[1];
        DocxBlock p3 = inv.MainBodyBlocks[2];
        DocxBlock p4 = inv.MainBodyBlocks[3]; // Adjacent Third numbered item preserved!
        DocxBlock p9 = inv.MainBodyBlocks[8];

        Guid projectId = Guid.NewGuid();
        TextReviewAndApplyUseCase useCase = BuildUseCase();

        // Approve: Insert after p2, Delete p3, Modify p9
        var ins = useCase.CreateReviewItem(
            projectId, Guid.NewGuid(), ReviewOperationKind.InsertBlock, p2.StructuralPath,
            "新增編號項目。", "", "Inserted numbered item.", 0.96, false, insertPosition: InsertPosition.After, inheritNumbering: true);
        var del = useCase.CreateReviewItem(
            projectId, Guid.NewGuid(), ReviewOperationKind.DeleteBlock, p3.StructuralPath,
            "刪除第二條。", p3.Text, "", 0.95, false);
        var mod = useCase.CreateReviewItem(
            projectId, Guid.NewGuid(), ReviewOperationKind.Modify, p9.StructuralPath,
            "更新結尾段落。", p9.Text, "Final preserved paragraph (reviewed).", 0.97, false);

        var approvedItems = new List<TextReviewItem>
        {
            useCase.ApproveItem(ins, "Inserted numbered item.", "translator", "zh-ins", p2.TextHash).Item,
            useCase.ApproveItem(del, "", "translator", "zh-del", p3.TextHash).Item,
            useCase.ApproveItem(mod, "Final preserved paragraph (reviewed).", "translator", "zh-mod", p9.TextHash).Item
        };

        string redlineOut = Path.Combine(_rootDir, "s05-review-redline.docx");
        string trackedOut = Path.Combine(_rootDir, "s05-review-tracked.docx");

        ReviewApplyExecutionResult redlineRes = useCase.ApplyApprovedDrafts(new ApplyReviewDraftsRequest(
            projectId, srcEn, redlineOut, OutputMode.Redline, approvedItems, "translator"));
        Assert.True(redlineRes.ExportResult.Succeeded, string.Join("; ", redlineRes.ExportResult.Errors));
        Assert.Equal(0, redlineRes.ExportResult.ValidationNewErrorCount);

        DocxStructureInventory redInv = invReader.ReadInventory(redlineOut);
        Assert.Contains(redInv.MainBodyBlocks, b => b.Text == "Inserted numbered item.");
        Assert.DoesNotContain(redInv.MainBodyBlocks, b => b.Text == p3.Text);
        Assert.Contains(redInv.MainBodyBlocks, b => b.Text == p4.Text); // Adjacent paragraph untouched!
        Assert.Contains(redInv.MainBodyBlocks, b => b.Text == "Final preserved paragraph (reviewed).");

        ReviewApplyExecutionResult trackedRes = useCase.ApplyApprovedDrafts(new ApplyReviewDraftsRequest(
            projectId, srcEn, trackedOut, OutputMode.TrackRevisions, approvedItems, "translator"));
        Assert.True(trackedRes.ExportResult.Succeeded, string.Join("; ", trackedRes.ExportResult.Errors));
        Assert.Equal(0, trackedRes.ExportResult.ValidationNewErrorCount);

        var projector = new OpenXmlRevisionProjector(safety, _hasher);
        RevisionProjectionResult proj = projector.ProjectRevisions(trackedOut);
        string acceptedText = string.Join("\n", proj.Blocks.Select(b => b.LatestText));
        string rejectedText = string.Join("\n", proj.Blocks.Select(b => b.OriginalText));

        Assert.Contains("Inserted numbered item.", acceptedText, StringComparison.Ordinal);
        Assert.DoesNotContain(p3.Text, acceptedText, StringComparison.Ordinal);
        Assert.Contains("Final preserved paragraph (reviewed).", acceptedText, StringComparison.Ordinal);

        Assert.DoesNotContain("Inserted numbered item.", rejectedText, StringComparison.Ordinal);
        Assert.Contains(p3.Text, rejectedText, StringComparison.Ordinal);
        Assert.Contains(p9.Text, rejectedText, StringComparison.Ordinal);

        Assert.Equal(hashes["old_en.docx"], _hasher.ComputeSha256(srcEn));
    }
}
