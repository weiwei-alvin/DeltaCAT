using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DeltaCAT.Tests;

// old_en may itself carry w:sectPrChange (page-setup revision left pending
// in the English master). Patching must preserve those revisions untouched
// instead of failing closed, while section-break paragraphs stay protected
// against deletion and insert-after.
public sealed class SectionRevisionPatchingTests : IDisposable
{
    private readonly string _rootDir;
    private readonly string _sourcePath;
    private readonly Sha256FileHasher _hasher = new();
    private readonly DocxSafetyInspector _safety = new();

    public SectionRevisionPatchingTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "deltacat-s13-patch-tests-" + Guid.NewGuid().ToString("N"));
        string dir = Path.Combine(_rootDir, "s13-section-revision");
        SyntheticFixtureGenerator.GenerateSectionRevisionFixtures(dir);
        _sourcePath = Path.Combine(dir, "old_en-section-revision.docx");
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    [Fact]
    public void TrackedPatch_OldEnWithSectPrChange_PreservesSectionRevisions_AndAvoidsIdCollision()
    {
        var inv = new OpenXmlDocxInventoryReader(_safety, _hasher).ReadInventory(_sourcePath);
        DocxBlock p2 = inv.MainBodyBlocks[1]; // carries sectPr + sectPrChange id=41
        DocxBlock p3 = inv.MainBodyBlocks[2];
        int p2Start = p2.Text.IndexOf("Portrait", StringComparison.Ordinal);
        int p3Start = p3.Text.IndexOf("Landscape", StringComparison.Ordinal);

        string outPath = Path.Combine(_rootDir, "tracked-section-revision.docx");
        FileIntegritySnapshot preSnap = _hasher.CaptureSnapshot(_sourcePath);

        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlTrackedRevisionPatcher(_safety, _hasher));
        PatchExecutionResult result = useCase.Execute(new PatchPlan(
            PlanId: Guid.NewGuid(),
            SourceDocxPath: _sourcePath,
            OutputDocxPath: outPath,
            Mode: OutputMode.TrackRevisions,
            Patches:
            [
                new ReplaceTextPatch(Guid.NewGuid(), new BlockLocator("/word/document.xml", p2.StructuralPath, p2.TextHash),
                    p2Start, p2Start + "Portrait".Length, "Portrait", "Upright"),
                new ReplaceTextPatch(Guid.NewGuid(), new BlockLocator("/word/document.xml", p3.StructuralPath, p3.TextHash),
                    p3Start, p3Start + "Landscape".Length, "Landscape", "Horizontal")
            ]));

        Assert.True(result.Succeeded, string.Join("; ", result.Errors));
        Assert.Empty(result.NewSdkErrors);
        Assert.Equal(preSnap.Sha256, _hasher.CaptureSnapshot(_sourcePath).Sha256);

        using var outDoc = WordprocessingDocument.Open(outPath, false);
        Body body = outDoc.MainDocumentPart!.Document!.Body!;

        // Pre-existing section revisions survive verbatim, never silently accepted.
        Assert.Equal(["41", "42", "43"], SectionRevisionIds(body));

        // New tracked revisions must not reuse any existing revision id.
        var newIds = body.Descendants<InsertedRun>().Select(i => i.Id?.Value)
            .Concat(body.Descendants<DeletedRun>().Select(d => d.Id?.Value))
            .ToList();
        Assert.Equal(4, newIds.Count);
        Assert.All(newIds, id => Assert.True(int.Parse(id!) > 43, $"revision id {id} collides with sectPrChange ids"));

        // Rejecting DeltaCAT's revisions restores the master text; accepting
        // yields the patched text. Section revisions affect neither.
        RevisionProjectionResult projection = new OpenXmlRevisionProjector(_safety, _hasher).ProjectRevisions(outPath);
        Assert.False(projection.HasBlockingRevisions);
        Assert.Equal(
            ["Annual report cover page.", "Portrait section ends here.", "Landscape financial tables follow.", "Appendix starts here."],
            projection.Blocks.Select(b => b.OriginalText));
        Assert.Equal(
            ["Annual report cover page.", "Upright section ends here.", "Horizontal financial tables follow.", "Appendix starts here."],
            projection.Blocks.Select(b => b.LatestText));
    }

    [Fact]
    public void RedlinePatch_OldEnWithSectPrChange_PreservesSectionRevisions()
    {
        var inv = new OpenXmlDocxInventoryReader(_safety, _hasher).ReadInventory(_sourcePath);
        DocxBlock p2 = inv.MainBodyBlocks[1];
        int p2Start = p2.Text.IndexOf("Portrait", StringComparison.Ordinal);

        string outPath = Path.Combine(_rootDir, "redline-section-revision.docx");
        FileIntegritySnapshot preSnap = _hasher.CaptureSnapshot(_sourcePath);

        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlRedlinePatcher(_safety, _hasher));
        PatchExecutionResult result = useCase.Execute(new PatchPlan(
            PlanId: Guid.NewGuid(),
            SourceDocxPath: _sourcePath,
            OutputDocxPath: outPath,
            Mode: OutputMode.Redline,
            Patches:
            [
                new ReplaceTextPatch(Guid.NewGuid(), new BlockLocator("/word/document.xml", p2.StructuralPath, p2.TextHash),
                    p2Start, p2Start + "Portrait".Length, "Portrait", "Upright")
            ]));

        Assert.True(result.Succeeded, string.Join("; ", result.Errors));
        Assert.Empty(result.NewSdkErrors);
        Assert.Equal(preSnap.Sha256, _hasher.CaptureSnapshot(_sourcePath).Sha256);

        using var outDoc = WordprocessingDocument.Open(outPath, false);
        Body body = outDoc.MainDocumentPart!.Document!.Body!;
        Assert.Equal(["41", "42", "43"], SectionRevisionIds(body));
        Assert.Contains("Upright section ends here.", body.InnerText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(OutputMode.Redline)]
    [InlineData(OutputMode.TrackRevisions)]
    public void InsertBeforeSectionBreakParagraph_WithSectPrChange_SucceedsWithoutCopyingSectionProperties(OutputMode mode)
    {
        var inv = new OpenXmlDocxInventoryReader(_safety, _hasher).ReadInventory(_sourcePath);
        DocxBlock p2 = inv.MainBodyBlocks[1];

        string outPath = Path.Combine(_rootDir, $"insert-before-{mode}.docx");
        IDocxPatcher patcher = mode == OutputMode.Redline
            ? new OpenXmlRedlinePatcher(_safety, _hasher)
            : new OpenXmlTrackedRevisionPatcher(_safety, _hasher);
        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, patcher);

        PatchExecutionResult result = useCase.Execute(new PatchPlan(
            PlanId: Guid.NewGuid(),
            SourceDocxPath: _sourcePath,
            OutputDocxPath: outPath,
            Mode: mode,
            Patches: [],
            InsertBlocks:
            [
                new InsertBlockPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p2.StructuralPath, p2.TextHash, p2.ContextHash),
                    InsertPosition.Before,
                    "Inserted before the section break.")
            ]));

        Assert.True(result.Succeeded, string.Join("; ", result.Errors));
        Assert.Equal(1, result.InsertedBlockCount);
        Assert.Empty(result.NewSdkErrors);

        using var outDoc = WordprocessingDocument.Open(outPath, false);
        Body body = outDoc.MainDocumentPart!.Document!.Body!;
        Assert.Equal(["41", "42", "43"], SectionRevisionIds(body));

        var paras = body.Elements<Paragraph>().ToList();
        Paragraph inserted = paras.Single(p => p.InnerText.Contains("Inserted before the section break.", StringComparison.Ordinal));
        Assert.Null(inserted.ParagraphProperties?.SectionProperties);
        // The section break itself is still on the original paragraph.
        Paragraph sectionPara = paras.Single(p => p.InnerText.Contains("Portrait section ends here.", StringComparison.Ordinal));
        Assert.NotNull(sectionPara.ParagraphProperties?.SectionProperties);
    }

    [Theory]
    [InlineData(OutputMode.Redline)]
    [InlineData(OutputMode.TrackRevisions)]
    public void SectionBreakParagraph_WithSectPrChange_StillProtectedFromDeleteAndInsertAfter(OutputMode mode)
    {
        var inv = new OpenXmlDocxInventoryReader(_safety, _hasher).ReadInventory(_sourcePath);
        DocxBlock p2 = inv.MainBodyBlocks[1];

        IDocxPatcher patcher = mode == OutputMode.Redline
            ? new OpenXmlRedlinePatcher(_safety, _hasher)
            : new OpenXmlTrackedRevisionPatcher(_safety, _hasher);
        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, patcher);

        string deleteOut = Path.Combine(_rootDir, $"delete-section-{mode}.docx");
        PatchExecutionResult deleteResult = useCase.Execute(new PatchPlan(
            PlanId: Guid.NewGuid(),
            SourceDocxPath: _sourcePath,
            OutputDocxPath: deleteOut,
            Mode: mode,
            Patches: [],
            DeleteBlocks:
            [
                new DeleteBlockPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p2.StructuralPath, p2.TextHash, p2.ContextHash),
                    p2.Text)
            ]));

        Assert.False(deleteResult.Succeeded);
        Assert.Contains(BlockReason.SectionBreakProtected, deleteResult.BlockReasons);
        Assert.False(File.Exists(deleteOut));

        string insertOut = Path.Combine(_rootDir, $"insert-after-section-{mode}.docx");
        PatchExecutionResult insertResult = useCase.Execute(new PatchPlan(
            PlanId: Guid.NewGuid(),
            SourceDocxPath: _sourcePath,
            OutputDocxPath: insertOut,
            Mode: mode,
            Patches: [],
            InsertBlocks:
            [
                new InsertBlockPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p2.StructuralPath, p2.TextHash, p2.ContextHash),
                    InsertPosition.After,
                    "Unsafe after the section break.")
            ]));

        Assert.False(insertResult.Succeeded);
        Assert.Contains(BlockReason.SectionBreakProtected, insertResult.BlockReasons);
        Assert.False(File.Exists(insertOut));
    }

    private static List<string?> SectionRevisionIds(Body body) =>
        body.Descendants()
            .Where(e => e.LocalName == "sectPrChange")
            .Select(e => e.GetAttributes().FirstOrDefault(a => a.LocalName == "id").Value)
            .ToList();
}
