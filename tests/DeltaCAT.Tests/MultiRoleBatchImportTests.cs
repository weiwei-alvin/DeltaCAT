using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Tests;

public sealed class MultiRoleBatchImportTests : IDisposable
{
    private readonly string _rootDir;
    private readonly string _s09Dir;
    private readonly Sha256FileHasher _hasher = new();
    private readonly DocxSafetyInspector _safety = new();

    public MultiRoleBatchImportTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "deltacat-s09-tests-" + Guid.NewGuid().ToString("N"));
        _s09Dir = Path.Combine(_rootDir, "s09");
        SyntheticFixtureGenerator.GenerateS09Fixtures(_s09Dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    [Fact]
    public void ValidThreeDocConfig_WithoutOldZh_SucceedsWithLoweredConfidenceWarning()
    {
        string ws = Path.Combine(_rootDir, "ws-3doc");
        var useCase = BuildUseCase();

        ProjectCreationResult result = useCase.Execute(new CreateProjectRequest(
            WorkspacePath: ws,
            ProjectName: "S09-ThreeDoc",
            Documents:
            [
                new("old_en", Path.Combine(_s09Dir, "old_en.docx")),
                new("new_zh", Path.Combine(_s09Dir, "new_zh.docx")),
                new("comparison", Path.Combine(_s09Dir, "comparison-matching.docx")),
            ],
            ValidateBatchRoles: true));

        Assert.True(result.Succeeded);
        Assert.Equal("PASS", result.Status);
        Assert.NotNull(result.Manifest);
        Assert.True(result.Manifest!.LoweredAlignmentConfidence);
        Assert.Contains(result.Manifest.Warnings, w => w.Contains("old_zh", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ValidFourDocConfig_WithMatchingComparison_SucceedsWithFullConfidence()
    {
        string ws = Path.Combine(_rootDir, "ws-4doc");
        var useCase = BuildUseCase();

        ProjectCreationResult result = useCase.Execute(new CreateProjectRequest(
            WorkspacePath: ws,
            ProjectName: "S09-FourDoc",
            Documents:
            [
                new("old_zh", Path.Combine(_s09Dir, "old_zh.docx")),
                new("old_en", Path.Combine(_s09Dir, "old_en.docx")),
                new("new_zh", Path.Combine(_s09Dir, "new_zh.docx")),
                new("comparison", Path.Combine(_s09Dir, "comparison-matching.docx")),
            ],
            ValidateBatchRoles: true));

        Assert.True(result.Succeeded);
        Assert.False(result.Manifest!.LoweredAlignmentConfidence);
        Assert.Empty(result.Manifest.Warnings);
    }

    [Fact]
    public void ComparisonWithSectionPropertyRevisions_IsAccepted()
    {
        string dir = Path.Combine(_rootDir, "s13-section-revision");
        SyntheticFixtureGenerator.GenerateSectionRevisionFixtures(dir);
        string ws = Path.Combine(_rootDir, "ws-section-revision");

        ProjectCreationResult result = BuildUseCase().Execute(new CreateProjectRequest(
            WorkspacePath: ws,
            ProjectName: "S13-SectionRevision",
            Documents:
            [
                new("old_zh", Path.Combine(dir, "old_zh.docx")),
                new("old_en", Path.Combine(dir, "old_en.docx")),
                new("new_zh", Path.Combine(dir, "new_zh.docx")),
                new("comparison", Path.Combine(dir, "comparison-section-revision.docx")),
            ],
            ValidateBatchRoles: true));

        Assert.True(result.Succeeded);
        Assert.Equal("PASS", result.Status);
        Assert.DoesNotContain(BlockReason.UnsupportedRevision, result.BlockReasons);
    }

    [Fact]
    public void MissingRequiredRole_IsBlocked()
    {
        string ws = Path.Combine(_rootDir, "ws-missing");
        var useCase = BuildUseCase();

        ProjectCreationResult result = useCase.Execute(new CreateProjectRequest(
            WorkspacePath: ws,
            ProjectName: "S09-MissingRequired",
            Documents:
            [
                new("old_en", Path.Combine(_s09Dir, "old_en.docx")),
                new("new_zh", Path.Combine(_s09Dir, "new_zh.docx")),
            ],
            ValidateBatchRoles: true));

        Assert.False(result.Succeeded);
        Assert.Equal("BLOCKED", result.Status);
        Assert.Contains(BlockReason.MissingRequiredRole, result.BlockReasons);
        Assert.False(File.Exists(Path.Combine(ws, "manifest.json")));
    }

    [Fact]
    public void ContradictoryComparison_IsBlocked_AndInputsUnchanged()
    {
        string ws = Path.Combine(_rootDir, "ws-contradictory");
        string compPath = Path.Combine(_s09Dir, "comparison-contradictory.docx");
        FileIntegritySnapshot before = _hasher.CaptureSnapshot(compPath);

        var useCase = BuildUseCase();
        ProjectCreationResult result = useCase.Execute(new CreateProjectRequest(
            WorkspacePath: ws,
            ProjectName: "S09-Contradictory",
            Documents:
            [
                new("old_zh", Path.Combine(_s09Dir, "old_zh.docx")),
                new("old_en", Path.Combine(_s09Dir, "old_en.docx")),
                new("new_zh", Path.Combine(_s09Dir, "new_zh.docx")),
                new("comparison", compPath),
            ],
            ValidateBatchRoles: true));

        FileIntegritySnapshot after = _hasher.CaptureSnapshot(compPath);
        Assert.False(result.Succeeded);
        Assert.Equal("BLOCKED", result.Status);
        Assert.Contains(BlockReason.ContradictoryComparison, result.BlockReasons);
        Assert.Equal(before.Sha256, after.Sha256);
        Assert.Equal(before.LastWriteTimeUtc, after.LastWriteTimeUtc);
        Assert.False(File.Exists(Path.Combine(ws, "manifest.json")));
    }

    private CreateProjectAndRegisterSourcesUseCase BuildUseCase() =>
        new(
            _hasher,
            _safety,
            new LocalProjectRepository(),
            new OpenXmlRevisionProjector(_safety, _hasher),
            new OpenXmlDocxInventoryReader(_safety, _hasher));
}
