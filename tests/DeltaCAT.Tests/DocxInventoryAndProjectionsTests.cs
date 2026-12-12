using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Tests;

public sealed class DocxInventoryAndProjectionsTests : IDisposable
{
    private readonly string _rootDir;
    private readonly string _s04Dir;
    private readonly string _s08Dir;
    private readonly string _s10Dir;
    private readonly Sha256FileHasher _hasher = new();
    private readonly DocxSafetyInspector _safety = new();

    public DocxInventoryAndProjectionsTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "deltacat-p0-002-tests-" + Guid.NewGuid().ToString("N"));
        _s04Dir = Path.Combine(_rootDir, "s04");
        _s08Dir = Path.Combine(_rootDir, "s08");
        _s10Dir = Path.Combine(_rootDir, "s10");
        SyntheticFixtureGenerator.GenerateS04Fixtures(_s04Dir);
        SyntheticFixtureGenerator.GenerateS08Fixtures(_s08Dir);
        SyntheticFixtureGenerator.GenerateS10Fixtures(_s10Dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    [Fact]
    public void S04_SimpleComparison_ProducesExpectedOriginalAndLatestProjections_WithoutMutatingInput()
    {
        string path = Path.Combine(_s04Dir, "comparison-simple.docx");
        FileIntegritySnapshot before = _hasher.CaptureSnapshot(path);

        var projector = new OpenXmlRevisionProjector(_safety, _hasher);
        RevisionProjectionResult projection = projector.ProjectRevisions(path);

        FileIntegritySnapshot after = _hasher.CaptureSnapshot(path);
        Assert.Equal(before.Sha256, after.Sha256);
        Assert.Equal(before.LastWriteTimeUtc, after.LastWriteTimeUtc);

        Assert.False(projection.HasBlockingRevisions);
        Assert.Empty(projection.UnsupportedRevisions);
        Assert.Equal(4, projection.Blocks.Count);

        Assert.Equal("Baseline paragraph unchanged.", projection.Blocks[0].OriginalText);
        Assert.Equal("Baseline paragraph unchanged.", projection.Blocks[0].LatestText);

        Assert.Equal("Revenue 100 million.", projection.Blocks[1].OriginalText);
        Assert.Equal("Revenue 120 million.", projection.Blocks[1].LatestText);
        Assert.True(projection.Blocks[1].HasSimpleDeletions);
        Assert.True(projection.Blocks[1].HasSimpleInsertions);

        Assert.Equal("Metric", projection.Blocks[2].OriginalText);
        Assert.Equal("Metric", projection.Blocks[2].LatestText);

        Assert.Equal("2024", projection.Blocks[3].OriginalText);
        Assert.Equal("2025", projection.Blocks[3].LatestText);
    }

    [Fact]
    public void S04_ComplexComparison_FlagsMoveAsBlocked_AndFormattingAsRecordedOnly()
    {
        string path = Path.Combine(_s04Dir, "comparison-complex.docx");
        FileIntegritySnapshot before = _hasher.CaptureSnapshot(path);

        var projector = new OpenXmlRevisionProjector(_safety, _hasher);
        RevisionProjectionResult projection = projector.ProjectRevisions(path);

        FileIntegritySnapshot after = _hasher.CaptureSnapshot(path);
        Assert.Equal(before.Sha256, after.Sha256);
        Assert.Equal(before.LastWriteTimeUtc, after.LastWriteTimeUtc);

        Assert.True(projection.HasBlockingRevisions);
        Assert.Contains(projection.UnsupportedRevisions, u => u.Kind == UnsupportedBoundaryKind.MoveRevision && u.IsBlocking);
        // Formatting revisions do not change projected text: recorded, not blocking.
        Assert.Contains(projection.UnsupportedRevisions, u => u.Kind == UnsupportedBoundaryKind.FormattingRevision && !u.IsBlocking);

        Assert.Equal("Simple part: old", projection.Blocks[0].OriginalText);
        Assert.Equal("Simple part: new", projection.Blocks[0].LatestText);
    }

    [Fact]
    public void S08_StoriesAndProtected_EnumeratesAllPartsHashesAndUnsupportedBoundaries()
    {
        string path = Path.Combine(_s08Dir, "stories-and-protected.docx");
        FileIntegritySnapshot before = _hasher.CaptureSnapshot(path);

        var reader = new OpenXmlDocxInventoryReader(_safety, _hasher);
        DocxStructureInventory inventory = reader.ReadInventory(path);

        FileIntegritySnapshot after = _hasher.CaptureSnapshot(path);
        Assert.Equal(before.Sha256, after.Sha256);
        Assert.Equal(before.LastWriteTimeUtc, after.LastWriteTimeUtc);

        Assert.Contains(inventory.Parts, p => p.PartUri == "/word/document.xml" && p.IsSupportedMainStory);
        Assert.Contains(inventory.Parts, p => p.PartUri == "/word/header1.xml" && !p.IsSupportedMainStory);
        Assert.Contains(inventory.Parts, p => p.PartUri == "/word/footer1.xml" && !p.IsSupportedMainStory);
        Assert.Contains(inventory.Parts, p => p.PartUri == "/word/footnotes.xml" && !p.IsSupportedMainStory);
        Assert.Contains(inventory.Parts, p => p.PartUri == "/word/endnotes.xml" && !p.IsSupportedMainStory);
        Assert.Contains(inventory.Parts, p => p.PartUri == "/word/comments.xml" && !p.IsSupportedMainStory);
        Assert.Contains(inventory.Parts, p => p.PartUri == "/word/settings.xml" && !p.IsSupportedMainStory);
        Assert.All(inventory.Parts, p => Assert.Equal(64, p.UncompressedSha256.Length));

        Assert.NotEmpty(inventory.MainBodyBlocks);
        Assert.All(inventory.MainBodyBlocks, b =>
        {
            Assert.False(string.IsNullOrWhiteSpace(b.TextHash));
            Assert.False(string.IsNullOrWhiteSpace(b.ContextHash));
        });

        UnsupportedBoundaryKind[] expectedKinds =
        [
            UnsupportedBoundaryKind.Header,
            UnsupportedBoundaryKind.Footer,
            UnsupportedBoundaryKind.Footnotes,
            UnsupportedBoundaryKind.Endnotes,
            UnsupportedBoundaryKind.Comments,
            UnsupportedBoundaryKind.TextBox,
            UnsupportedBoundaryKind.Field,
            UnsupportedBoundaryKind.FloatingObject,
            UnsupportedBoundaryKind.ContentControl,
            UnsupportedBoundaryKind.DocumentProtection
        ];

        foreach (UnsupportedBoundaryKind kind in expectedKinds)
        {
            Assert.Contains(inventory.UnsupportedBoundaries, b => b.Kind == kind);
        }
    }

    [Fact]
    public void InspectDocxUseCase_RejectsUnsafeDocx_AndPreservesInputHash()
    {
        string unsafePath = Path.Combine(_s10Dir, "zip-slip.docx");
        FileIntegritySnapshot before = _hasher.CaptureSnapshot(unsafePath);

        var useCase = new InspectDocxUseCase(
            _hasher,
            _safety,
            new OpenXmlDocxInventoryReader(_safety, _hasher),
            new OpenXmlRevisionProjector(_safety, _hasher));

        DocxInspectionOutcome outcome = useCase.Execute(unsafePath);

        FileIntegritySnapshot after = _hasher.CaptureSnapshot(unsafePath);
        Assert.False(outcome.Succeeded);
        Assert.Equal("BLOCKED", outcome.Status);
        Assert.Contains(BlockReason.ZipSlipPathTraversal, outcome.BlockReasons);
        Assert.Equal(before.Sha256, after.Sha256);
        Assert.Equal(before.LastWriteTimeUtc, after.LastWriteTimeUtc);
    }

    [Fact]
    public void S11_PairedMoveRange_ProjectsOriginalAndLatest()
    {
        string dir = Path.Combine(_rootDir, "s11-move");
        SyntheticFixtureGenerator.GenerateMoveFixtures(dir);
        var projector = new OpenXmlRevisionProjector(_safety, _hasher);

        RevisionProjectionResult projection = projector.ProjectRevisions(
            Path.Combine(dir, "comparison-move.docx"));

        Assert.False(projection.HasBlockingRevisions);
        Assert.Equal("Intro. Moved clause about AI governance.", projection.Blocks[0].OriginalText);
        Assert.Equal("Intro. ", projection.Blocks[0].LatestText);
        Assert.Equal("Closing. ", projection.Blocks[2].OriginalText);
        Assert.Equal("Closing. Moved clause about AI governance.", projection.Blocks[2].LatestText);
    }

    [Fact]
    public void S11_MoveRangeSpanningParagraphs_ProjectsOriginalAndLatest()
    {
        string dir = Path.Combine(_rootDir, "s11-move-span");
        SyntheticFixtureGenerator.GenerateMoveFixtures(dir);
        var projector = new OpenXmlRevisionProjector(_safety, _hasher);

        RevisionProjectionResult projection = projector.ProjectRevisions(
            Path.Combine(dir, "comparison-move-span.docx"));

        Assert.False(projection.HasBlockingRevisions);
        Assert.Equal("First moved paragraph.", projection.Blocks[0].OriginalText);
        Assert.Equal(string.Empty, projection.Blocks[0].LatestText);
        Assert.Equal("Second moved paragraph.", projection.Blocks[1].OriginalText);
        Assert.Equal(string.Empty, projection.Blocks[1].LatestText);
        Assert.Equal(string.Empty, projection.Blocks[3].OriginalText);
        Assert.Equal("First moved paragraph.", projection.Blocks[3].LatestText);
        Assert.Equal("Second moved paragraph.", projection.Blocks[4].LatestText);
    }

    [Fact]
    public void S11_UnpairedMoveRange_FailsClosed()
    {
        string dir = Path.Combine(_rootDir, "s11-move-unpaired");
        SyntheticFixtureGenerator.GenerateMoveFixtures(dir);
        var projector = new OpenXmlRevisionProjector(_safety, _hasher);

        RevisionProjectionResult projection = projector.ProjectRevisions(
            Path.Combine(dir, "comparison-move-unpaired.docx"));

        Assert.True(projection.HasBlockingRevisions);
        Assert.Contains(projection.UnsupportedRevisions,
            u => u.Kind == UnsupportedBoundaryKind.MoveRevision && u.IsBlocking);
    }

    [Fact]
    public void S13_SectionPropertyRevisions_AreRecordedNonBlocking_AndPreserveTextAndInput()
    {
        string dir = Path.Combine(_rootDir, "s13-section-revision");
        SyntheticFixtureGenerator.GenerateSectionRevisionFixtures(dir);
        string path = Path.Combine(dir, "comparison-section-revision.docx");
        FileIntegritySnapshot before = _hasher.CaptureSnapshot(path);
        var projector = new OpenXmlRevisionProjector(_safety, _hasher);

        RevisionProjectionResult projection = projector.ProjectRevisions(path);

        FileIntegritySnapshot after = _hasher.CaptureSnapshot(path);
        Assert.Equal(before.Sha256, after.Sha256);
        Assert.Equal(before.LastWriteTimeUtc, after.LastWriteTimeUtc);

        Assert.False(projection.HasBlockingRevisions);
        Assert.Equal(2, projection.UnsupportedRevisions.Count);
        Assert.All(projection.UnsupportedRevisions, u => Assert.Equal(UnsupportedBoundaryKind.SectionRevision, u.Kind));
        Assert.All(projection.UnsupportedRevisions, u => Assert.False(u.IsBlocking));
        Assert.Contains(projection.UnsupportedRevisions, u => u.StructuralPath == "/w:document/w:body/w:p[2]/w:sectPrChange");

        string[] expected =
        [
            "年報封面。",
            "直向章節結束於此。",
            "後續為橫向財務報表。",
            "附錄自此開始。",
        ];
        Assert.Equal(expected, projection.Blocks.Select(b => b.OriginalText));
        Assert.Equal(expected, projection.Blocks.Select(b => b.LatestText));
    }
}
