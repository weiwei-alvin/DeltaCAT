using System.Text.Json;
using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DeltaCAT.Tests;

public sealed class RedlinePatcherTests : IDisposable
{
    private readonly string _rootDir;
    private readonly string _s03Dir;
    private readonly string _sourcePath;
    private readonly Sha256FileHasher _hasher = new();
    private readonly DocxSafetyInspector _safety = new();

    public RedlinePatcherTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "deltacat-p0-003-tests-" + Guid.NewGuid().ToString("N"));
        _s03Dir = Path.Combine(_rootDir, "s03");
        SyntheticFixtureGenerator.GenerateS03Fixtures(_s03Dir);
        _sourcePath = Path.Combine(_s03Dir, "old_en.docx");
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    [Fact]
    public void S03_LocalReplaceText_RedlinesTargetOnly_PreservesColorsHyperlinkSpaceAndNonTargetParts()
    {
        DocxStructureInventory inv = new OpenXmlDocxInventoryReader(_safety, _hasher).ReadInventory(_sourcePath);
        DocxBlock p1 = inv.MainBodyBlocks[0];
        DocxBlock p2 = inv.MainBodyBlocks[1];

        int p1Start = p1.Text.IndexOf("NT$100 billion", StringComparison.Ordinal);
        int p1End = p1Start + "NT$100 billion".Length;
        int p2Start = p2.Text.IndexOf("middle target", StringComparison.Ordinal);
        int p2End = p2Start + "middle target".Length;

        string outPath = Path.Combine(_rootDir, "out-redline.docx");
        FileIntegritySnapshot preSource = _hasher.CaptureSnapshot(_sourcePath);

        var plan = new PatchPlan(
            PlanId: Guid.NewGuid(),
            SourceDocxPath: _sourcePath,
            OutputDocxPath: outPath,
            Mode: OutputMode.Redline,
            Patches:
            [
                new ReplaceTextPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p1.StructuralPath, p1.TextHash, p1.ContextHash),
                    p1Start,
                    p1End,
                    "NT$100 billion",
                    "NT$120 billion"),
                new ReplaceTextPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p2.StructuralPath, p2.TextHash, p2.ContextHash),
                    p2Start,
                    p2End,
                    "middle target",
                    "updated phrase ")
            ]);

        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlRedlinePatcher(_safety, _hasher));
        PatchExecutionResult result = useCase.Execute(plan);

        FileIntegritySnapshot postSource = _hasher.CaptureSnapshot(_sourcePath);
        Assert.Equal(preSource.Sha256, postSource.Sha256);
        Assert.Equal(preSource.LastWriteTimeUtc, postSource.LastWriteTimeUtc);

        Assert.True(result.Succeeded);
        Assert.Equal("PASS", result.Status);
        Assert.True(result.AnyTargetXmlModified);
        Assert.Empty(result.NewSdkErrors);
        Assert.True(File.Exists(outPath));

        // Non-target parts must remain bit-identical.
        foreach (PartHashComparison part in result.PartHashes)
        {
            if (string.Equals(part.PartUri, "/word/document.xml", StringComparison.OrdinalIgnoreCase))
            {
                Assert.True(part.Changed);
            }
            else
            {
                Assert.False(part.Changed);
                Assert.Equal(part.SourceSha256, part.OutputSha256);
            }
        }

        using var outDoc = WordprocessingDocument.Open(outPath, isEditable: false);
        var paragraphs = outDoc.MainDocumentPart!.Document!.Body!.Elements<Paragraph>().ToList();
        Paragraph outP1 = paragraphs[0];
        Paragraph outP2 = paragraphs[1];

        Assert.Equal("Baseline blue notice revenue was NT$120 billion in 2024. See Note 1", ReadParagraphAllText(outP1));
        Assert.Equal("Prefix   updated phrase    suffix", ReadParagraphAllText(outP2));

        var p1Runs = outP1.Elements<Run>().ToList();
        Assert.Contains(p1Runs, r => r.InnerText == "Baseline " && r.RunProperties?.Bold is not null && r.RunProperties?.Color is null);
        Assert.Contains(p1Runs, r => r.InnerText == "blue notice " && r.RunProperties?.Color?.Val?.Value == "0000FF");
        Assert.Contains(p1Runs, r => r.InnerText == "revenue was " && r.RunProperties?.Color is null);
        Assert.Contains(p1Runs, r => r.InnerText == "NT$120 billion" && r.RunProperties?.Color?.Val?.Value == "FF0000");
        Assert.Contains(p1Runs, r => r.InnerText == " in " && r.RunProperties?.Color is null);
        Assert.Contains(p1Runs, r => r.InnerText == "2024" && r.RunProperties?.Color?.Val?.Value == "FF0000");

        Hyperlink? hyperlink = outP1.Elements<Hyperlink>().SingleOrDefault();
        Assert.NotNull(hyperlink);
        Assert.Equal("SectionRef", hyperlink!.Anchor?.Value);
        Assert.Equal("See Note 1", hyperlink.InnerText);

        var p2Runs = outP2.Elements<Run>().ToList();
        Run updatedP2Run = p2Runs.Single(r => r.InnerText == "updated phrase ");
        Assert.Equal("FF0000", updatedP2Run.RunProperties?.Color?.Val?.Value);
        Assert.Equal(SpaceProcessingModeValues.Preserve, updatedP2Run.GetFirstChild<Text>()?.Space?.Value);
    }

    [Fact]
    public void S03_ColorConflictPolicy_BlockRejects_WhileOverwriteAndPreserveSucceed()
    {
        DocxStructureInventory inv = new OpenXmlDocxInventoryReader(_safety, _hasher).ReadInventory(_sourcePath);
        DocxBlock p1 = inv.MainBodyBlocks[0];
        int blueStart = p1.Text.IndexOf("blue notice", StringComparison.Ordinal);
        int blueEnd = blueStart + "blue notice".Length;

        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlRedlinePatcher(_safety, _hasher));

        string blockedOut = Path.Combine(_rootDir, "out-color-block.docx");
        PatchExecutionResult blocked = useCase.Execute(new PatchPlan(
            Guid.NewGuid(),
            _sourcePath,
            blockedOut,
            OutputMode.Redline,
            [
                new ReplaceTextPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p1.StructuralPath, p1.TextHash),
                    blueStart,
                    blueEnd,
                    "blue notice",
                    "green notice",
                    ColorConflictPolicy.Block)
            ]));

        Assert.False(blocked.Succeeded);
        Assert.Contains(BlockReason.ColorConflict, blocked.BlockReasons);
        Assert.False(File.Exists(blockedOut));

        string preserveOut = Path.Combine(_rootDir, "out-color-preserve.docx");
        PatchExecutionResult preserved = useCase.Execute(new PatchPlan(
            Guid.NewGuid(),
            _sourcePath,
            preserveOut,
            OutputMode.Redline,
            [
                new ReplaceTextPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p1.StructuralPath, p1.TextHash),
                    blueStart,
                    blueEnd,
                    "blue notice",
                    "blue alert",
                    ColorConflictPolicy.PreserveExisting)
            ]));

        Assert.True(preserved.Succeeded);
        using var preserveDoc = WordprocessingDocument.Open(preserveOut, false);
        var run = preserveDoc.MainDocumentPart!.Document!.Body!.Elements<Paragraph>().First().Elements<Run>()
            .Single(r => r.InnerText.Contains("blue alert", StringComparison.Ordinal));
        Assert.Equal("0000FF", run.RunProperties?.Color?.Val?.Value);
    }

    [Fact]
    public void S03_ProtectedBoundaryCrossing_IsBlocked()
    {
        DocxStructureInventory inv = new OpenXmlDocxInventoryReader(_safety, _hasher).ReadInventory(_sourcePath);
        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlRedlinePatcher(_safety, _hasher));

        // 1. Hyperlink crossing in p[1]
        DocxBlock p1 = inv.MainBodyBlocks[0];
        int linkCrossStart = p1.Text.IndexOf(". See", StringComparison.Ordinal);
        AssertBlocked(useCase, p1, linkCrossStart, linkCrossStart + 5, BlockReason.ProtectedBoundaryCrossed);

        // 2. Field in p[3] ("Page 1 end")
        DocxBlock p3 = inv.MainBodyBlocks[2];
        int fldStart = p3.Text.IndexOf("1", StringComparison.Ordinal);
        AssertBlocked(useCase, p3, fldStart, fldStart + 1, BlockReason.ProtectedBoundaryCrossed);

        // 3. Bookmark crossing in p[4] ("Before inside after")
        DocxBlock p4 = inv.MainBodyBlocks[3];
        int bmStart = p4.Text.IndexOf("Before inside", StringComparison.Ordinal);
        AssertBlocked(useCase, p4, bmStart, bmStart + "Before inside".Length, BlockReason.ProtectedBoundaryCrossed);

        // 4. Revision w:ins in p[6] ("Fixed inserted")
        DocxBlock p6 = inv.MainBodyBlocks[5];
        int insStart = p6.Text.IndexOf("inserted", StringComparison.Ordinal);
        AssertBlocked(useCase, p6, insStart, insStart + "inserted".Length, BlockReason.ProtectedBoundaryCrossed);
    }

    [Fact]
    public void S03_SurrogatePairSplit_StaleLocator_AndOutputOverwrite_AreBlocked()
    {
        DocxStructureInventory inv = new OpenXmlDocxInventoryReader(_safety, _hasher).ReadInventory(_sourcePath);
        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlRedlinePatcher(_safety, _hasher));

        // Surrogate pair in p[5] ("Surrogate test: \uD83D\uDE00 end")
        DocxBlock p5 = inv.MainBodyBlocks[4];
        int highIdx = p5.Text.IndexOf('\uD83D');
        Assert.True(highIdx >= 0);
        AssertBlocked(useCase, p5, highIdx + 1, highIdx + 2, BlockReason.InvalidUtf16Boundary);

        // Stale locator
        DocxBlock p1 = inv.MainBodyBlocks[0];
        int p1Start = p1.Text.IndexOf("NT$100", StringComparison.Ordinal);
        string staleOut = Path.Combine(_rootDir, "out-stale.docx");
        PatchExecutionResult stale = useCase.Execute(new PatchPlan(
            Guid.NewGuid(),
            _sourcePath,
            staleOut,
            OutputMode.Redline,
            [
                new ReplaceTextPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p1.StructuralPath, "0000deadbeef"),
                    p1Start,
                    p1Start + 6,
                    "NT$100",
                    "NT$200")
            ]));
        Assert.False(stale.Succeeded);
        Assert.Contains(BlockReason.StaleLocator, stale.BlockReasons);
        Assert.False(File.Exists(staleOut));

        // Output overwrite forbidden
        PatchExecutionResult overwrite = useCase.Execute(new PatchPlan(
            Guid.NewGuid(),
            _sourcePath,
            _sourcePath,
            OutputMode.Redline,
            [
                new ReplaceTextPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p1.StructuralPath, p1.TextHash),
                    p1Start,
                    p1Start + 6,
                    "NT$100",
                    "NT$200")
            ]));
        Assert.False(overwrite.Succeeded);
        Assert.Contains(BlockReason.OutputOverwriteForbidden, overwrite.BlockReasons);
    }

    [Fact]
    public void S03_NoOpDiff_DoesNotRewriteTargetXmlOrAnyZipPartHash()
    {
        DocxStructureInventory inv = new OpenXmlDocxInventoryReader(_safety, _hasher).ReadInventory(_sourcePath);
        DocxBlock p1 = inv.MainBodyBlocks[0];
        int p1Start = p1.Text.IndexOf("NT$100 billion", StringComparison.Ordinal);
        string outPath = Path.Combine(_rootDir, "out-noop.docx");

        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlRedlinePatcher(_safety, _hasher));
        PatchExecutionResult result = useCase.Execute(new PatchPlan(
            Guid.NewGuid(),
            _sourcePath,
            outPath,
            OutputMode.Redline,
            [
                new ReplaceTextPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p1.StructuralPath, p1.TextHash),
                    p1Start,
                    p1Start + "NT$100 billion".Length,
                    "NT$100 billion",
                    "NT$100 billion")
            ]));

        Assert.True(result.Succeeded);
        Assert.False(result.AnyTargetXmlModified);
        Assert.Single(result.ItemOutcomes);
        Assert.Equal(PatchOperationStatus.NoOp, result.ItemOutcomes[0].Status);
        Assert.All(result.PartHashes, p => Assert.False(p.Changed));
        Assert.Equal(_hasher.ComputeSha256(_sourcePath), result.OutputSha256);
    }

    private void AssertBlocked(
        ApplyPatchPlanUseCase useCase,
        DocxBlock block,
        int start,
        int end,
        BlockReason expectedReason)
    {
        string outPath = Path.Combine(_rootDir, $"out-blocked-{Guid.NewGuid():N}.docx");
        string slice = block.Text[start..end];
        PatchExecutionResult res = useCase.Execute(new PatchPlan(
            Guid.NewGuid(),
            _sourcePath,
            outPath,
            OutputMode.Redline,
            [
                new ReplaceTextPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", block.StructuralPath, block.TextHash),
                    start,
                    end,
                    slice,
                    "REPLACE")
            ]));

        Assert.False(res.Succeeded);
        Assert.Contains(expectedReason, res.BlockReasons);
        Assert.False(File.Exists(outPath));
    }

    private static string ReadParagraphAllText(Paragraph p)
    {
        return string.Concat(p.Descendants().Select(d => d switch
        {
            Text t => t.Text,
            DeletedText dt => dt.Text,
            _ => string.Empty
        }));
    }
}
