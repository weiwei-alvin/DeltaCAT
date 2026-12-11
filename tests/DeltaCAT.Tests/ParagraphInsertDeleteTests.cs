using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DeltaCAT.Tests;

public sealed class ParagraphInsertDeleteTests : IDisposable
{
    private readonly string _rootDir;
    private readonly string _s05Dir;
    private readonly string _sourcePath;
    private readonly string _goldenPath;
    private readonly Sha256FileHasher _hasher = new();
    private readonly DocxSafetyInspector _safety = new();

    public ParagraphInsertDeleteTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "deltacat-p0-005-tests-" + Guid.NewGuid().ToString("N"));
        _s05Dir = Path.Combine(_rootDir, "s05");
        SyntheticFixtureGenerator.GenerateS05Fixtures(_s05Dir);
        _sourcePath = Path.Combine(_s05Dir, "old_en.docx");
        _goldenPath = Path.Combine(_s05Dir, "golden_en.docx");
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    [Fact]
    public void S05_Redline_InsertAndDeleteParagraphs_MatchesGolden_AndPreservesNumberingAndSections()
    {
        var invReader = new OpenXmlDocxInventoryReader(_safety, _hasher);
        DocxStructureInventory sourceInv = invReader.ReadInventory(_sourcePath);
        DocxStructureInventory goldenInv = invReader.ReadInventory(_goldenPath);

        DocxBlock p2 = sourceInv.MainBodyBlocks[1];
        DocxBlock p3 = sourceInv.MainBodyBlocks[2];
        DocxBlock p9 = sourceInv.MainBodyBlocks[8];

        string outPath = Path.Combine(_rootDir, "s05-redline.docx");
        FileIntegritySnapshot preSnap = _hasher.CaptureSnapshot(_sourcePath);

        var plan = new PatchPlan(
            PlanId: Guid.NewGuid(),
            SourceDocxPath: _sourcePath,
            OutputDocxPath: outPath,
            Mode: OutputMode.Redline,
            Patches: [],
            InsertBlocks:
            [
                new InsertBlockPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p2.StructuralPath, p2.TextHash, p2.ContextHash),
                    InsertPosition.After,
                    "Inserted numbered item.",
                    InheritStyle: true,
                    InheritNumbering: true),
                new InsertBlockPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p9.StructuralPath, p9.TextHash, p9.ContextHash),
                    InsertPosition.After,
                    "Inserted trailing note.",
                    InheritStyle: true,
                    InheritNumbering: false)
            ],
            DeleteBlocks:
            [
                new DeleteBlockPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p3.StructuralPath, p3.TextHash, p3.ContextHash),
                    "Second numbered item to delete.")
            ]);

        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlRedlinePatcher(_safety, _hasher));
        PatchExecutionResult result = useCase.Execute(plan);

        FileIntegritySnapshot postSnap = _hasher.CaptureSnapshot(_sourcePath);
        Assert.Equal(preSnap.Sha256, postSnap.Sha256);
        Assert.Equal(preSnap.LastWriteTimeUtc, postSnap.LastWriteTimeUtc);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.InsertedBlockCount);
        Assert.Equal(1, result.DeletedBlockCount);
        Assert.Equal(["Second numbered item to delete."], result.DeletedParagraphTexts);
        Assert.Empty(result.NewSdkErrors);

        foreach (string unchanged in new[] { "/word/numbering.xml", "/word/styles.xml", "/_rels/.rels" })
        {
            Assert.False(result.PartHashes.Single(p => p.PartUri == unchanged).Changed);
        }

        DocxStructureInventory outInv = invReader.ReadInventory(outPath);
        Assert.Equal(goldenInv.MainBodyBlocks.Select(b => b.Text), outInv.MainBodyBlocks.Select(b => b.Text));

        using var outDoc = WordprocessingDocument.Open(outPath, false);
        var outParas = outDoc.MainDocumentPart!.Document!.Body!.Elements<Paragraph>().ToList();
        // Inserted numbered paragraph (index 2) keeps ListParagraph + numId=1 + FF0000 red run.
        Paragraph insertedNumbered = outParas[2];
        Assert.Equal("ListParagraph", insertedNumbered.ParagraphProperties?.ParagraphStyleId?.Val?.Value);
        Assert.Equal(1, insertedNumbered.ParagraphProperties?.NumberingProperties?.NumberingId?.Val?.Value);
        Assert.Equal("FF0000", insertedNumbered.Elements<Run>().Single().RunProperties?.Color?.Val?.Value);

        // Deleted paragraph must be physically gone.
        Assert.DoesNotContain(outParas, p => p.InnerText.Contains("Second numbered item to delete.", StringComparison.Ordinal));
        // Section break paragraph (index 4) still has w:sectPr.
        Assert.NotNull(outParas[4].ParagraphProperties?.SectionProperties);
    }

    [Fact]
    public void S05_TrackRevisions_InsertAndDeleteParagraphs_EmitsParagraphMarkRevisionsWithUniqueIds()
    {
        var invReader = new OpenXmlDocxInventoryReader(_safety, _hasher);
        DocxStructureInventory sourceInv = invReader.ReadInventory(_sourcePath);

        DocxBlock p2 = sourceInv.MainBodyBlocks[1];
        DocxBlock p3 = sourceInv.MainBodyBlocks[2];
        DocxBlock p9 = sourceInv.MainBodyBlocks[8];

        string outPath = Path.Combine(_rootDir, "s05-tracked.docx");
        DateTimeOffset ts = new(2026, 12, 9, 1, 30, 0, TimeSpan.Zero);

        var plan = new PatchPlan(
            PlanId: Guid.NewGuid(),
            SourceDocxPath: _sourcePath,
            OutputDocxPath: outPath,
            Mode: OutputMode.TrackRevisions,
            Patches: [],
            RevisionAuthor: "DeltaCAT-Tester",
            RevisionTimestampUtc: ts,
            InsertBlocks:
            [
                new InsertBlockPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p2.StructuralPath, p2.TextHash, p2.ContextHash),
                    InsertPosition.After,
                    "Inserted numbered item.",
                    InheritStyle: true,
                    InheritNumbering: true),
                new InsertBlockPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p9.StructuralPath, p9.TextHash, p9.ContextHash),
                    InsertPosition.After,
                    "Inserted trailing note.",
                    InheritStyle: true,
                    InheritNumbering: false)
            ],
            DeleteBlocks:
            [
                new DeleteBlockPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p3.StructuralPath, p3.TextHash, p3.ContextHash),
                    "Second numbered item to delete.")
            ]);

        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlTrackedRevisionPatcher(_safety, _hasher));
        PatchExecutionResult result = useCase.Execute(plan);

        Assert.True(result.Succeeded);
        Assert.True(result.TrackRevisionsSettingEnabled);
        Assert.Equal(2, result.InsertedBlockCount);
        Assert.Equal(1, result.DeletedBlockCount);
        Assert.Empty(result.NewSdkErrors);
        Assert.False(result.PartHashes.Single(p => p.PartUri == "/word/numbering.xml").Changed);

        using var outDoc = WordprocessingDocument.Open(outPath, false);
        Body body = outDoc.MainDocumentPart!.Document!.Body!;
        var outParas = body.Elements<Paragraph>().ToList();

        // Inserted numbered paragraph (index 2) has pPr/rPr/w:ins + w:ins body run + numPr.
        Paragraph insertedPara = outParas[2];
        Assert.NotNull(insertedPara.ParagraphProperties?.ParagraphMarkRunProperties?.GetFirstChild<Inserted>());
        Assert.Single(insertedPara.Elements<InsertedRun>());
        Assert.Equal(1, insertedPara.ParagraphProperties?.NumberingProperties?.NumberingId?.Val?.Value);

        // Deleted paragraph (index 3) has pPr/rPr/w:del + w:del/w:r/w:delText.
        Paragraph deletedPara = outParas[3];
        Assert.NotNull(deletedPara.ParagraphProperties?.ParagraphMarkRunProperties?.GetFirstChild<Deleted>());
        Assert.Single(deletedPara.Elements<DeletedRun>());
        Assert.NotEmpty(deletedPara.Descendants<DeletedText>());
        Assert.Empty(deletedPara.Elements<Run>());

        // All revision IDs across paragraph marks and body runs must be unique.
        var ids = body.Descendants()
            .Where(e => e is Inserted or Deleted or InsertedRun or DeletedRun)
            .Select(e => e.GetAttributes().FirstOrDefault(a => a.LocalName == "id").Value)
            .ToList();
        Assert.Equal(6, ids.Count); // 2*(pPr ins + run ins) + 1*(pPr del + run del)
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void S05_AmbiguousDuplicate_SectionBreak_AndProtectedElements_AreBlocked()
    {
        var invReader = new OpenXmlDocxInventoryReader(_safety, _hasher);
        DocxStructureInventory sourceInv = invReader.ReadInventory(_sourcePath);

        DocxBlock p5Sect = sourceInv.MainBodyBlocks[4];
        DocxBlock p6Dup = sourceInv.MainBodyBlocks[5];
        DocxBlock p8Bookmark = sourceInv.MainBodyBlocks[7];

        var redlineUseCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlRedlinePatcher(_safety, _hasher));

        // 1. Delete paragraph containing section break
        string outSectDel = Path.Combine(_rootDir, "blocked-sect-del.docx");
        PatchExecutionResult sectDel = redlineUseCase.Execute(new PatchPlan(
            Guid.NewGuid(), _sourcePath, outSectDel, OutputMode.Redline, [],
            DeleteBlocks: [new DeleteBlockPatch(Guid.NewGuid(), new BlockLocator("/word/document.xml", p5Sect.StructuralPath, p5Sect.TextHash), p5Sect.Text)]));
        Assert.False(sectDel.Succeeded);
        Assert.Contains(BlockReason.SectionBreakProtected, sectDel.BlockReasons);
        Assert.False(File.Exists(outSectDel));

        // 2. Insert After paragraph containing section break
        string outSectIns = Path.Combine(_rootDir, "blocked-sect-ins.docx");
        PatchExecutionResult sectIns = redlineUseCase.Execute(new PatchPlan(
            Guid.NewGuid(), _sourcePath, outSectIns, OutputMode.Redline, [],
            InsertBlocks: [new InsertBlockPatch(Guid.NewGuid(), new BlockLocator("/word/document.xml", p5Sect.StructuralPath, p5Sect.TextHash), InsertPosition.After, "Unsafe after sectPr")]));
        Assert.False(sectIns.Succeeded);
        Assert.Contains(BlockReason.SectionBreakProtected, sectIns.BlockReasons);
        Assert.False(File.Exists(outSectIns));

        // 3. Duplicate/ambiguous paragraph without unique context disambiguation
        string outDup = Path.Combine(_rootDir, "blocked-dup.docx");
        PatchExecutionResult dup = redlineUseCase.Execute(new PatchPlan(
            Guid.NewGuid(), _sourcePath, outDup, OutputMode.Redline, [],
            DeleteBlocks: [new DeleteBlockPatch(Guid.NewGuid(), new BlockLocator("/word/document.xml", p6Dup.StructuralPath, p6Dup.TextHash), p6Dup.Text)]));
        Assert.False(dup.Succeeded);
        Assert.Contains(BlockReason.AmbiguousLocator, dup.BlockReasons);
        Assert.False(File.Exists(outDup));

        // 4. Protected bookmark inside paragraph
        string outBm = Path.Combine(_rootDir, "blocked-bm.docx");
        PatchExecutionResult bm = redlineUseCase.Execute(new PatchPlan(
            Guid.NewGuid(), _sourcePath, outBm, OutputMode.Redline, [],
            DeleteBlocks: [new DeleteBlockPatch(Guid.NewGuid(), new BlockLocator("/word/document.xml", p8Bookmark.StructuralPath, p8Bookmark.TextHash), p8Bookmark.Text)]));
        Assert.False(bm.Succeeded);
        Assert.Contains(BlockReason.ProtectedBoundaryCrossed, bm.BlockReasons);
        Assert.False(File.Exists(outBm));

        // 5. Deleting terminal paragraph directly before body w:sectPr in TrackRevisions mode
        DocxBlock p9Terminal = sourceInv.MainBodyBlocks[8];
        var trackUseCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlTrackedRevisionPatcher(_safety, _hasher));
        string outTermDel = Path.Combine(_rootDir, "blocked-terminal-del.docx");
        PatchExecutionResult termDel = trackUseCase.Execute(new PatchPlan(
            Guid.NewGuid(), _sourcePath, outTermDel, OutputMode.TrackRevisions, [],
            DeleteBlocks: [new DeleteBlockPatch(Guid.NewGuid(), new BlockLocator("/word/document.xml", p9Terminal.StructuralPath, p9Terminal.TextHash), p9Terminal.Text)]));
        Assert.False(termDel.Succeeded);
        Assert.Contains(BlockReason.SectionBreakProtected, termDel.BlockReasons);
        Assert.False(File.Exists(outTermDel));
    }
}
