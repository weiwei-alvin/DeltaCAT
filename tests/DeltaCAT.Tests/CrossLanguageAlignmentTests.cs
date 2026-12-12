using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Tests;

public sealed class CrossLanguageAlignmentTests : IDisposable
{
    private readonly string _rootDir;
    private readonly string _s08AlignDir;
    private readonly string _oldZhPath;
    private readonly string _newZhPath;
    private readonly string _oldEnPath;
    private readonly string _contradictoryCompPath;
    private readonly Sha256FileHasher _hasher = new();
    private readonly DocxSafetyInspector _safety = new();

    public CrossLanguageAlignmentTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "deltacat-p0-008-tests-" + Guid.NewGuid().ToString("N"));
        _s08AlignDir = Path.Combine(_rootDir, "s08-align");
        SyntheticFixtureGenerator.GenerateS08AlignFixtures(_s08AlignDir);
        _oldZhPath = Path.Combine(_s08AlignDir, "old_zh.docx");
        _newZhPath = Path.Combine(_s08AlignDir, "new_zh.docx");
        _oldEnPath = Path.Combine(_s08AlignDir, "old_en.docx");
        _contradictoryCompPath = Path.Combine(_s08AlignDir, "comparison-contradictory.docx");
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    [Fact]
    public void S08Align_ClassifiesAllDiffKinds_ExcludesSections_AndBlocksDuplicates()
    {
        FileIntegritySnapshot preOldZh = _hasher.CaptureSnapshot(_oldZhPath);
        FileIntegritySnapshot preNewZh = _hasher.CaptureSnapshot(_newZhPath);
        FileIntegritySnapshot preOldEn = _hasher.CaptureSnapshot(_oldEnPath);

        CrossLanguageAlignmentUseCase useCase = BuildUseCase();
        AlignmentReport report = useCase.CompareAndAlign(new CompareAndAlignRequest(
            OldZhPath: _oldZhPath,
            NewZhPath: _newZhPath,
            OldEnPath: _oldEnPath,
            ExcludeSectionPatterns: ["壹、致股東會報告書", "I. Letter to Shareholders"]));

        Assert.Equal(preOldZh.Sha256, _hasher.CaptureSnapshot(_oldZhPath).Sha256);
        Assert.Equal(preNewZh.Sha256, _hasher.CaptureSnapshot(_newZhPath).Sha256);
        Assert.Equal(preOldEn.Sha256, _hasher.CaptureSnapshot(_oldEnPath).Sha256);

        Assert.True(report.OldZhPresent);
        Assert.Empty(report.GlobalBlockReasons);

        // Excluded section items must be Excluded and never auto-patched.
        Assert.Contains(report.Items, i =>
            i.Kind == DiffKind.Excluded &&
            i.Status == AlignmentStatus.Excluded &&
            !i.CanAutoEmitPatch &&
            i.ProposedPatchLocator is null &&
            i.NewZhBlocks.Any(b => b.Text.Contains("新增致詞段落", StringComparison.Ordinal)));

        // Unchanged block preserved with 0 patch emitted.
        AlignmentCandidate unchanged = Assert.Single(report.Items, i =>
            i.Kind == DiffKind.Unchanged &&
            i.NewZhBlocks.Any(b => b.Text.Contains("民國88年", StringComparison.Ordinal)));
        Assert.False(unchanged.CanAutoEmitPatch);
        Assert.Null(unchanged.ProposedPatchLocator);

        // Modified block is AutoReady with unique ProposedPatchLocator.
        AlignmentCandidate modified = Assert.Single(report.Items, i =>
            i.Kind == DiffKind.Modified &&
            i.NewZhBlocks.Any(b => b.Text.Contains("56億元", StringComparison.Ordinal)));
        Assert.Equal(AlignmentStatus.AutoReady, modified.Status);
        Assert.True(modified.CanAutoEmitPatch);
        Assert.NotNull(modified.ProposedPatchLocator);
        Assert.Equal("/w:document/w:body/w:p[5]", modified.ProposedPatchLocator!.StructuralPath);

        // Duplicate paragraphs must be blocked and never auto-emitted.
        var duplicateItems = report.Items.Where(i => i.BlockReason == BlockReason.DuplicateParagraphBlocked).ToList();
        Assert.NotEmpty(duplicateItems);
        Assert.All(duplicateItems, d =>
        {
            Assert.False(d.CanAutoEmitPatch);
            Assert.Null(d.ProposedPatchLocator);
        });

        // Moved, Split (1:N), Merged (N:1), Added, Deleted classified and gated for manual review.
        AlignmentCandidate moved = Assert.Single(report.Items, i => i.Kind == DiffKind.Moved);
        Assert.Equal(AlignmentStatus.NeedsReview, moved.Status);
        Assert.False(moved.CanAutoEmitPatch);

        AlignmentCandidate split = Assert.Single(report.Items, i => i.Kind == DiffKind.Split);
        Assert.Equal(2, split.NewZhBlocks.Count);
        Assert.Equal(AlignmentStatus.NeedsReview, split.Status);
        Assert.False(split.CanAutoEmitPatch);

        AlignmentCandidate merged = Assert.Single(report.Items, i => i.Kind == DiffKind.Merged);
        Assert.Equal(2, merged.OldZhBlocks.Count);
        Assert.Equal(AlignmentStatus.NeedsReview, merged.Status);
        Assert.False(merged.CanAutoEmitPatch);

        Assert.Contains(report.Items, i => i.Kind == DiffKind.Added && !i.CanAutoEmitPatch);
        Assert.Contains(report.Items, i => i.Kind == DiffKind.Deleted && !i.CanAutoEmitPatch);
    }

    [Fact]
    public void S08Align_ManualConfirmation_ProducesVerifiedLocators_AndRejectsStaleOrExcluded()
    {
        CrossLanguageAlignmentUseCase useCase = BuildUseCase();
        AlignmentReport report = useCase.CompareAndAlign(new CompareAndAlignRequest(
            OldZhPath: _oldZhPath,
            NewZhPath: _newZhPath,
            OldEnPath: _oldEnPath,
            ExcludeSectionPatterns: ["壹、致股東會報告書", "I. Letter to Shareholders"]));

        DocxStructureInventory enInv = new OpenXmlDocxInventoryReader(_safety, _hasher).ReadInventory(_oldEnPath);
        AlignmentCandidate split = report.Items.Single(i => i.Kind == DiffKind.Split);
        AlignmentCandidate merged = report.Items.Single(i => i.Kind == DiffKind.Merged);

        DocxBlock enSplitTarget = enInv.MainBodyBlocks[8];  // p[9]
        DocxBlock enMergeTargetA = enInv.MainBodyBlocks[9]; // p[10]
        DocxBlock enMergeTargetB = enInv.MainBodyBlocks[10]; // p[11]

        ConfirmedAlignmentResult ok = useCase.ConfirmAlignments(
            report,
            new ManualConfirmationRequest(
                report.ReportId,
                [
                    new ManualConfirmationEntry(
                        split.DiffId,
                        split.NewZhBlocks.Select(b => b.StructuralPath).ToArray(),
                        [enSplitTarget.StructuralPath],
                        new Dictionary<string, string> { [enSplitTarget.StructuralPath] = enSplitTarget.TextHash },
                        "translator-lead",
                        "Confirmed 1:2 split mapping"),
                    new ManualConfirmationEntry(
                        merged.DiffId,
                        merged.NewZhBlocks.Select(b => b.StructuralPath).ToArray(),
                        [enMergeTargetA.StructuralPath, enMergeTargetB.StructuralPath],
                        new Dictionary<string, string>
                        {
                            [enMergeTargetA.StructuralPath] = enMergeTargetA.TextHash,
                            [enMergeTargetB.StructuralPath] = enMergeTargetB.TextHash
                        },
                        "translator-lead",
                        "Confirmed 2:1 merge mapping")
                ]));

        Assert.True(ok.Succeeded);
        Assert.Equal("PASS", ok.Status);
        Assert.Equal(2, ok.ConfirmedItems.Count);
        Assert.Equal(enSplitTarget.StructuralPath, ok.ConfirmedItems[0].VerifiedTargetLocators.Single().StructuralPath);
        Assert.Equal(2, ok.ConfirmedItems[1].VerifiedTargetLocators.Count);

        // Stale hash must be rejected.
        ConfirmedAlignmentResult stale = useCase.ConfirmAlignments(
            report,
            new ManualConfirmationRequest(
                report.ReportId,
                [
                    new ManualConfirmationEntry(
                        split.DiffId,
                        split.NewZhBlocks.Select(b => b.StructuralPath).ToArray(),
                        [enSplitTarget.StructuralPath],
                        new Dictionary<string, string> { [enSplitTarget.StructuralPath] = "0000deadbeef" },
                        "translator-lead")
                ]));
        Assert.False(stale.Succeeded);
        Assert.Contains(BlockReason.StaleLocator, stale.BlockReasons);

        // Excluded item cannot be confirmed for patching.
        AlignmentCandidate excluded = report.Items.First(i => i.Kind == DiffKind.Excluded && i.OldEnBlocks.Count > 0);
        ConfirmedAlignmentResult exclRes = useCase.ConfirmAlignments(
            report,
            new ManualConfirmationRequest(
                report.ReportId,
                [
                    new ManualConfirmationEntry(
                        excluded.DiffId,
                        excluded.NewZhBlocks.Select(b => b.StructuralPath).ToArray(),
                        [excluded.OldEnBlocks[0].StructuralPath],
                        new Dictionary<string, string> { [excluded.OldEnBlocks[0].StructuralPath] = excluded.OldEnBlocks[0].TextHash },
                        "translator-lead")
                ]));
        Assert.False(exclRes.Succeeded);
        Assert.Contains(BlockReason.ProtectedBoundaryCrossed, exclRes.BlockReasons);
    }

    [Fact]
    public void S09_MissingOldZh_AndContradictoryComparison_BlockAutoEmission()
    {
        CrossLanguageAlignmentUseCase useCase = BuildUseCase();

        // Missing old_zh -> every non-excluded item requires confirmation, 0 auto-emitted patches.
        AlignmentReport missingOldZh = useCase.CompareAndAlign(new CompareAndAlignRequest(
            OldZhPath: null,
            NewZhPath: _newZhPath,
            OldEnPath: _oldEnPath,
            ExcludeSectionPatterns: ["壹、致股東會報告書", "I. Letter to Shareholders"]));

        Assert.False(missingOldZh.OldZhPresent);
        Assert.Contains(BlockReason.MissingOldZhRequiresConfirmation, missingOldZh.GlobalBlockReasons);
        Assert.All(missingOldZh.Items, i => Assert.False(i.CanAutoEmitPatch));

        // Contradictory comparison -> blocked globally, 0 auto-emitted patches.
        AlignmentReport contradictory = useCase.CompareAndAlign(new CompareAndAlignRequest(
            OldZhPath: _oldZhPath,
            NewZhPath: _newZhPath,
            OldEnPath: _oldEnPath,
            ComparisonPath: _contradictoryCompPath));

        Assert.True(contradictory.HasBlockingItems);
        Assert.Contains(BlockReason.ContradictoryComparison, contradictory.GlobalBlockReasons);
        Assert.All(contradictory.Items, i => Assert.False(i.CanAutoEmitPatch));
    }

    [Fact]
    public void AC06_ExcludedSection_RemainsUnchangedWhenApplyingApprovedPatch()
    {
        CrossLanguageAlignmentUseCase useCase = BuildUseCase();
        AlignmentReport report = useCase.CompareAndAlign(new CompareAndAlignRequest(
            OldZhPath: _oldZhPath,
            NewZhPath: _newZhPath,
            OldEnPath: _oldEnPath,
            ExcludeSectionPatterns: ["壹、致股東會報告書", "I. Letter to Shareholders"]));

        AlignmentCandidate modified = report.Items.Single(i =>
            i.Kind == DiffKind.Modified &&
            i.CanAutoEmitPatch);

        BlockLocator targetLoc = modified.ProposedPatchLocator!;
        string oldText = modified.OldEnBlocks[0].Text;
        string outPath = Path.Combine(_rootDir, "s08-patched-excluded-intact.docx");

        var patcher = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlRedlinePatcher(_safety, _hasher));
        PatchExecutionResult res = patcher.Execute(new PatchPlan(
            Guid.NewGuid(),
            _oldEnPath,
            outPath,
            OutputMode.Redline,
            [
                new ReplaceTextPatch(
                    Guid.NewGuid(),
                    targetLoc,
                    0,
                    oldText.Length,
                    oldText,
                    "2025 operating revenue was NT$5.6 billion, up 12% from 2024 historical baseline.")
            ]));

        Assert.True(res.Succeeded);
        DocxStructureInventory beforeEn = new OpenXmlDocxInventoryReader(_safety, _hasher).ReadInventory(_oldEnPath);
        DocxStructureInventory afterEn = new OpenXmlDocxInventoryReader(_safety, _hasher).ReadInventory(outPath);

        // Excluded section paragraphs (index 0 and index 1) must be 100% identical!
        Assert.Equal(beforeEn.MainBodyBlocks[0].Text, afterEn.MainBodyBlocks[0].Text);
        Assert.Equal(beforeEn.MainBodyBlocks[1].Text, afterEn.MainBodyBlocks[1].Text);
        Assert.Equal("In 2024, the Company achieved steady operational growth.", afterEn.MainBodyBlocks[1].Text);
    }

    [Fact]
    public void ComparisonOnly_TrackedZhPlusOldEn_ListsModifiedParagraphs()
    {
        string s09Dir = Path.Combine(_rootDir, "s09");
        SyntheticFixtureGenerator.GenerateS09Fixtures(s09Dir);
        string comparison = Path.Combine(s09Dir, "comparison-matching.docx");
        string oldEn = Path.Combine(s09Dir, "old_en.docx");

        AlignmentReport report = BuildUseCase().CompareAndAlign(new CompareAndAlignRequest(
            OldZhPath: null,
            NewZhPath: null,
            OldEnPath: oldEn,
            ComparisonPath: comparison));

        Assert.True(report.OldZhPresent);
        Assert.Empty(report.GlobalBlockReasons);
        Assert.Equal(Path.GetFullPath(comparison), report.NewZhPath);
        AlignmentCandidate modified = Assert.Single(report.Items, i => i.Kind == DiffKind.Modified);
        Assert.Contains(modified.OldZhBlocks, b => b.Text.Contains("100億元", StringComparison.Ordinal));
        Assert.Contains(modified.NewZhBlocks, b => b.Text.Contains("120億元", StringComparison.Ordinal));
        Assert.NotEmpty(modified.OldEnBlocks);
    }

    [Fact]
    public void ComparisonOnly_BlockingRevisions_FailClosed()
    {
        string s04Dir = Path.Combine(_rootDir, "s04");
        SyntheticFixtureGenerator.GenerateS04Fixtures(s04Dir);
        string s09Dir = Path.Combine(_rootDir, "s09b");
        SyntheticFixtureGenerator.GenerateS09Fixtures(s09Dir);

        // comparison-complex contains an unpaired moveFrom range (no
        // matching moveTo), which cannot be auto-projected, so
        // comparison-only mode must block entirely.
        AlignmentReport report = BuildUseCase().CompareAndAlign(new CompareAndAlignRequest(
            OldZhPath: null,
            NewZhPath: null,
            OldEnPath: Path.Combine(s09Dir, "old_en.docx"),
            ComparisonPath: Path.Combine(s04Dir, "comparison-complex.docx")));

        Assert.True(report.HasBlockingItems);
        Assert.Contains(BlockReason.UnsupportedRevision, report.GlobalBlockReasons);
        Assert.Empty(report.Items);
    }


    [Fact]
    public void ComparisonOnly_SectionPropertyRevisions_AreProjectable()
    {
        string dir = Path.Combine(_rootDir, "s13-section-revision");
        SyntheticFixtureGenerator.GenerateSectionRevisionFixtures(dir);

        // Section breaks carry w:sectPrChange (page setup only). Comparison
        // mode must record them without blocking the comparison file.
        AlignmentReport report = BuildUseCase().CompareAndAlign(new CompareAndAlignRequest(
            OldZhPath: null,
            NewZhPath: null,
            OldEnPath: Path.Combine(dir, "old_en.docx"),
            ComparisonPath: Path.Combine(dir, "comparison-section-revision.docx")));

        Assert.False(report.HasBlockingItems);
        Assert.DoesNotContain(BlockReason.UnsupportedRevision, report.GlobalBlockReasons);
        Assert.NotEmpty(report.Items);
    }


    [Fact]
    public void AnchorAlignment_InsertedEnglishSection_StillLocatesCorrectOldEn()
    {
        string dir = Path.Combine(_rootDir, "s12-anchor");
        SyntheticFixtureGenerator.GenerateAnchorFixtures(dir);

        AlignmentReport report = BuildUseCase().CompareAndAlign(new CompareAndAlignRequest(
            OldZhPath: Path.Combine(dir, "old_zh.docx"),
            NewZhPath: Path.Combine(dir, "new_zh.docx"),
            OldEnPath: Path.Combine(dir, "old_en.docx")));

        // old_en has two extra front paragraphs, so the revenue paragraph
        // is p[4] in English but p[2] in Chinese; parallel position would
        // land on the English heading. Anchors (113/2024, 50/5.0, 12.5, AI)
        // must locate p[4].
        AlignmentCandidate modified = Assert.Single(report.Items, i => i.Kind == DiffKind.Modified);
        Assert.Contains(modified.NewZhBlocks, b => b.Text.Contains("56億元", StringComparison.Ordinal));
        Assert.Equal(AlignmentStatus.AutoReady, modified.Status);
        Assert.True(modified.CanAutoEmitPatch);
        Assert.NotNull(modified.ProposedPatchLocator);
        Assert.Equal("/w:document/w:body/w:p[4]", modified.ProposedPatchLocator!.StructuralPath);
    }

    private CrossLanguageAlignmentUseCase BuildUseCase() =>
        new(
            _hasher,
            _safety,
            new OpenXmlDocxInventoryReader(_safety, _hasher),
            new OpenXmlRevisionProjector(_safety, _hasher));
}
