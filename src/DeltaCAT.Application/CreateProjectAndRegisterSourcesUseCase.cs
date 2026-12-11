using DeltaCAT.Domain;

namespace DeltaCAT.Application;

public sealed record DocumentInput(string RoleName, string FilePath);

public sealed record CreateProjectRequest(
    string WorkspacePath,
    string ProjectName,
    IReadOnlyList<DocumentInput> Documents,
    OfflinePolicy? Policy = null,
    string Locale = "zh-TW->en-US",
    bool ValidateBatchRoles = false);

public sealed record RejectedDocument(
    string RoleName,
    string FilePath,
    string PreSha256,
    string PostSha256,
    DateTime PreLastWriteUtc,
    DateTime PostLastWriteUtc,
    IReadOnlyList<BlockReason> Reasons,
    IReadOnlyList<string> Details);

public sealed record ProjectCreationResult(
    bool Succeeded,
    string Status,
    ProjectManifest? Manifest,
    IReadOnlyList<RejectedDocument> RejectedDocuments,
    IReadOnlyList<BlockReason> BlockReasons,
    IReadOnlyList<string> Errors,
    string? ManifestPath,
    string? DatabasePath);

public sealed class CreateProjectAndRegisterSourcesUseCase(
    IFileHasher hasher,
    IDocxSafetyInspector inspector,
    IProjectRepository repository,
    IRevisionProjector? revisionProjector = null,
    IDocxInventoryReader? inventoryReader = null)
{
    public ProjectCreationResult ValidateBatchOnly(CreateProjectRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (failure, validatedInputs, warnings, loweredConfidence) = ValidateRequest(request);
        if (failure is not null)
        {
            return failure;
        }

        string workspaceFull = string.IsNullOrWhiteSpace(request.WorkspacePath)
            ? string.Empty
            : Path.GetFullPath(request.WorkspacePath);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var previewSources = validatedInputs
            .Select(v => new SourceVersion(
                Guid.Empty,
                v.Role,
                v.FullPath,
                string.Empty,
                v.PreSnap.Sha256,
                v.PreSnap.ByteSize,
                now))
            .ToArray();

        var previewManifest = new ProjectManifest(
            ProjectId: Guid.Empty,
            Name: request.ProjectName?.Trim() ?? string.Empty,
            Locale: string.IsNullOrWhiteSpace(request.Locale) ? "zh-TW->en-US" : request.Locale.Trim(),
            WorkspacePath: workspaceFull,
            OfflinePolicy: request.Policy ?? OfflinePolicy.DefaultOffline(),
            CreatedAtUtc: now,
            Sources: previewSources,
            LoweredAlignmentConfidence: loweredConfidence,
            Warnings: warnings);

        return new ProjectCreationResult(
            Succeeded: true,
            Status: "READY",
            Manifest: previewManifest,
            RejectedDocuments: [],
            BlockReasons: [],
            Errors: [],
            ManifestPath: null,
            DatabasePath: null);
    }

    public ProjectCreationResult Execute(CreateProjectRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (failure, validatedInputs, warnings, loweredConfidence) = ValidateRequest(request);
        if (failure is not null)
        {
            return failure;
        }

        OfflinePolicy effectivePolicy = request.Policy ?? OfflinePolicy.DefaultOffline();
        string workspaceFull = Path.GetFullPath(request.WorkspacePath);
        string vaultSourcesDir = Path.Combine(workspaceFull, "vault", "sources");
        Directory.CreateDirectory(vaultSourcesDir);

        var copiedFiles = new List<string>();
        var registeredSources = new List<SourceVersion>();
        var rejected = new List<RejectedDocument>();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        try
        {
            foreach (var (role, fullPath, preSnap) in validatedInputs)
            {
                string shortHash = preSnap.Sha256.Length >= 8 ? preSnap.Sha256[..8] : preSnap.Sha256;
                string vaultFileName = $"{role.ToCanonicalString()}_{shortHash}.docx";
                string vaultPath = Path.Combine(vaultSourcesDir, vaultFileName);

                CopyReadOnly(fullPath, vaultPath);
                copiedFiles.Add(vaultPath);

                string vaultHash = hasher.ComputeSha256(vaultPath);
                FileIntegritySnapshot postCopySnap = hasher.CaptureSnapshot(fullPath);

                if (!string.Equals(vaultHash, preSnap.Sha256, StringComparison.Ordinal) ||
                    !string.Equals(postCopySnap.Sha256, preSnap.Sha256, StringComparison.Ordinal) ||
                    postCopySnap.LastWriteTimeUtc != preSnap.LastWriteTimeUtc)
                {
                    CleanupFiles(copiedFiles);
                    var driftDetails = new[]
                    {
                        $"Hash invariance check failed for '{role.ToCanonicalString()}': pre={preSnap.Sha256}, post={postCopySnap.Sha256}, vault={vaultHash}."
                    };
                    rejected.Add(new RejectedDocument(
                        role.ToCanonicalString(),
                        fullPath,
                        preSnap.Sha256,
                        postCopySnap.Sha256,
                        preSnap.LastWriteTimeUtc,
                        postCopySnap.LastWriteTimeUtc,
                        [BlockReason.SourceHashDrift],
                        driftDetails));
                    return Blocked(rejected, [BlockReason.SourceHashDrift], driftDetails);
                }

                registeredSources.Add(new SourceVersion(
                    Id: Guid.NewGuid(),
                    Role: role,
                    OriginalPath: fullPath,
                    VaultPath: vaultPath,
                    Sha256: preSnap.Sha256,
                    ByteSize: preSnap.ByteSize,
                    RegisteredAtUtc: now));
            }

            Guid projectId = Guid.NewGuid();
            Guid batchId = Guid.NewGuid();
            var manifest = new ProjectManifest(
                ProjectId: projectId,
                Name: request.ProjectName.Trim(),
                Locale: string.IsNullOrWhiteSpace(request.Locale) ? "zh-TW->en-US" : request.Locale.Trim(),
                WorkspacePath: workspaceFull,
                OfflinePolicy: effectivePolicy,
                CreatedAtUtc: now,
                Sources: registeredSources,
                LoweredAlignmentConfidence: loweredConfidence,
                Warnings: warnings);

            ProjectPersistencePaths paths = repository.SaveProject(manifest, batchId);

            return new ProjectCreationResult(
                Succeeded: true,
                Status: "PASS",
                Manifest: manifest,
                RejectedDocuments: [],
                BlockReasons: [],
                Errors: [],
                ManifestPath: paths.ManifestPath,
                DatabasePath: paths.DatabasePath);
        }
        catch (Exception ex)
        {
            CleanupFiles(copiedFiles);
            return Blocked(rejected, [BlockReason.IoError], [ex.Message]);
        }
    }

    private (ProjectCreationResult? Failure, List<(DocumentRole Role, string FullPath, FileIntegritySnapshot PreSnap)> ValidatedInputs, List<string> Warnings, bool LoweredConfidence) ValidateRequest(CreateProjectRequest request)
    {
        var errors = new List<string>();
        var blockReasons = new List<BlockReason>();
        var rejected = new List<RejectedDocument>();

        if (string.IsNullOrWhiteSpace(request.WorkspacePath))
        {
            errors.Add("Workspace path is required.");
            blockReasons.Add(BlockReason.IoError);
        }

        if (string.IsNullOrWhiteSpace(request.ProjectName))
        {
            errors.Add("Project name is required.");
            blockReasons.Add(BlockReason.IoError);
        }

        if (request.Documents is null || request.Documents.Count == 0)
        {
            errors.Add("At least one source document must be specified.");
            blockReasons.Add(BlockReason.IoError);
        }

        if (errors.Count > 0)
        {
            return (Blocked(rejected, blockReasons, errors), [], [], false);
        }

        var seenRoles = new HashSet<DocumentRole>();
        var validatedInputs = new List<(DocumentRole Role, string FullPath, FileIntegritySnapshot PreSnap)>();

        foreach (DocumentInput doc in request.Documents!)
        {
            if (!DocumentRoleParser.TryParse(doc.RoleName, out DocumentRole role))
            {
                blockReasons.Add(BlockReason.InvalidRole);
                errors.Add($"Unsupported document role '{doc.RoleName}'.");
                continue;
            }

            if (!seenRoles.Add(role))
            {
                blockReasons.Add(BlockReason.DuplicateRole);
                errors.Add($"Duplicate document role '{role.ToCanonicalString()}'.");
                continue;
            }

            string fullPath = Path.GetFullPath(doc.FilePath);
            if (!File.Exists(fullPath))
            {
                blockReasons.Add(BlockReason.FileNotFound);
                errors.Add($"Source file not found for role '{role.ToCanonicalString()}': {fullPath}");
                rejected.Add(new RejectedDocument(
                    role.ToCanonicalString(),
                    fullPath,
                    string.Empty,
                    string.Empty,
                    DateTime.MinValue,
                    DateTime.MinValue,
                    [BlockReason.FileNotFound],
                    [$"File not found: {fullPath}"]));
                continue;
            }

            FileIntegritySnapshot preSnap = hasher.CaptureSnapshot(fullPath);
            SafetyValidationResult safety = inspector.Inspect(fullPath);
            FileIntegritySnapshot postInspectSnap = hasher.CaptureSnapshot(fullPath);

            var docReasons = new List<BlockReason>(safety.BlockReasons);
            var docDetails = new List<string>(safety.Details);

            if (!string.Equals(preSnap.Sha256, postInspectSnap.Sha256, StringComparison.Ordinal) ||
                preSnap.LastWriteTimeUtc != postInspectSnap.LastWriteTimeUtc)
            {
                docReasons.Add(BlockReason.SourceHashDrift);
                docDetails.Add($"Input file changed during inspection: pre={preSnap.Sha256}, post={postInspectSnap.Sha256}.");
            }

            if (!safety.IsSafe || docReasons.Count > 0)
            {
                blockReasons.AddRange(docReasons);
                errors.AddRange(docDetails);
                rejected.Add(new RejectedDocument(
                    role.ToCanonicalString(),
                    fullPath,
                    preSnap.Sha256,
                    postInspectSnap.Sha256,
                    preSnap.LastWriteTimeUtc,
                    postInspectSnap.LastWriteTimeUtc,
                    docReasons.Distinct().ToArray(),
                    docDetails));
                continue;
            }

            validatedInputs.Add((role, fullPath, preSnap));
        }

        if (rejected.Count > 0 || blockReasons.Count > 0)
        {
            return (Blocked(rejected, blockReasons, errors), validatedInputs, [], false);
        }

        var warnings = new List<string>();
        bool loweredConfidence = false;

        if (request.ValidateBatchRoles)
        {
            DocumentRole[] requiredRoles = [DocumentRole.old_en, DocumentRole.new_zh, DocumentRole.comparison];
            foreach (DocumentRole req in requiredRoles)
            {
                if (!seenRoles.Contains(req))
                {
                    blockReasons.Add(BlockReason.MissingRequiredRole);
                    errors.Add($"Missing required document role '{req.ToCanonicalString()}' (AC01).");
                }
            }

            if (blockReasons.Count > 0)
            {
                return (Blocked(rejected, blockReasons, errors), validatedInputs, warnings, loweredConfidence);
            }

            if (!seenRoles.Contains(DocumentRole.old_zh))
            {
                loweredConfidence = true;
                warnings.Add("Optional role 'old_zh' is absent; alignment confidence lowered (AC01).");
            }

            ValidateComparisonConsistency(validatedInputs, blockReasons, errors);
            if (blockReasons.Count > 0)
            {
                return (Blocked(rejected, blockReasons, errors), validatedInputs, warnings, loweredConfidence);
            }
        }

        return (null, validatedInputs, warnings, loweredConfidence);
    }

    private void ValidateComparisonConsistency(
        List<(DocumentRole Role, string FullPath, FileIntegritySnapshot PreSnap)> validatedInputs,
        List<BlockReason> blockReasons,
        List<string> errors)
    {
        if (revisionProjector is null || inventoryReader is null)
        {
            return;
        }

        var byRole = validatedInputs.ToDictionary(v => v.Role, v => v.FullPath);
        if (!byRole.TryGetValue(DocumentRole.comparison, out string? compPath))
        {
            return;
        }

        RevisionProjectionResult compProjection = revisionProjector.ProjectRevisions(compPath);
        if (compProjection.HasBlockingRevisions)
        {
            blockReasons.Add(BlockReason.UnsupportedRevision);
            errors.Add("Comparison document contains unsupported/blocking revisions that cannot be auto-projected.");
            return;
        }

        if (byRole.TryGetValue(DocumentRole.new_zh, out string? newZhPath))
        {
            DocxStructureInventory newZhInv = inventoryReader.ReadInventory(newZhPath);
            string compLatest = NormalizeBlockTexts(compProjection.Blocks.Select(b => b.LatestText));
            string newZhText = NormalizeBlockTexts(newZhInv.MainBodyBlocks.Select(b => b.Text));

            if (!string.Equals(compLatest, newZhText, StringComparison.Ordinal))
            {
                blockReasons.Add(BlockReason.ContradictoryComparison);
                errors.Add("Comparison latest/accepted projection contradicts new_zh body content.");
            }
        }

        if (byRole.TryGetValue(DocumentRole.old_zh, out string? oldZhPath))
        {
            DocxStructureInventory oldZhInv = inventoryReader.ReadInventory(oldZhPath);
            string compOriginal = NormalizeBlockTexts(compProjection.Blocks.Select(b => b.OriginalText));
            string oldZhText = NormalizeBlockTexts(oldZhInv.MainBodyBlocks.Select(b => b.Text));

            if (!string.Equals(compOriginal, oldZhText, StringComparison.Ordinal))
            {
                blockReasons.Add(BlockReason.ContradictoryComparison);
                errors.Add("Comparison original/rejected projection contradicts old_zh body content.");
            }
        }
    }

    private static string NormalizeBlockTexts(IEnumerable<string> texts) =>
        string.Join("\n", texts.Select(t => t.Trim()).Where(t => t.Length > 0));

    private static void CopyReadOnly(string sourcePath, string destinationPath)
    {
        using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
    }

    private static void CleanupFiles(IEnumerable<string> paths)
    {
        foreach (string p in paths)
        {
            try
            {
                if (File.Exists(p))
                {
                    File.Delete(p);
                }
            }
            catch
            {
                // Best-effort cleanup of failed staging copy; never touch original sources.
            }
        }
    }

    private static ProjectCreationResult Blocked(
        IReadOnlyList<RejectedDocument> rejected,
        IEnumerable<BlockReason> reasons,
        IEnumerable<string> errors) =>
        new(
            Succeeded: false,
            Status: "BLOCKED",
            Manifest: null,
            RejectedDocuments: rejected,
            BlockReasons: reasons.Distinct().ToArray(),
            Errors: errors.Distinct().ToArray(),
            ManifestPath: null,
            DatabasePath: null);
}
