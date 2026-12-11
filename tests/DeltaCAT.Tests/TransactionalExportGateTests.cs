using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Tests;

public sealed class TransactionalExportGateTests : IDisposable
{
    private readonly string _rootDir;
    private readonly Sha256FileHasher _hasher = new();

    public TransactionalExportGateTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"deltacat-p009-tdd-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_rootDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    private TransactionalExportUseCase BuildExportUseCase()
    {
        var safety = new DocxSafetyInspector();
        var invReader = new OpenXmlDocxInventoryReader(safety, _hasher);
        var projector = new OpenXmlRevisionProjector(safety, _hasher);
        var redlineApply = new ApplyPatchPlanUseCase(_hasher, safety, new OpenXmlRedlinePatcher(safety, _hasher));
        var trackedApply = new ApplyPatchPlanUseCase(_hasher, safety, new OpenXmlTrackedRevisionPatcher(safety, _hasher));
        return new TransactionalExportUseCase(_hasher, safety, invReader, projector, redlineApply, trackedApply);
    }

    private static PatchPlan BuildNumericRedlineOrTrackedPlan(
        string srcDocx,
        string placeholderOut,
        OutputMode mode,
        IReadOnlyList<DocxBlock> blocks)
    {
        DocxBlock p1 = blocks[0]; // Year: 2025 -> Year: 2026
        DocxBlock p2 = blocks[1]; // In 2025, ... NT$5.0 billion ... 12.5% -> 2026, NT$5.6 billion, 13.0%
        DocxBlock cLoss2026 = blocks.Single(b => b.Text == "(1,200)");
        DocxBlock cNet2026 = blocks.Single(b => b.Text == "12,345");

        int p1Start = p1.Text.IndexOf("2025", StringComparison.Ordinal);
        int p2YearStart = p2.Text.IndexOf("2025", StringComparison.Ordinal);
        int p2AmtStart = p2.Text.IndexOf("NT$5.0 billion", StringComparison.Ordinal);
        int p2PctStart = p2.Text.IndexOf("12.5%", StringComparison.Ordinal);

        return new PatchPlan(
            PlanId: Guid.NewGuid(),
            SourceDocxPath: srcDocx,
            OutputDocxPath: placeholderOut,
            Mode: mode,
            Patches:
            [
                new ReplaceTextPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p1.StructuralPath, p1.TextHash, p1.ContextHash),
                    p1Start,
                    p1Start + "2025".Length,
                    "2025",
                    "2026"),
                new ReplaceTextPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p2.StructuralPath, p2.TextHash, p2.ContextHash),
                    p2YearStart,
                    p2YearStart + "2025".Length,
                    "2025",
                    "2026"),
                new ReplaceTextPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p2.StructuralPath, p2.TextHash, p2.ContextHash),
                    p2AmtStart,
                    p2AmtStart + "NT$5.0 billion".Length,
                    "NT$5.0 billion",
                    "NT$5.6 billion"),
                new ReplaceTextPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p2.StructuralPath, p2.TextHash, p2.ContextHash),
                    p2PctStart,
                    p2PctStart + "12.5%".Length,
                    "12.5%",
                    "13.0%"),
                new ReplaceTextPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", cLoss2026.StructuralPath, cLoss2026.TextHash, cLoss2026.ContextHash),
                    0,
                    cLoss2026.Text.Length,
                    "(1,200)",
                    "(1,500)"),
                new ReplaceTextPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", cNet2026.StructuralPath, cNet2026.TextHash, cNet2026.ContextHash),
                    0,
                    cNet2026.Text.Length,
                    "12,345",
                    "13,456")
            ],
            RevisionAuthor: mode == OutputMode.TrackRevisions ? "DeltaCAT-P009" : "DeltaCAT",
            RevisionTimestampUtc: mode == OutputMode.TrackRevisions ? new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero) : null);
    }

    [Fact]
    public void TransactionalExport_ValidNumericRedline_StagesValidatesPublishes_AndCleansStaging()
    {
        string p009Dir = Path.Combine(_rootDir, "p0-009");
        var hashes = SyntheticFixtureGenerator.GenerateP009Fixtures(p009Dir);
        string srcEn = Path.Combine(p009Dir, "old_en.docx");
        string destPath = Path.Combine(_rootDir, "out", "published-redline.docx");

        var invReader = new OpenXmlDocxInventoryReader(new DocxSafetyInspector(), _hasher);
        DocxStructureInventory inv = invReader.ReadInventory(srcEn);
        PatchPlan plan = BuildNumericRedlineOrTrackedPlan(srcEn, destPath, OutputMode.Redline, inv.MainBodyBlocks);

        TransactionalExportUseCase exporter = BuildExportUseCase();
        TransactionalExportResult res = exporter.Execute(new TransactionalExportRequest(
            Plan: plan,
            DestinationPath: destPath,
            ExpectedSourceSha256: hashes["old_en.docx"],
            AllowedMutatedPartUris: new HashSet<string>(StringComparer.Ordinal) { "/word/document.xml" }));

        Assert.True(res.Succeeded, string.Join("; ", res.Errors));
        Assert.Equal("PUBLISHED", res.Status);
        Assert.True(res.StagingCleanedUp);
        Assert.False(Directory.Exists(res.StagingDirectoryUsed));
        Assert.True(File.Exists(destPath));
        Assert.Equal(0, res.ValidationNewErrorCount);
        Assert.Equal(hashes["old_en.docx"], res.SourcePreSha256);
        Assert.Equal(hashes["old_en.docx"], res.SourcePostSha256);
        Assert.Equal(hashes["old_en.docx"], _hasher.ComputeSha256(srcEn));

        // Verify historical 2025 columns stayed untouched and new 2026 values landed cleanly.
        DocxStructureInventory pubInv = invReader.ReadInventory(destPath);
        Assert.Equal("Year: 2026", pubInv.MainBodyBlocks[0].Text);
        Assert.Contains("In 2026, consolidated operating revenue was NT$5.6 billion", pubInv.MainBodyBlocks[1].Text, StringComparison.Ordinal);
        Assert.Contains("13.0%", pubInv.MainBodyBlocks[1].Text, StringComparison.Ordinal);
        Assert.Contains(pubInv.MainBodyBlocks, b => b.Text == "(1,100)");
        Assert.Contains(pubInv.MainBodyBlocks, b => b.Text == "(1,500)");
        Assert.Contains(pubInv.MainBodyBlocks, b => b.Text == "11,000");
        Assert.Contains(pubInv.MainBodyBlocks, b => b.Text == "13,456");
    }

    [Fact]
    public void TransactionalExport_FaultInjection_HashDrift_LockedDest_AndMidFlightFailure_RollBackCleanly()
    {
        string p009Dir = Path.Combine(_rootDir, "p0-009");
        var hashes = SyntheticFixtureGenerator.GenerateP009Fixtures(p009Dir);
        string srcEn = Path.Combine(p009Dir, "old_en.docx");

        var invReader = new OpenXmlDocxInventoryReader(new DocxSafetyInspector(), _hasher);
        DocxStructureInventory inv = invReader.ReadInventory(srcEn);
        TransactionalExportUseCase exporter = BuildExportUseCase();

        // 1. Expected source hash drift before publish -> BLOCKED, no output written.
        string driftDest = Path.Combine(_rootDir, "fault-drift", "out.docx");
        PatchPlan plan1 = BuildNumericRedlineOrTrackedPlan(srcEn, driftDest, OutputMode.Redline, inv.MainBodyBlocks);
        TransactionalExportResult driftRes = exporter.Execute(new TransactionalExportRequest(
            Plan: plan1,
            DestinationPath: driftDest,
            ExpectedSourceSha256: new string('f', 64)));
        Assert.False(driftRes.Succeeded);
        Assert.Contains(BlockReason.SourceHashDrift, driftRes.BlockReasons);
        Assert.False(File.Exists(driftDest));
        Assert.True(driftRes.StagingCleanedUp);

        // 2. Source hash drift injected mid-stage -> BLOCKED, existing destination untouched.
        string existingDest = Path.Combine(_rootDir, "fault-mid", "existing.docx");
        Directory.CreateDirectory(Path.GetDirectoryName(existingDest)!);
        File.Copy(srcEn, existingDest);
        string priorDestHash = _hasher.ComputeSha256(existingDest);

        TransactionalExportResult injectedDrift = exporter.Execute(new TransactionalExportRequest(
            Plan: plan1,
            DestinationPath: existingDest,
            FaultInjection: ExportFaultInjectionKind.SourceHashDriftBeforePublish));
        Assert.False(injectedDrift.Succeeded);
        Assert.Contains(BlockReason.SourceHashDrift, injectedDrift.BlockReasons);
        Assert.Equal(priorDestHash, _hasher.ComputeSha256(existingDest));
        Assert.True(injectedDrift.StagingCleanedUp);

        // 3. Mid-flight validation failure injection -> BLOCKED, existing destination untouched.
        TransactionalExportResult midFail = exporter.Execute(new TransactionalExportRequest(
            Plan: plan1,
            DestinationPath: existingDest,
            FaultInjection: ExportFaultInjectionKind.MidFlightValidationFailure));
        Assert.False(midFail.Succeeded);
        Assert.Contains(BlockReason.ExportFaultInjected, midFail.BlockReasons);
        Assert.Equal(priorDestHash, _hasher.ComputeSha256(existingDest));
        Assert.True(midFail.StagingCleanedUp);

        // 4. Destination locked exclusively (FileShare.None) -> BLOCKED (DestinationFileLocked), prior content intact.
        using (var lockHandle = new FileStream(existingDest, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            TransactionalExportResult lockedRes = exporter.Execute(new TransactionalExportRequest(
                Plan: plan1,
                DestinationPath: existingDest));
            Assert.False(lockedRes.Succeeded);
            Assert.Contains(BlockReason.DestinationFileLocked, lockedRes.BlockReasons);
            Assert.True(lockedRes.StagingCleanedUp);
        }
        Assert.Equal(priorDestHash, _hasher.ComputeSha256(existingDest));
        Assert.Equal(hashes["old_en.docx"], _hasher.ComputeSha256(srcEn));
    }

    [Fact]
    public void TransactionalExport_RefusesDelivery_WhenNieHasUnresolvedReviewOrBlockedOrFailedQa()
    {
        string p009Dir = Path.Combine(_rootDir, "p0-009");
        SyntheticFixtureGenerator.GenerateP009Fixtures(p009Dir);
        string srcEn = Path.Combine(p009Dir, "old_en.docx");
        string destPath = Path.Combine(_rootDir, "blocked-qa", "out.docx");

        var invReader = new OpenXmlDocxInventoryReader(new DocxSafetyInspector(), _hasher);
        DocxStructureInventory inv = invReader.ReadInventory(srcEn);
        PatchPlan plan = BuildNumericRedlineOrTrackedPlan(srcEn, destPath, OutputMode.Redline, inv.MainBodyBlocks);
        TransactionalExportUseCase exporter = BuildExportUseCase();

        var unresolvedAnalysis = new NumericAnalysisResult(
            "n04",
            true,
            "1.0.0",
            [],
            [],
            [
                new NumericDecision(
                    Guid.NewGuid(), "n04", Guid.NewGuid(), null, null, "1.0.0",
                    [], "115", DecisionAction.Review, TmRoute.None, null, null,
                    BlockReason.AmbiguousNumericContext, "Ambiguous numeric item")
            ],
            [],
            []);

        TransactionalExportResult blockedReview = exporter.Execute(new TransactionalExportRequest(
            Plan: plan,
            DestinationPath: destPath,
            NumericAnalysis: unresolvedAnalysis));
        Assert.False(blockedReview.Succeeded);
        Assert.Contains(BlockReason.UnresolvedQaBlockers, blockedReview.BlockReasons);
        Assert.False(File.Exists(destPath));

        var failedQa = new NumericQaReport(false, "FAIL", 25, 24, 24, 1, 0, [], ["Missing 1 numeric disposition"]);
        TransactionalExportResult blockedQa = exporter.Execute(new TransactionalExportRequest(
            Plan: plan,
            DestinationPath: destPath,
            NumericQa: failedQa));
        Assert.False(blockedQa.Succeeded);
        Assert.Contains(BlockReason.NumericQaFailed, blockedQa.BlockReasons);
        Assert.False(File.Exists(destPath));
    }

    [Fact]
    public void TransactionalExport_NumericTrackedRevisions_ProjectsAcceptedAndRejectedValuesCleanly()
    {
        string p009Dir = Path.Combine(_rootDir, "p0-009");
        var hashes = SyntheticFixtureGenerator.GenerateP009Fixtures(p009Dir);
        string srcEn = Path.Combine(p009Dir, "old_en.docx");
        string destTracked = Path.Combine(_rootDir, "tracked", "numeric-tracked.docx");

        var safety = new DocxSafetyInspector();
        var invReader = new OpenXmlDocxInventoryReader(safety, _hasher);
        DocxStructureInventory inv = invReader.ReadInventory(srcEn);
        PatchPlan plan = BuildNumericRedlineOrTrackedPlan(srcEn, destTracked, OutputMode.TrackRevisions, inv.MainBodyBlocks);

        TransactionalExportUseCase exporter = BuildExportUseCase();
        TransactionalExportResult res = exporter.Execute(new TransactionalExportRequest(
            Plan: plan,
            DestinationPath: destTracked,
            ExpectedSourceSha256: hashes["old_en.docx"]));

        Assert.True(res.Succeeded, string.Join("; ", res.Errors));
        Assert.Equal(0, res.ValidationNewErrorCount);
        Assert.True(File.Exists(destTracked));

        var projector = new OpenXmlRevisionProjector(safety, _hasher);
        RevisionProjectionResult proj = projector.ProjectRevisions(destTracked);
        Assert.Contains(proj.Blocks, b => b.HasSimpleInsertions || b.HasSimpleDeletions);
        Assert.False(proj.HasBlockingRevisions);
        Assert.Empty(proj.UnsupportedRevisions);

        string latestText = string.Join("\n", proj.Blocks.Select(b => b.LatestText));
        string originalText = string.Join("\n", proj.Blocks.Select(b => b.OriginalText));

        // Accept projection has updated 2026 / NT$5.6 billion / 13.0% / (1,500) / 13,456.
        Assert.Contains("Year: 2026", latestText, StringComparison.Ordinal);
        Assert.Contains("NT$5.6 billion", latestText, StringComparison.Ordinal);
        Assert.Contains("13.0%", latestText, StringComparison.Ordinal);
        Assert.Contains("(1,500)", latestText, StringComparison.Ordinal);
        Assert.Contains("13,456", latestText, StringComparison.Ordinal);

        // Reject projection restores original 2025 / NT$5.0 billion / 12.5% / (1,200) / 12,345.
        Assert.Contains("Year: 2025", originalText, StringComparison.Ordinal);
        Assert.Contains("NT$5.0 billion", originalText, StringComparison.Ordinal);
        Assert.Contains("12.5%", originalText, StringComparison.Ordinal);
        Assert.Contains("(1,200)", originalText, StringComparison.Ordinal);
        Assert.Contains("12,345", originalText, StringComparison.Ordinal);
    }
}
