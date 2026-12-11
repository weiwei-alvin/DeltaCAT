using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DeltaCAT.Tests;

public sealed class TrackedRevisionPatcherTests : IDisposable
{
    private readonly string _rootDir;
    private readonly string _s04TrackDir;
    private readonly string _s10Dir;
    private readonly string _s04Dir;
    private readonly Sha256FileHasher _hasher = new();
    private readonly DocxSafetyInspector _safety = new();

    public TrackedRevisionPatcherTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "deltacat-p0-004-tests-" + Guid.NewGuid().ToString("N"));
        _s04TrackDir = Path.Combine(_rootDir, "s04-track");
        _s10Dir = Path.Combine(_rootDir, "s10");
        _s04Dir = Path.Combine(_rootDir, "s04");
        SyntheticFixtureGenerator.GenerateS04TrackFixtures(_s04TrackDir);
        SyntheticFixtureGenerator.GenerateS10Fixtures(_s10Dir);
        SyntheticFixtureGenerator.GenerateS04Fixtures(_s04Dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    [Fact]
    public void S04Track_EmitsRealInsAndDel_EnablesTrackRevisions_AndProjectsToGoldenAcceptedAndRejected()
    {
        string sourcePath = Path.Combine(_s04TrackDir, "old_en.docx");
        string goldenPath = Path.Combine(_s04TrackDir, "golden_en.docx");
        string outPath = Path.Combine(_rootDir, "tracked.docx");

        var invReader = new OpenXmlDocxInventoryReader(_safety, _hasher);
        DocxStructureInventory sourceInv = invReader.ReadInventory(sourcePath);
        DocxStructureInventory goldenInv = invReader.ReadInventory(goldenPath);

        DocxBlock p1 = sourceInv.MainBodyBlocks[0];
        DocxBlock p2 = sourceInv.MainBodyBlocks[1];
        DocxBlock p3 = sourceInv.MainBodyBlocks[2];

        int p1AmountStart = p1.Text.IndexOf("NT$100 billion", StringComparison.Ordinal);
        int p1YearStart = p1.Text.IndexOf("2024", StringComparison.Ordinal);
        int p2DeleteStart = p2.Text.IndexOf("beta ", StringComparison.Ordinal);
        int p2InsertPos = p2.Text.IndexOf(".", StringComparison.Ordinal);
        int p3Start = p3.Text.IndexOf("old value", StringComparison.Ordinal);

        DateTimeOffset revTime = new(2026, 12, 9, 1, 20, 0, TimeSpan.Zero);
        FileIntegritySnapshot preSnap = _hasher.CaptureSnapshot(sourcePath);

        var plan = new PatchPlan(
            PlanId: Guid.NewGuid(),
            SourceDocxPath: sourcePath,
            OutputDocxPath: outPath,
            Mode: OutputMode.TrackRevisions,
            Patches:
            [
                new ReplaceTextPatch(Guid.NewGuid(), new BlockLocator("/word/document.xml", p1.StructuralPath, p1.TextHash),
                    p1AmountStart, p1AmountStart + "NT$100 billion".Length, "NT$100 billion", "NT$120 billion"),
                new ReplaceTextPatch(Guid.NewGuid(), new BlockLocator("/word/document.xml", p1.StructuralPath, p1.TextHash),
                    p1YearStart, p1YearStart + "2024".Length, "2024", "2025"),
                new ReplaceTextPatch(Guid.NewGuid(), new BlockLocator("/word/document.xml", p2.StructuralPath, p2.TextHash),
                    p2DeleteStart, p2DeleteStart + "beta ".Length, "beta ", string.Empty),
                new ReplaceTextPatch(Guid.NewGuid(), new BlockLocator("/word/document.xml", p2.StructuralPath, p2.TextHash),
                    p2InsertPos, p2InsertPos, string.Empty, " delta"),
                new ReplaceTextPatch(Guid.NewGuid(), new BlockLocator("/word/document.xml", p3.StructuralPath, p3.TextHash),
                    p3Start, p3Start + "old value".Length, "old value", "new value")
            ],
            RevisionAuthor: "DeltaCAT-Tester",
            RevisionTimestampUtc: revTime,
            PreExistingPolicy: PreExistingRevisionPolicy.Block);

        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlTrackedRevisionPatcher(_safety, _hasher));
        PatchExecutionResult result = useCase.Execute(plan);

        FileIntegritySnapshot postSnap = _hasher.CaptureSnapshot(sourcePath);
        Assert.Equal(preSnap.Sha256, postSnap.Sha256);
        Assert.Equal(preSnap.LastWriteTimeUtc, postSnap.LastWriteTimeUtc);

        Assert.True(result.Succeeded);
        Assert.True(result.TrackRevisionsSettingEnabled);
        Assert.Equal(4, result.EmittedInsertionCount);
        Assert.Equal(4, result.EmittedDeletionCount);
        Assert.Empty(result.NewSdkErrors);

        // Non-target styles/header/root rels must remain bit-identical.
        foreach (string unchangedUri in new[] { "/word/styles.xml", "/word/header1.xml", "/_rels/.rels" })
        {
            PartHashComparison part = result.PartHashes.Single(p => p.PartUri == unchangedUri);
            Assert.False(part.Changed);
        }

        // Verify w:trackRevisions in settings.xml and unique IDs + w:delText inside w:del.
        using (var outDoc = WordprocessingDocument.Open(outPath, false))
        {
            Settings? settings = outDoc.MainDocumentPart?.DocumentSettingsPart?.Settings;
            Assert.NotNull(settings?.GetFirstChild<TrackRevisions>());

            Body body = outDoc.MainDocumentPart!.Document!.Body!;
            var insList = body.Descendants<InsertedRun>().ToList();
            var delList = body.Descendants<DeletedRun>().ToList();
            Assert.Equal(4, insList.Count);
            Assert.Equal(4, delList.Count);

            var allIds = insList.Select(i => i.Id?.Value)
                .Concat(delList.Select(d => d.Id?.Value))
                .ToList();
            Assert.All(allIds, id => Assert.False(string.IsNullOrWhiteSpace(id)));
            Assert.Equal(allIds.Count, allIds.Distinct(StringComparer.Ordinal).Count());
            Assert.All(delList, d => Assert.NotEmpty(d.Descendants<DeletedText>()));
            Assert.All(delList, d => Assert.Empty(d.Descendants<Text>()));
        }

        // Verify dual projections match old_en (rejected) and golden_en (accepted) 100%.
        RevisionProjectionResult projection = new OpenXmlRevisionProjector(_safety, _hasher).ProjectRevisions(outPath);
        Assert.False(projection.HasBlockingRevisions);
        Assert.Equal(sourceInv.MainBodyBlocks.Count, projection.Blocks.Count);
        Assert.Equal(goldenInv.MainBodyBlocks.Count, projection.Blocks.Count);

        for (int i = 0; i < projection.Blocks.Count; i++)
        {
            Assert.Equal(sourceInv.MainBodyBlocks[i].Text, projection.Blocks[i].OriginalText);
            Assert.Equal(goldenInv.MainBodyBlocks[i].Text, projection.Blocks[i].LatestText);
        }
    }

    [Fact]
    public void S10_PreExistingRevisions_BlockedByDefault_AndKeptWhenExplicitlyLayered()
    {
        string preExistingDoc = Path.Combine(_s10Dir, "preexisting-revisions.docx");
        var inv = new OpenXmlDocxInventoryReader(_safety, _hasher).ReadInventory(preExistingDoc);
        DocxBlock p2 = inv.MainBodyBlocks[1];
        int start = p2.Text.IndexOf("second", StringComparison.Ordinal);

        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlTrackedRevisionPatcher(_safety, _hasher));

        string blockedOut = Path.Combine(_rootDir, "blocked-preexisting.docx");
        PatchExecutionResult blocked = useCase.Execute(new PatchPlan(
            Guid.NewGuid(),
            preExistingDoc,
            blockedOut,
            OutputMode.TrackRevisions,
            [
                new ReplaceTextPatch(Guid.NewGuid(), new BlockLocator("/word/document.xml", p2.StructuralPath, p2.TextHash),
                    start, start + "second".Length, "second", "updated")
            ],
            PreExistingPolicy: PreExistingRevisionPolicy.Block));

        Assert.False(blocked.Succeeded);
        Assert.Contains(BlockReason.PreExistingRevisionsRequireBaseline, blocked.BlockReasons);
        Assert.False(File.Exists(blockedOut));

        string layeredOut = Path.Combine(_rootDir, "layered-preexisting.docx");
        PatchExecutionResult layered = useCase.Execute(new PatchPlan(
            Guid.NewGuid(),
            preExistingDoc,
            layeredOut,
            OutputMode.TrackRevisions,
            [
                new ReplaceTextPatch(Guid.NewGuid(), new BlockLocator("/word/document.xml", p2.StructuralPath, p2.TextHash),
                    start, start + "second".Length, "second", "updated")
            ],
            PreExistingPolicy: PreExistingRevisionPolicy.KeepAndLayer));

        Assert.True(layered.Succeeded);
        using var outDoc = WordprocessingDocument.Open(layeredOut, false);
        Body body = outDoc.MainDocumentPart!.Document!.Body!;
        var p1 = body.Elements<Paragraph>().First();
        // Existing IDs 7 and 8 must remain untouched and NOT be silently accepted.
        Assert.Single(p1.Descendants<DeletedRun>(), d => d.Id?.Value == "7");
        Assert.Single(p1.Descendants<InsertedRun>(), i => i.Id?.Value == "8");

        var p2After = body.Elements<Paragraph>().ElementAt(1);
        int newDelId = int.Parse(p2After.Descendants<DeletedRun>().Single().Id!.Value!);
        int newInsId = int.Parse(p2After.Descendants<InsertedRun>().Single().Id!.Value!);
        Assert.True(newDelId >= 9);
        Assert.True(newInsId >= 9);
        Assert.NotEqual(newDelId, newInsId);
    }

    [Fact]
    public void UnsupportedComplexPreExistingRevisions_RemainBlockedEvenUnderKeepAndLayer()
    {
        string complexDoc = Path.Combine(_s04Dir, "comparison-complex.docx");
        var inv = new OpenXmlDocxInventoryReader(_safety, _hasher).ReadInventory(complexDoc);
        DocxBlock p1 = inv.MainBodyBlocks[0];

        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlTrackedRevisionPatcher(_safety, _hasher));
        string outPath = Path.Combine(_rootDir, "blocked-complex.docx");

        PatchExecutionResult result = useCase.Execute(new PatchPlan(
            Guid.NewGuid(),
            complexDoc,
            outPath,
            OutputMode.TrackRevisions,
            [
                new ReplaceTextPatch(Guid.NewGuid(), new BlockLocator("/word/document.xml", p1.StructuralPath, p1.TextHash),
                    0, 6, "Simple", "Updated")
            ],
            PreExistingPolicy: PreExistingRevisionPolicy.KeepAndLayer));

        Assert.False(result.Succeeded);
        Assert.Contains(BlockReason.UnsupportedRevision, result.BlockReasons);
        Assert.False(File.Exists(outPath));
    }

    [Fact]
    public void S04Track_NoOpDiff_DoesNotModifyPartsOrEnableSettings()
    {
        string sourcePath = Path.Combine(_s04TrackDir, "old_en.docx");
        var inv = new OpenXmlDocxInventoryReader(_safety, _hasher).ReadInventory(sourcePath);
        DocxBlock p4 = inv.MainBodyBlocks[3];
        string outPath = Path.Combine(_rootDir, "tracked-noop.docx");

        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlTrackedRevisionPatcher(_safety, _hasher));
        PatchExecutionResult res = useCase.Execute(new PatchPlan(
            Guid.NewGuid(),
            sourcePath,
            outPath,
            OutputMode.TrackRevisions,
            [
                new ReplaceTextPatch(Guid.NewGuid(), new BlockLocator("/word/document.xml", p4.StructuralPath, p4.TextHash),
                    0, 9, "Unchanged", "Unchanged")
            ]));

        Assert.True(res.Succeeded);
        Assert.False(res.AnyTargetXmlModified);
        Assert.False(res.TrackRevisionsSettingEnabled);
        Assert.Equal(0, res.EmittedInsertionCount);
        Assert.Equal(0, res.EmittedDeletionCount);
        Assert.All(res.PartHashes, p => Assert.False(p.Changed));
    }
}
