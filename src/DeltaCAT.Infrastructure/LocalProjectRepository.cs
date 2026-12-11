using System.Text.Json;
using System.Text.Json.Serialization;
using DeltaCAT.Application;
using DeltaCAT.Domain;
using Microsoft.Data.Sqlite;

namespace DeltaCAT.Infrastructure;

public sealed class LocalProjectRepository(string? defaultDbPath = null) : IProjectRepository, ITermRepository, IReviewRepository, IQaDeliveryRepository
{
    private readonly Dictionary<Guid, string> _projectDbPaths = [];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public ProjectPersistencePaths SaveProject(ProjectManifest manifest, Guid batchId)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        Directory.CreateDirectory(manifest.WorkspacePath);
        string dbPath = Path.Combine(manifest.WorkspacePath, "deltacat.db");
        string manifestPath = Path.Combine(manifest.WorkspacePath, "manifest.json");
        _projectDbPaths[manifest.ProjectId] = dbPath;

        using (var conn = OpenConnection(dbPath))
        {
            EnsureSchema(conn);

            using SqliteTransaction tx = conn.BeginTransaction();

            using (var projCmd = conn.CreateCommand())
            {
                projCmd.Transaction = tx;
                projCmd.CommandText =
                    """
                    INSERT INTO Projects (Id, Name, Locale, OutputMode, ExcludeRulesJson, YearMapJson, AiConsent, CreatedAtUtc)
                    VALUES ($id, $name, $locale, $outputMode, $excludeRules, $yearMap, $aiConsent, $createdAt);
                    """;
                projCmd.Parameters.AddWithValue("$id", manifest.ProjectId.ToString());
                projCmd.Parameters.AddWithValue("$name", manifest.Name);
                projCmd.Parameters.AddWithValue("$locale", manifest.Locale);
                projCmd.Parameters.AddWithValue("$outputMode", "OfflineBaseline");
                projCmd.Parameters.AddWithValue("$excludeRules", "[]");
                projCmd.Parameters.AddWithValue("$yearMap", "{}");
                projCmd.Parameters.AddWithValue("$aiConsent", manifest.OfflinePolicy.AiExplicitConsentGranted ? 1 : 0);
                projCmd.Parameters.AddWithValue("$createdAt", manifest.CreatedAtUtc.ToString("O"));
                projCmd.ExecuteNonQuery();
            }

            using (var batchCmd = conn.CreateCommand())
            {
                batchCmd.Transaction = tx;
                batchCmd.CommandText =
                    """
                    INSERT INTO Batches (Id, ProjectId, ParentBatchId, BaselineVersionId, Status, CreatedAtUtc)
                    VALUES ($id, $projectId, NULL, $baselineVersionId, $status, $createdAt);
                    """;
                Guid? baselineId = manifest.Sources.FirstOrDefault(s => s.Role == DocumentRole.old_en)?.Id;
                batchCmd.Parameters.AddWithValue("$id", batchId.ToString());
                batchCmd.Parameters.AddWithValue("$projectId", manifest.ProjectId.ToString());
                batchCmd.Parameters.AddWithValue("$baselineVersionId", baselineId?.ToString() ?? (object)DBNull.Value);
                batchCmd.Parameters.AddWithValue("$status", "Initialized");
                batchCmd.Parameters.AddWithValue("$createdAt", manifest.CreatedAtUtc.ToString("O"));
                batchCmd.ExecuteNonQuery();
            }

            foreach (SourceVersion src in manifest.Sources)
            {
                using var docCmd = conn.CreateCommand();
                docCmd.Transaction = tx;
                docCmd.CommandText =
                    """
                    INSERT INTO DocumentVersions (Id, BatchId, Role, OriginalPath, VaultPath, Sha256, ByteSize, RevisionPolicy, RegisteredAtUtc)
                    VALUES ($id, $batchId, $role, $originalPath, $vaultPath, $sha256, $byteSize, $revisionPolicy, $registeredAt);
                    """;
                docCmd.Parameters.AddWithValue("$id", src.Id.ToString());
                docCmd.Parameters.AddWithValue("$batchId", batchId.ToString());
                docCmd.Parameters.AddWithValue("$role", src.Role.ToCanonicalString());
                docCmd.Parameters.AddWithValue("$originalPath", src.OriginalPath);
                docCmd.Parameters.AddWithValue("$vaultPath", src.VaultPath);
                docCmd.Parameters.AddWithValue("$sha256", src.Sha256);
                docCmd.Parameters.AddWithValue("$byteSize", src.ByteSize);
                docCmd.Parameters.AddWithValue("$revisionPolicy", src.RevisionPolicy);
                docCmd.Parameters.AddWithValue("$registeredAt", src.RegisteredAtUtc.ToString("O"));
                docCmd.ExecuteNonQuery();

                InsertAuditEvent(
                    conn,
                    tx,
                    new AuditEventRecord(
                        Guid.NewGuid(),
                        manifest.ProjectId,
                        src.Id,
                        "SOURCE_REGISTERED",
                        "deltacat-cli",
                        src.RegisteredAtUtc,
                        BeforeHash: src.Sha256,
                        AfterHash: src.Sha256));
            }

            InsertAuditEvent(
                conn,
                tx,
                new AuditEventRecord(
                    Guid.NewGuid(),
                    manifest.ProjectId,
                    manifest.ProjectId,
                    "PROJECT_INITIALIZED",
                    "deltacat-cli",
                    manifest.CreatedAtUtc,
                    BeforeHash: null,
                    AfterHash: null));

            tx.Commit();
        }

        string json = JsonSerializer.Serialize(manifest, JsonOptions);
        File.WriteAllText(manifestPath, json);

        return new ProjectPersistencePaths(manifestPath, dbPath);
    }

    public ProjectManifest? LoadManifest(string workspacePath)
    {
        string manifestPath = Path.Combine(Path.GetFullPath(workspacePath), "manifest.json");
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        string json = File.ReadAllText(manifestPath);
        return JsonSerializer.Deserialize<ProjectManifest>(json, JsonOptions);
    }

    public IReadOnlyList<AuditEventRecord> GetAuditEvents(Guid projectId) =>
        GetAuditEvents(Path.GetDirectoryName(ResolveDbPath(projectId))!, projectId);

    public IReadOnlyList<AuditEventRecord> GetAuditEvents(string workspacePath, Guid projectId)
    {
        string dbPath = Path.Combine(Path.GetFullPath(workspacePath), "deltacat.db");
        if (!File.Exists(dbPath))
        {
            return [];
        }

        using var conn = OpenConnection(dbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            SELECT Id, ProjectId, EntityId, Action, Actor, TimeUtc, BeforeHash, AfterHash
            FROM AuditEvents
            WHERE ProjectId = $projectId
            ORDER BY TimeUtc ASC;
            """;
        cmd.Parameters.AddWithValue("$projectId", projectId.ToString());

        var events = new List<AuditEventRecord>();
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            events.Add(new AuditEventRecord(
                Guid.Parse(reader.GetString(0)),
                Guid.Parse(reader.GetString(1)),
                Guid.Parse(reader.GetString(2)),
                reader.GetString(3),
                reader.GetString(4),
                DateTimeOffset.Parse(reader.GetString(5)),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return events;
    }

    private static SqliteConnection OpenConnection(string dbPath)
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Pooling = false
        };
        var conn = new SqliteConnection(csb.ToString());
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private static void EnsureSchema(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            CREATE TABLE IF NOT EXISTS SchemaMigrations (
                Version INTEGER PRIMARY KEY,
                AppliedAtUtc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS Projects (
                Id TEXT PRIMARY KEY,
                Name TEXT NOT NULL,
                Locale TEXT NOT NULL,
                OutputMode TEXT NOT NULL,
                ExcludeRulesJson TEXT NOT NULL,
                YearMapJson TEXT NOT NULL,
                AiConsent INTEGER NOT NULL DEFAULT 0,
                CreatedAtUtc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS Batches (
                Id TEXT PRIMARY KEY,
                ProjectId TEXT NOT NULL REFERENCES Projects(Id) ON DELETE CASCADE,
                ParentBatchId TEXT NULL,
                BaselineVersionId TEXT NULL,
                Status TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS DocumentVersions (
                Id TEXT PRIMARY KEY,
                BatchId TEXT NOT NULL REFERENCES Batches(Id) ON DELETE CASCADE,
                Role TEXT NOT NULL,
                OriginalPath TEXT NOT NULL,
                VaultPath TEXT NOT NULL,
                Sha256 TEXT NOT NULL,
                ByteSize INTEGER NOT NULL,
                RevisionPolicy TEXT NOT NULL,
                RegisteredAtUtc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS AuditEvents (
                Id TEXT PRIMARY KEY,
                ProjectId TEXT NOT NULL REFERENCES Projects(Id) ON DELETE CASCADE,
                EntityId TEXT NOT NULL,
                Action TEXT NOT NULL,
                Actor TEXT NOT NULL,
                TimeUtc TEXT NOT NULL,
                BeforeHash TEXT NULL,
                AfterHash TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS Terms (
                Id TEXT PRIMARY KEY,
                ProjectId TEXT NOT NULL REFERENCES Projects(Id) ON DELETE CASCADE,
                SourceTerm TEXT NOT NULL,
                PreferredTargetTerm TEXT NOT NULL,
                CandidateTranslationsJson TEXT NOT NULL,
                EvidenceLocation TEXT NOT NULL,
                SourceContext TEXT NOT NULL,
                Status TEXT NOT NULL,
                Provenance TEXT NOT NULL,
                ReferenceSource TEXT NULL,
                ReferenceVersion TEXT NULL,
                ReferenceDate TEXT NULL,
                IsOfficialTranslation INTEGER NOT NULL DEFAULT 0,
                UpdatedAtUtc TEXT NOT NULL,
                Notes TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS ProjectAiConsents (
                ProjectId TEXT PRIMARY KEY REFERENCES Projects(Id) ON DELETE CASCADE,
                ConsentedBy TEXT NOT NULL,
                ConsentedAtUtc TEXT NOT NULL,
                AllowedPayloadScope TEXT NOT NULL,
                IsActive INTEGER NOT NULL DEFAULT 0
            );

            CREATE TABLE IF NOT EXISTS TextReviewItems (
                Id TEXT PRIMARY KEY,
                ProjectId TEXT NOT NULL REFERENCES Projects(Id) ON DELETE CASCADE,
                DiffId TEXT NOT NULL,
                PayloadJson TEXT NOT NULL,
                Disposition TEXT NOT NULL,
                PatchStatus TEXT NOT NULL,
                RevisionNo INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS QaFindings (
                Id TEXT PRIMARY KEY,
                ProjectId TEXT NOT NULL REFERENCES Projects(Id) ON DELETE CASCADE,
                Category TEXT NOT NULL,
                Severity TEXT NOT NULL,
                Disposition TEXT NOT NULL,
                PayloadJson TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS DeliverySnapshots (
                Id TEXT PRIMARY KEY,
                ProjectId TEXT NOT NULL REFERENCES Projects(Id) ON DELETE CASCADE,
                BundleId TEXT NOT NULL,
                BundleDirectory TEXT NOT NULL,
                ManifestPath TEXT NOT NULL,
                ManifestSha256 TEXT NOT NULL,
                OutputDocxPath TEXT NOT NULL,
                OutputDocxSha256 TEXT NOT NULL,
                Status TEXT NOT NULL,
                IsDraftOnly INTEGER NOT NULL DEFAULT 0,
                BlockingOpenCount INTEGER NOT NULL,
                WarningCount INTEGER NOT NULL,
                ResolvedCount INTEGER NOT NULL,
                WordTraceId TEXT NULL,
                WordTraceArtifactPath TEXT NULL,
                PayloadJson TEXT NOT NULL,
                PublishedAtUtc TEXT NOT NULL,
                PublishedBy TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS WordVerificationTraces (
                Id TEXT PRIMARY KEY,
                ProjectId TEXT NOT NULL REFERENCES Projects(Id) ON DELETE CASCADE,
                BundleId TEXT NOT NULL,
                DocxPath TEXT NOT NULL,
                DocxSha256 TEXT NOT NULL,
                OpenedWithoutRepair INTEGER NOT NULL,
                AcceptAllVerified INTEGER NOT NULL,
                RejectAllVerified INTEGER NOT NULL,
                TraceArtifactPath TEXT NOT NULL,
                TraceArtifactSha256 TEXT NOT NULL,
                PayloadJson TEXT NOT NULL,
                VerifiedAtUtc TEXT NOT NULL
            );

            INSERT OR IGNORE INTO SchemaMigrations (Version, AppliedAtUtc)
            VALUES (3, $appliedAt), (4, $appliedAt);
            """;
        cmd.Parameters.AddWithValue("$appliedAt", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public void SaveTerms(Guid projectId, IEnumerable<TermEntry> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        string dbPath = ResolveDbPath(projectId);
        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);

        using SqliteTransaction tx = conn.BeginTransaction();
        foreach (TermEntry t in terms)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                INSERT INTO Terms (
                    Id, ProjectId, SourceTerm, PreferredTargetTerm, CandidateTranslationsJson,
                    EvidenceLocation, SourceContext, Status, Provenance, ReferenceSource,
                    ReferenceVersion, ReferenceDate, IsOfficialTranslation, UpdatedAtUtc, Notes)
                VALUES (
                    $id, $projectId, $sourceTerm, $preferredTargetTerm, $candidates,
                    $evidence, $context, $status, $provenance, $refSrc,
                    $refVer, $refDate, $isOfficial, $updatedAt, $notes)
                ON CONFLICT(Id) DO UPDATE SET
                    PreferredTargetTerm = excluded.PreferredTargetTerm,
                    CandidateTranslationsJson = excluded.CandidateTranslationsJson,
                    Status = excluded.Status,
                    IsOfficialTranslation = excluded.IsOfficialTranslation,
                    UpdatedAtUtc = excluded.UpdatedAtUtc,
                    Notes = excluded.Notes;
                """;
            cmd.Parameters.AddWithValue("$id", t.Id.ToString());
            cmd.Parameters.AddWithValue("$projectId", projectId.ToString());
            cmd.Parameters.AddWithValue("$sourceTerm", t.SourceTerm);
            cmd.Parameters.AddWithValue("$preferredTargetTerm", t.PreferredTargetTerm);
            cmd.Parameters.AddWithValue("$candidates", JsonSerializer.Serialize(t.CandidateTranslations, JsonOptions));
            cmd.Parameters.AddWithValue("$evidence", t.EvidenceLocation);
            cmd.Parameters.AddWithValue("$context", t.SourceContext);
            cmd.Parameters.AddWithValue("$status", t.Status.ToString());
            cmd.Parameters.AddWithValue("$provenance", t.Provenance.ToString());
            cmd.Parameters.AddWithValue("$refSrc", t.ReferenceSource ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$refVer", t.ReferenceVersion ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$refDate", t.ReferenceDate ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$isOfficial", t.IsOfficialTranslation ? 1 : 0);
            cmd.Parameters.AddWithValue("$updatedAt", t.UpdatedAtUtc.ToString("O"));
            cmd.Parameters.AddWithValue("$notes", t.Notes ?? (object)DBNull.Value);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public IReadOnlyList<TermEntry> GetTerms(Guid projectId)
    {
        string dbPath = ResolveDbPath(projectId);
        if (!File.Exists(dbPath))
        {
            return [];
        }

        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            SELECT Id, ProjectId, SourceTerm, PreferredTargetTerm, CandidateTranslationsJson,
                   EvidenceLocation, SourceContext, Status, Provenance, ReferenceSource,
                   ReferenceVersion, ReferenceDate, IsOfficialTranslation, UpdatedAtUtc, Notes
            FROM Terms
            WHERE ProjectId = $projectId
            ORDER BY UpdatedAtUtc ASC;
            """;
        cmd.Parameters.AddWithValue("$projectId", projectId.ToString());

        var terms = new List<TermEntry>();
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            IReadOnlyList<string> candidates = JsonSerializer.Deserialize<List<string>>(reader.GetString(4), JsonOptions) ?? [];
            terms.Add(new TermEntry(
                Guid.Parse(reader.GetString(0)),
                Guid.Parse(reader.GetString(1)),
                reader.GetString(2),
                reader.GetString(3),
                candidates,
                reader.GetString(5),
                reader.GetString(6),
                Enum.Parse<TermStatus>(reader.GetString(7)),
                Enum.Parse<TermProvenance>(reader.GetString(8)),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                reader.GetInt32(12) != 0,
                DateTimeOffset.Parse(reader.GetString(13)),
                reader.IsDBNull(14) ? null : reader.GetString(14)));
        }
        return terms;
    }

    public void SaveAiConsent(ProjectAiConsent consent)
    {
        ArgumentNullException.ThrowIfNull(consent);
        string dbPath = ResolveDbPath(consent.ProjectId);
        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);

        using SqliteTransaction tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                INSERT INTO ProjectAiConsents (ProjectId, ConsentedBy, ConsentedAtUtc, AllowedPayloadScope, IsActive)
                VALUES ($projectId, $by, $at, $scope, $active)
                ON CONFLICT(ProjectId) DO UPDATE SET
                    ConsentedBy = excluded.ConsentedBy,
                    ConsentedAtUtc = excluded.ConsentedAtUtc,
                    AllowedPayloadScope = excluded.AllowedPayloadScope,
                    IsActive = excluded.IsActive;
                """;
            cmd.Parameters.AddWithValue("$projectId", consent.ProjectId.ToString());
            cmd.Parameters.AddWithValue("$by", consent.ConsentedBy);
            cmd.Parameters.AddWithValue("$at", consent.ConsentedAtUtc.ToString("O"));
            cmd.Parameters.AddWithValue("$scope", consent.AllowedPayloadScope);
            cmd.Parameters.AddWithValue("$active", consent.IsActive ? 1 : 0);
            cmd.ExecuteNonQuery();
        }

        using (var projUpd = conn.CreateCommand())
        {
            projUpd.Transaction = tx;
            projUpd.CommandText = "UPDATE Projects SET AiConsent = $active WHERE Id = $projectId;";
            projUpd.Parameters.AddWithValue("$active", consent.IsActive ? 1 : 0);
            projUpd.Parameters.AddWithValue("$projectId", consent.ProjectId.ToString());
            projUpd.ExecuteNonQuery();
        }

        InsertAuditEvent(
            conn,
            tx,
            new AuditEventRecord(
                Guid.NewGuid(),
                consent.ProjectId,
                consent.ProjectId,
                consent.IsActive ? "AI_CONSENT_GRANTED" : "AI_CONSENT_REVOKED",
                consent.ConsentedBy,
                consent.ConsentedAtUtc,
                null,
                null));

        tx.Commit();
    }

    public ProjectAiConsent? GetAiConsent(Guid projectId)
    {
        string dbPath = ResolveDbPath(projectId);
        if (!File.Exists(dbPath))
        {
            return null;
        }

        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            SELECT ProjectId, ConsentedBy, ConsentedAtUtc, AllowedPayloadScope, IsActive
            FROM ProjectAiConsents
            WHERE ProjectId = $projectId;
            """;
        cmd.Parameters.AddWithValue("$projectId", projectId.ToString());

        using SqliteDataReader reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new ProjectAiConsent(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            DateTimeOffset.Parse(reader.GetString(2)),
            reader.GetString(3),
            reader.GetInt32(4) != 0);
    }

    private string ResolveDbPath(Guid projectId)
    {
        if (_projectDbPaths.TryGetValue(projectId, out string? mapped))
        {
            return mapped;
        }
        if (!string.IsNullOrWhiteSpace(defaultDbPath))
        {
            return defaultDbPath;
        }
        throw new InvalidOperationException($"No SQLite workspace path registered for project '{projectId}'.");
    }

    public void SaveReviewState(Guid projectId, IEnumerable<TextReviewItem> items, IEnumerable<AuditEventRecord> audits)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(audits);
        string dbPath = ResolveDbPath(projectId);
        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);

        using SqliteTransaction tx = conn.BeginTransaction();
        foreach (TextReviewItem item in items)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                INSERT INTO TextReviewItems (Id, ProjectId, DiffId, PayloadJson, Disposition, PatchStatus, RevisionNo)
                VALUES ($id, $projectId, $diffId, $payload, $disp, $patchStatus, $revNo)
                ON CONFLICT(Id) DO UPDATE SET
                    PayloadJson = excluded.PayloadJson,
                    Disposition = excluded.Disposition,
                    PatchStatus = excluded.PatchStatus,
                    RevisionNo = excluded.RevisionNo;
                """;
            cmd.Parameters.AddWithValue("$id", item.Id.ToString());
            cmd.Parameters.AddWithValue("$projectId", projectId.ToString());
            cmd.Parameters.AddWithValue("$diffId", item.DiffId.ToString());
            cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(item, JsonOptions));
            cmd.Parameters.AddWithValue("$disp", item.Disposition.ToString());
            cmd.Parameters.AddWithValue("$patchStatus", item.PatchStatus.ToString());
            cmd.Parameters.AddWithValue("$revNo", item.RevisionNo);
            cmd.ExecuteNonQuery();
        }

        foreach (AuditEventRecord ev in audits)
        {
            using var chk = conn.CreateCommand();
            chk.Transaction = tx;
            chk.CommandText = "SELECT COUNT(1) FROM AuditEvents WHERE Id = $id;";
            chk.Parameters.AddWithValue("$id", ev.Id.ToString());
            long exists = (long)(chk.ExecuteScalar() ?? 0L);
            if (exists == 0)
            {
                InsertAuditEvent(conn, tx, ev);
            }
        }

        tx.Commit();
    }

    public IReadOnlyList<TextReviewItem> GetReviewItems(Guid projectId)
    {
        string dbPath = ResolveDbPath(projectId);
        if (!File.Exists(dbPath))
        {
            return [];
        }

        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT PayloadJson FROM TextReviewItems WHERE ProjectId = $projectId;";
        cmd.Parameters.AddWithValue("$projectId", projectId.ToString());

        var result = new List<TextReviewItem>();
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            TextReviewItem? item = JsonSerializer.Deserialize<TextReviewItem>(reader.GetString(0), JsonOptions);
            if (item is not null)
            {
                result.Add(item);
            }
        }
        return result;
    }

    public void SaveQaFindings(Guid projectId, IEnumerable<QaFindingItem> findings, IEnumerable<AuditEventRecord> audits)
    {
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(audits);
        string dbPath = ResolveDbPath(projectId);
        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);

        using SqliteTransaction tx = conn.BeginTransaction();

        foreach (QaFindingItem finding in findings)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                INSERT INTO QaFindings (Id, ProjectId, Category, Severity, Disposition, PayloadJson, UpdatedAtUtc)
                VALUES ($id, $projectId, $category, $severity, $disposition, $payload, $updatedAt)
                ON CONFLICT(Id) DO UPDATE SET
                    Category = excluded.Category,
                    Severity = excluded.Severity,
                    Disposition = excluded.Disposition,
                    PayloadJson = excluded.PayloadJson,
                    UpdatedAtUtc = excluded.UpdatedAtUtc;
                """;
            cmd.Parameters.AddWithValue("$id", finding.Id.ToString());
            cmd.Parameters.AddWithValue("$projectId", projectId.ToString());
            cmd.Parameters.AddWithValue("$category", finding.Category.ToString());
            cmd.Parameters.AddWithValue("$severity", finding.Severity.ToString());
            cmd.Parameters.AddWithValue("$disposition", finding.Disposition.ToString());
            cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(finding, JsonOptions));
            cmd.Parameters.AddWithValue("$updatedAt", (finding.ResolvedAtUtc ?? DateTimeOffset.UtcNow).ToString("O"));
            cmd.ExecuteNonQuery();
        }

        InsertMissingAuditEvents(conn, tx, audits);
        tx.Commit();
    }

    public IReadOnlyList<QaFindingItem> GetQaFindings(Guid projectId)
    {
        string dbPath = ResolveDbPath(projectId);
        if (!File.Exists(dbPath))
        {
            return [];
        }

        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT PayloadJson FROM QaFindings WHERE ProjectId = $projectId ORDER BY UpdatedAtUtc ASC;";
        cmd.Parameters.AddWithValue("$projectId", projectId.ToString());

        var result = new List<QaFindingItem>();
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            QaFindingItem? item = JsonSerializer.Deserialize<QaFindingItem>(reader.GetString(0), JsonOptions);
            if (item is not null)
            {
                result.Add(item);
            }
        }
        return result;
    }

    public void SaveDeliverySnapshot(
        DeliverySnapshotRecord snapshot,
        WordVerificationTraceRecord? wordTrace,
        IEnumerable<AuditEventRecord> audits)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(audits);
        string dbPath = ResolveDbPath(snapshot.ProjectId);
        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);

        using SqliteTransaction tx = conn.BeginTransaction();
        if (wordTrace is not null)
        {
            UpsertWordTrace(conn, tx, snapshot.ProjectId, wordTrace);
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                INSERT INTO DeliverySnapshots (
                    Id, ProjectId, BundleId, BundleDirectory, ManifestPath, ManifestSha256,
                    OutputDocxPath, OutputDocxSha256, Status, IsDraftOnly,
                    BlockingOpenCount, WarningCount, ResolvedCount,
                    WordTraceId, WordTraceArtifactPath, PayloadJson, PublishedAtUtc, PublishedBy)
                VALUES (
                    $id, $projectId, $bundleId, $bundleDir, $manifestPath, $manifestSha,
                    $outputPath, $outputSha, $status, $isDraft,
                    $blocking, $warning, $resolved,
                    $traceId, $tracePath, $payload, $publishedAt, $publishedBy)
                ON CONFLICT(Id) DO UPDATE SET
                    ManifestSha256 = excluded.ManifestSha256,
                    Status = excluded.Status,
                    WordTraceId = excluded.WordTraceId,
                    WordTraceArtifactPath = excluded.WordTraceArtifactPath,
                    PayloadJson = excluded.PayloadJson,
                    PublishedAtUtc = excluded.PublishedAtUtc;
                """;
            cmd.Parameters.AddWithValue("$id", snapshot.SnapshotId.ToString());
            cmd.Parameters.AddWithValue("$projectId", snapshot.ProjectId.ToString());
            cmd.Parameters.AddWithValue("$bundleId", snapshot.BundleId.ToString());
            cmd.Parameters.AddWithValue("$bundleDir", snapshot.BundleDirectory);
            cmd.Parameters.AddWithValue("$manifestPath", snapshot.ManifestPath);
            cmd.Parameters.AddWithValue("$manifestSha", snapshot.ManifestSha256);
            cmd.Parameters.AddWithValue("$outputPath", snapshot.OutputDocxPath);
            cmd.Parameters.AddWithValue("$outputSha", snapshot.OutputDocxSha256);
            cmd.Parameters.AddWithValue("$status", snapshot.Status);
            cmd.Parameters.AddWithValue("$isDraft", snapshot.IsDraftOnly ? 1 : 0);
            cmd.Parameters.AddWithValue("$blocking", snapshot.BlockingOpenCount);
            cmd.Parameters.AddWithValue("$warning", snapshot.WarningCount);
            cmd.Parameters.AddWithValue("$resolved", snapshot.ResolvedCount);
            cmd.Parameters.AddWithValue("$traceId", snapshot.WordTraceId?.ToString() ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$tracePath", snapshot.WordTraceArtifactPath ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(snapshot, JsonOptions));
            cmd.Parameters.AddWithValue("$publishedAt", snapshot.PublishedAtUtc.ToString("O"));
            cmd.Parameters.AddWithValue("$publishedBy", snapshot.PublishedBy);
            cmd.ExecuteNonQuery();
        }

        InsertMissingAuditEvents(conn, tx, audits);
        tx.Commit();
    }

    public IReadOnlyList<DeliverySnapshotRecord> GetDeliverySnapshots(Guid projectId)
    {
        string dbPath = ResolveDbPath(projectId);
        if (!File.Exists(dbPath))
        {
            return [];
        }

        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT PayloadJson FROM DeliverySnapshots WHERE ProjectId = $projectId ORDER BY PublishedAtUtc ASC;";
        cmd.Parameters.AddWithValue("$projectId", projectId.ToString());

        var result = new List<DeliverySnapshotRecord>();
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            DeliverySnapshotRecord? snap = JsonSerializer.Deserialize<DeliverySnapshotRecord>(reader.GetString(0), JsonOptions);
            if (snap is not null)
            {
                result.Add(snap);
            }
        }
        return result;
    }

    public void SaveWordVerificationTrace(Guid projectId, WordVerificationTraceRecord trace, IEnumerable<AuditEventRecord> audits)
    {
        ArgumentNullException.ThrowIfNull(trace);
        ArgumentNullException.ThrowIfNull(audits);
        string dbPath = ResolveDbPath(projectId);
        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);

        using SqliteTransaction tx = conn.BeginTransaction();
        UpsertWordTrace(conn, tx, projectId, trace);
        InsertMissingAuditEvents(conn, tx, audits);
        tx.Commit();
    }

    public IReadOnlyList<WordVerificationTraceRecord> GetWordVerificationTraces(Guid projectId)
    {
        string dbPath = ResolveDbPath(projectId);
        if (!File.Exists(dbPath))
        {
            return [];
        }

        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT PayloadJson FROM WordVerificationTraces WHERE ProjectId = $projectId ORDER BY VerifiedAtUtc ASC;";
        cmd.Parameters.AddWithValue("$projectId", projectId.ToString());

        var result = new List<WordVerificationTraceRecord>();
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            WordVerificationTraceRecord? trace = JsonSerializer.Deserialize<WordVerificationTraceRecord>(reader.GetString(0), JsonOptions);
            if (trace is not null)
            {
                result.Add(trace);
            }
        }
        return result;
    }

    private static void UpsertWordTrace(SqliteConnection conn, SqliteTransaction tx, Guid projectId, WordVerificationTraceRecord trace)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            """
            INSERT INTO WordVerificationTraces (
                Id, ProjectId, BundleId, DocxPath, DocxSha256,
                OpenedWithoutRepair, AcceptAllVerified, RejectAllVerified,
                TraceArtifactPath, TraceArtifactSha256, PayloadJson, VerifiedAtUtc)
            VALUES (
                $id, $projectId, $bundleId, $docxPath, $docxSha,
                $opened, $accept, $reject,
                $artifactPath, $artifactSha, $payload, $verifiedAt)
            ON CONFLICT(Id) DO UPDATE SET
                DocxSha256 = excluded.DocxSha256,
                OpenedWithoutRepair = excluded.OpenedWithoutRepair,
                AcceptAllVerified = excluded.AcceptAllVerified,
                RejectAllVerified = excluded.RejectAllVerified,
                TraceArtifactPath = excluded.TraceArtifactPath,
                TraceArtifactSha256 = excluded.TraceArtifactSha256,
                PayloadJson = excluded.PayloadJson,
                VerifiedAtUtc = excluded.VerifiedAtUtc;
            """;
        cmd.Parameters.AddWithValue("$id", trace.TraceId.ToString());
        cmd.Parameters.AddWithValue("$projectId", projectId.ToString());
        cmd.Parameters.AddWithValue("$bundleId", trace.BundleId.ToString());
        cmd.Parameters.AddWithValue("$docxPath", trace.DocxPath);
        cmd.Parameters.AddWithValue("$docxSha", trace.DocxSha256);
        cmd.Parameters.AddWithValue("$opened", trace.OpenedWithoutRepair ? 1 : 0);
        cmd.Parameters.AddWithValue("$accept", trace.AcceptAllVerified ? 1 : 0);
        cmd.Parameters.AddWithValue("$reject", trace.RejectAllVerified ? 1 : 0);
        cmd.Parameters.AddWithValue("$artifactPath", trace.TraceArtifactPath);
        cmd.Parameters.AddWithValue("$artifactSha", trace.TraceArtifactSha256);
        cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(trace, JsonOptions));
        cmd.Parameters.AddWithValue("$verifiedAt", trace.VerifiedAtUtc.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    private static void InsertMissingAuditEvents(SqliteConnection conn, SqliteTransaction tx, IEnumerable<AuditEventRecord> audits)
    {
        foreach (AuditEventRecord ev in audits)
        {
            using var chk = conn.CreateCommand();
            chk.Transaction = tx;
            chk.CommandText = "SELECT COUNT(1) FROM AuditEvents WHERE Id = $id;";
            chk.Parameters.AddWithValue("$id", ev.Id.ToString());
            long exists = (long)(chk.ExecuteScalar() ?? 0L);
            if (exists == 0)
            {
                InsertAuditEvent(conn, tx, ev);
            }
        }
    }

    private static void InsertAuditEvent(SqliteConnection conn, SqliteTransaction tx, AuditEventRecord ev)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            """
            INSERT INTO AuditEvents (Id, ProjectId, EntityId, Action, Actor, TimeUtc, BeforeHash, AfterHash)
            VALUES ($id, $projectId, $entityId, $action, $actor, $timeUtc, $beforeHash, $afterHash);
            """;
        cmd.Parameters.AddWithValue("$id", ev.Id.ToString());
        cmd.Parameters.AddWithValue("$projectId", ev.ProjectId.ToString());
        cmd.Parameters.AddWithValue("$entityId", ev.EntityId.ToString());
        cmd.Parameters.AddWithValue("$action", ev.Action);
        cmd.Parameters.AddWithValue("$actor", ev.Actor);
        cmd.Parameters.AddWithValue("$timeUtc", ev.TimeUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$beforeHash", ev.BeforeHash ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$afterHash", ev.AfterHash ?? (object)DBNull.Value);
        cmd.ExecuteNonQuery();
    }
}
