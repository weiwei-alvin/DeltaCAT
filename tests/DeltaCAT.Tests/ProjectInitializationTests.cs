using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;
using Microsoft.Data.Sqlite;

namespace DeltaCAT.Tests;

public sealed class ProjectInitializationTests : IDisposable
{
    private readonly string _rootDir;
    private readonly string _fixturesDir;
    private readonly Sha256FileHasher _hasher = new();
    private readonly DocxSafetyInspector _inspector = new();

    public ProjectInitializationTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "deltacat-init-tests-" + Guid.NewGuid().ToString("N"));
        _fixturesDir = Path.Combine(_rootDir, "fixtures");
        SyntheticFixtureGenerator.GenerateS10Fixtures(_fixturesDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    [Fact]
    public void ValidS10Sources_RegisterByRole_WithOfflinePolicy_SqliteForeignKeys_AndUnchangedInputs()
    {
        string workspace = Path.Combine(_rootDir, "workspace-valid");
        var repository = new LocalProjectRepository();
        var useCase = new CreateProjectAndRegisterSourcesUseCase(_hasher, _inspector, repository);

        var inputs = new List<DocumentInput>
        {
            new("old_zh", Path.Combine(_fixturesDir, "old_zh.docx")),
            new("old_en", Path.Combine(_fixturesDir, "old_en.docx")),
            new("new_zh", Path.Combine(_fixturesDir, "new_zh.docx")),
            new("comparison", Path.Combine(_fixturesDir, "comparison.docx")),
        };

        var beforeSnapshots = inputs.ToDictionary(
            i => i.RoleName,
            i => _hasher.CaptureSnapshot(i.FilePath));

        ProjectCreationResult result = useCase.Execute(new CreateProjectRequest(
            WorkspacePath: workspace,
            ProjectName: "S10-AnnualReport",
            Documents: inputs));

        Assert.True(result.Succeeded);
        Assert.Equal("PASS", result.Status);
        Assert.NotNull(result.Manifest);
        Assert.True(result.Manifest!.OfflinePolicy.IsOfflineDefault);
        Assert.False(result.Manifest.OfflinePolicy.AllowOutboundNetwork);
        Assert.False(result.Manifest.OfflinePolicy.AiEnabled);
        Assert.Equal(4, result.Manifest.Sources.Count);
        Assert.True(File.Exists(result.ManifestPath));
        Assert.True(File.Exists(result.DatabasePath));

        foreach (var input in inputs)
        {
            var after = _hasher.CaptureSnapshot(input.FilePath);
            Assert.Equal(beforeSnapshots[input.RoleName].Sha256, after.Sha256);
            Assert.Equal(beforeSnapshots[input.RoleName].LastWriteTimeUtc, after.LastWriteTimeUtc);

            SourceVersion registered = result.Manifest.Sources.Single(s =>
                string.Equals(s.Role.ToCanonicalString(), input.RoleName, StringComparison.Ordinal));
            Assert.Equal(beforeSnapshots[input.RoleName].Sha256, registered.Sha256);
            Assert.True(File.Exists(registered.VaultPath));
            Assert.Equal(beforeSnapshots[input.RoleName].Sha256, _hasher.ComputeSha256(registered.VaultPath));
        }

        // Verify SQLite PRAGMA foreign_keys = ON enforcement.
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = result.DatabasePath,
            Pooling = false
        };
        using var conn = new SqliteConnection(csb.ToString());
        conn.Open();
        using (var pragmaCmd = conn.CreateCommand())
        {
            pragmaCmd.CommandText = "PRAGMA foreign_keys = ON;";
            pragmaCmd.ExecuteNonQuery();
        }
        using (var insertInvalid = conn.CreateCommand())
        {
            insertInvalid.CommandText =
                "INSERT INTO DocumentVersions (Id, BatchId, Role, OriginalPath, VaultPath, Sha256, ByteSize, RevisionPolicy, RegisteredAtUtc) " +
                "VALUES ($id, $batchId, 'old_zh', 'x', 'y', '0000', 10, 'PreserveBaseline', '2026-12-09T00:00:00Z');";
            insertInvalid.Parameters.AddWithValue("$id", Guid.NewGuid().ToString());
            insertInvalid.Parameters.AddWithValue("$batchId", Guid.NewGuid().ToString());
            Assert.Throws<SqliteException>(() => insertInvalid.ExecuteNonQuery());
        }
    }

    [Theory]
    [InlineData("corrupt.docx", BlockReason.InvalidZip)]
    [InlineData("not-a-docx.docx", BlockReason.NotADocx)]
    [InlineData("encrypted-ole.docx", BlockReason.EncryptedOle2)]
    [InlineData("zip-slip.docx", BlockReason.ZipSlipPathTraversal)]
    [InlineData("external-rel.docx", BlockReason.UnsafeExternalRelationship)]
    [InlineData("zip-bomb.docx", BlockReason.ZipBombLimitExceeded)]
    [InlineData("macro-embedded.docx", BlockReason.EmbeddedMacro)]
    public void NegativeFixture_BlocksProjectInitialization_LeavesInputsAndWorkspaceClean(
        string badFixtureName,
        BlockReason expectedReason)
    {
        string workspace = Path.Combine(_rootDir, "workspace-bad-" + Path.GetFileNameWithoutExtension(badFixtureName));
        var repository = new LocalProjectRepository();
        var useCase = new CreateProjectAndRegisterSourcesUseCase(_hasher, _inspector, repository);

        var inputs = new List<DocumentInput>
        {
            new("old_zh", Path.Combine(_fixturesDir, "old_zh.docx")),
            new("new_zh", Path.Combine(_fixturesDir, badFixtureName)),
        };

        var beforeSnapshots = inputs.ToDictionary(
            i => i.RoleName,
            i => _hasher.CaptureSnapshot(i.FilePath));

        ProjectCreationResult result = useCase.Execute(new CreateProjectRequest(
            WorkspacePath: workspace,
            ProjectName: "S10-Negative",
            Documents: inputs));

        Assert.False(result.Succeeded);
        Assert.Equal("BLOCKED", result.Status);
        Assert.Contains(expectedReason, result.BlockReasons);
        Assert.Null(result.Manifest);
        Assert.False(File.Exists(Path.Combine(workspace, "manifest.json")));
        Assert.False(File.Exists(Path.Combine(workspace, "deltacat.db")));

        foreach (var input in inputs)
        {
            var after = _hasher.CaptureSnapshot(input.FilePath);
            Assert.Equal(beforeSnapshots[input.RoleName].Sha256, after.Sha256);
            Assert.Equal(beforeSnapshots[input.RoleName].LastWriteTimeUtc, after.LastWriteTimeUtc);
        }
    }

    [Fact]
    public void AllSixDocumentRoles_AreAccepted_AndInvalidOrDuplicateRolesAreBlocked()
    {
        string workspace = Path.Combine(_rootDir, "workspace-roles");
        var repository = new LocalProjectRepository();
        var useCase = new CreateProjectAndRegisterSourcesUseCase(_hasher, _inspector, repository);

        string validDoc = Path.Combine(_fixturesDir, "old_zh.docx");
        var allSix = new List<DocumentInput>
        {
            new("old_zh", validDoc),
            new("old_en", Path.Combine(_fixturesDir, "old_en.docx")),
            new("new_zh", Path.Combine(_fixturesDir, "new_zh.docx")),
            new("comparison", Path.Combine(_fixturesDir, "comparison.docx")),
            new("reference", validDoc),
            new("golden_en", Path.Combine(_fixturesDir, "old_en.docx")),
        };

        ProjectCreationResult ok = useCase.Execute(new CreateProjectRequest(workspace, "AllRoles", allSix));
        Assert.True(ok.Succeeded);
        Assert.Equal(6, ok.Manifest!.Sources.Count);

        ProjectCreationResult invalidRole = useCase.Execute(new CreateProjectRequest(
            Path.Combine(_rootDir, "workspace-badrole"),
            "BadRole",
            [new("unknown_role", validDoc)]));
        Assert.False(invalidRole.Succeeded);
        Assert.Contains(BlockReason.InvalidRole, invalidRole.BlockReasons);

        ProjectCreationResult duplicateRole = useCase.Execute(new CreateProjectRequest(
            Path.Combine(_rootDir, "workspace-duprole"),
            "DupRole",
            [new("old_zh", validDoc), new("old_zh", validDoc)]));
        Assert.False(duplicateRole.Succeeded);
        Assert.Contains(BlockReason.DuplicateRole, duplicateRole.BlockReasons);
    }

    private sealed class MutatingFileHasher(string fileToMutate, IFileHasher inner) : IFileHasher
    {
        private int _calls;

        public string ComputeSha256(string filePath) => inner.ComputeSha256(filePath);

        public FileIntegritySnapshot CaptureSnapshot(string filePath)
        {
            var snap = inner.CaptureSnapshot(filePath);
            if (string.Equals(filePath, fileToMutate, StringComparison.OrdinalIgnoreCase))
            {
                _calls++;
                if (_calls == 2)
                {
                    File.AppendAllBytes(fileToMutate, [0x00]);
                    return inner.CaptureSnapshot(fileToMutate);
                }
            }
            return snap;
        }
    }

    [Fact]
    public void SourceHashDriftDuringImport_FailsClosed_WithoutPersistingManifest()
    {
        string targetCopy = Path.Combine(_rootDir, "mutable_old_zh.docx");
        File.Copy(Path.Combine(_fixturesDir, "old_zh.docx"), targetCopy);

        string workspace = Path.Combine(_rootDir, "workspace-drift");
        var mutatingHasher = new MutatingFileHasher(targetCopy, _hasher);
        var useCase = new CreateProjectAndRegisterSourcesUseCase(mutatingHasher, _inspector, new LocalProjectRepository());

        ProjectCreationResult result = useCase.Execute(new CreateProjectRequest(
            WorkspacePath: workspace,
            ProjectName: "DriftTest",
            Documents: [new("old_zh", targetCopy)]));

        Assert.False(result.Succeeded);
        Assert.Equal("BLOCKED", result.Status);
        Assert.Contains(BlockReason.SourceHashDrift, result.BlockReasons);
        Assert.False(File.Exists(Path.Combine(workspace, "manifest.json")));
    }
}
