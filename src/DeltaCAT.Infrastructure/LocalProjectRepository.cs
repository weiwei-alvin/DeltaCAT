using System.Text.Json;
using System.Text.Json.Serialization;
using DeltaCAT.Application;
using DeltaCAT.Domain;
using Microsoft.Data.Sqlite;

namespace DeltaCAT.Infrastructure;

public sealed class LocalProjectRepository(string? defaultDbPath = null) : IProjectRepository, ITermRepository, IReviewRepository, IQaDeliveryRepository, IBatchReusePricingRepository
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
        GetAuditEventsFromDb(ResolveDbPath(projectId), projectId);

    public IReadOnlyList<AuditEventRecord> GetAuditEvents(string workspacePath, Guid projectId) =>
        GetAuditEventsFromDb(Path.Combine(Path.GetFullPath(workspacePath), "deltacat.db"), projectId);

    private static IReadOnlyList<AuditEventRecord> GetAuditEventsFromDb(string dbPath, Guid projectId)
    {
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

            CREATE TABLE IF NOT EXISTS BatchSnapshots (
                Id TEXT PRIMARY KEY,
                ProjectId TEXT NOT NULL REFERENCES Projects(Id) ON DELETE CASCADE,
                BatchId TEXT NOT NULL,
                ParentBatchId TEXT NULL,
                BaselineSnapshotId TEXT NULL,
                BatchName TEXT NOT NULL,
                SnapshotLabel TEXT NOT NULL,
                Status TEXT NOT NULL,
                IsExplicitlyAccepted INTEGER NOT NULL DEFAULT 0,
                ContainsUnacceptedRevisions INTEGER NOT NULL DEFAULT 0,
                IsActive INTEGER NOT NULL DEFAULT 0,
                StateSha256 TEXT NOT NULL,
                PayloadJson TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS PricingPolicies (
                Id TEXT PRIMARY KEY,
                ProjectId TEXT NOT NULL REFERENCES Projects(Id) ON DELETE CASCADE,
                PolicyVersion TEXT NOT NULL,
                Currency TEXT NOT NULL,
                IsClientConfirmed INTEGER NOT NULL DEFAULT 0,
                ConfirmedBy TEXT NULL,
                ConfirmedAtUtc TEXT NULL,
                PayloadJson TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS PricingLedgers (
                Id TEXT PRIMARY KEY,
                ProjectId TEXT NOT NULL REFERENCES Projects(Id) ON DELETE CASCADE,
                BatchId TEXT NOT NULL,
                ParentBatchId TEXT NOT NULL,
                BaselineSnapshotId TEXT NOT NULL,
                PolicyVersion TEXT NOT NULL,
                Currency TEXT NOT NULL,
                TotalBillableAmount TEXT NOT NULL,
                PayloadJson TEXT NOT NULL,
                GeneratedAtUtc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS ChargeItems (
                Id TEXT PRIMARY KEY,
                ProjectId TEXT NOT NULL REFERENCES Projects(Id) ON DELETE CASCADE,
                BatchId TEXT NOT NULL,
                DiffId TEXT NOT NULL,
                Category TEXT NOT NULL,
                Unit TEXT NOT NULL,
                Quantity TEXT NOT NULL,
                Rate TEXT NOT NULL,
                Amount TEXT NOT NULL,
                Currency TEXT NOT NULL,
                PolicyVersion TEXT NOT NULL,
                BaselineSnapshotId TEXT NOT NULL,
                PayloadJson TEXT NOT NULL,
                UNIQUE(BatchId, DiffId, PolicyVersion)
            );

            CREATE TABLE IF NOT EXISTS SnapshotRollbacks (
                Id TEXT PRIMARY KEY,
                ProjectId TEXT NOT NULL REFERENCES Projects(Id) ON DELETE CASCADE,
                BatchId TEXT NULL,
                FromSnapshotId TEXT NOT NULL,
                RestoredSnapshotId TEXT NOT NULL,
                Actor TEXT NOT NULL,
                Reason TEXT NOT NULL,
                BeforeStateHash TEXT NOT NULL,
                AfterStateHash TEXT NOT NULL,
                PayloadJson TEXT NOT NULL,
                RolledBackAtUtc TEXT NOT NULL
            );

            INSERT OR IGNORE INTO SchemaMigrations (Version, AppliedAtUtc)
            VALUES (3, $appliedAt), (4, $appliedAt), (5, $appliedAt);
            """;
        cmd.Parameters.AddWithValue("$appliedAt", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();

        EnsureColumnExists(conn, "Batches", "BaselineSnapshotId", "TEXT NULL");
        EnsureColumnExists(conn, "Batches", "BatchName", "TEXT NULL");
        EnsureColumnExists(conn, "Batches", "CreatedBy", "TEXT NULL");
    }

    private static void EnsureColumnExists(SqliteConnection conn, string tableName, string columnName, string columnDefinition)
    {
        using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = $"PRAGMA table_info({tableName});";
        using SqliteDataReader reader = checkCmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        using var alterCmd = conn.CreateCommand();
        alterCmd.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDefinition};";
        alterCmd.ExecuteNonQuery();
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

    public void SaveBatchLineage(BatchLineageRecord batch, IEnumerable<AuditEventRecord> audits)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(audits);
        string dbPath = ResolveDbPath(batch.ProjectId);
        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);

        using SqliteTransaction tx = conn.BeginTransaction();
        UpsertBatchLineage(conn, tx, batch);
        InsertMissingAuditEvents(conn, tx, audits);
        tx.Commit();
    }

    public IReadOnlyList<BatchLineageRecord> GetBatches(Guid projectId)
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
            SELECT Id, ProjectId, ParentBatchId, BaselineSnapshotId, BaselineVersionId, BatchName, Status, CreatedAtUtc, CreatedBy
            FROM Batches
            WHERE ProjectId = $projectId
            ORDER BY CreatedAtUtc ASC;
            """;
        cmd.Parameters.AddWithValue("$projectId", projectId.ToString());

        var result = new List<BatchLineageRecord>();
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            string statusRaw = reader.GetString(6);
            BatchLifecycleStatus status = Enum.TryParse<BatchLifecycleStatus>(statusRaw, ignoreCase: true, out var parsed)
                ? parsed
                : BatchLifecycleStatus.Initialized;

            result.Add(new BatchLineageRecord(
                BatchId: Guid.Parse(reader.GetString(0)),
                ProjectId: Guid.Parse(reader.GetString(1)),
                ParentBatchId: reader.IsDBNull(2) ? null : Guid.Parse(reader.GetString(2)),
                BaselineSnapshotId: reader.IsDBNull(3) ? null : Guid.Parse(reader.GetString(3)),
                BaselineVersionId: reader.IsDBNull(4) ? null : Guid.Parse(reader.GetString(4)),
                BatchName: reader.IsDBNull(5) ? $"Batch-{reader.GetString(0)[..8]}" : reader.GetString(5),
                Status: status,
                CreatedAtUtc: DateTimeOffset.Parse(reader.GetString(7)),
                CreatedBy: reader.IsDBNull(8) ? "deltacat" : reader.GetString(8)));
        }

        return result;
    }

    public void SaveBatchSnapshot(BatchSnapshotRecord snapshot, IEnumerable<AuditEventRecord> audits)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(audits);
        string dbPath = ResolveDbPath(snapshot.ProjectId);
        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);

        using SqliteTransaction tx = conn.BeginTransaction();
        if (snapshot.IsActive)
        {
            using var clearActive = conn.CreateCommand();
            clearActive.Transaction = tx;
            clearActive.CommandText = "UPDATE BatchSnapshots SET IsActive = 0 WHERE ProjectId = $projectId AND Id <> $id;";
            clearActive.Parameters.AddWithValue("$projectId", snapshot.ProjectId.ToString());
            clearActive.Parameters.AddWithValue("$id", snapshot.SnapshotId.ToString());
            clearActive.ExecuteNonQuery();
        }
        UpsertBatchSnapshot(conn, tx, snapshot);
        InsertMissingAuditEvents(conn, tx, audits);
        tx.Commit();
    }

    public IReadOnlyList<BatchSnapshotRecord> GetBatchSnapshots(Guid projectId)
    {
        string dbPath = ResolveDbPath(projectId);
        if (!File.Exists(dbPath))
        {
            return [];
        }

        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT PayloadJson, IsActive, Status FROM BatchSnapshots WHERE ProjectId = $projectId ORDER BY CreatedAtUtc ASC;";
        cmd.Parameters.AddWithValue("$projectId", projectId.ToString());

        var result = new List<BatchSnapshotRecord>();
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            BatchSnapshotRecord? snap = JsonSerializer.Deserialize<BatchSnapshotRecord>(reader.GetString(0), JsonOptions);
            if (snap is not null)
            {
                bool isActive = reader.GetInt32(1) != 0;
                BatchSnapshotStatus status = Enum.TryParse<BatchSnapshotStatus>(reader.GetString(2), ignoreCase: true, out var st)
                    ? st
                    : snap.Status;
                result.Add(snap with { IsActive = isActive, Status = status });
            }
        }
        return result;
    }

    public void SavePricingPolicy(PricingPolicyVersion policy, IEnumerable<AuditEventRecord> audits)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(audits);
        string dbPath = ResolveDbPath(policy.ProjectId);
        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);

        using SqliteTransaction tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                INSERT INTO PricingPolicies (
                    Id, ProjectId, PolicyVersion, Currency, IsClientConfirmed, ConfirmedBy, ConfirmedAtUtc, PayloadJson)
                VALUES (
                    $id, $projectId, $policyVersion, $currency, $confirmed, $confirmedBy, $confirmedAt, $payload)
                ON CONFLICT(Id) DO UPDATE SET
                    PolicyVersion = excluded.PolicyVersion,
                    Currency = excluded.Currency,
                    IsClientConfirmed = excluded.IsClientConfirmed,
                    ConfirmedBy = excluded.ConfirmedBy,
                    ConfirmedAtUtc = excluded.ConfirmedAtUtc,
                    PayloadJson = excluded.PayloadJson;
                """;
            cmd.Parameters.AddWithValue("$id", policy.PolicyId.ToString());
            cmd.Parameters.AddWithValue("$projectId", policy.ProjectId.ToString());
            cmd.Parameters.AddWithValue("$policyVersion", policy.PolicyVersion);
            cmd.Parameters.AddWithValue("$currency", policy.Currency);
            cmd.Parameters.AddWithValue("$confirmed", policy.IsClientConfirmed ? 1 : 0);
            cmd.Parameters.AddWithValue("$confirmedBy", policy.ConfirmedBy ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$confirmedAt", policy.ConfirmedAtUtc?.ToString("O") ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(policy, JsonOptions));
            cmd.ExecuteNonQuery();
        }
        InsertMissingAuditEvents(conn, tx, audits);
        tx.Commit();
    }

    public IReadOnlyList<PricingPolicyVersion> GetPricingPolicies(Guid projectId)
    {
        string dbPath = ResolveDbPath(projectId);
        if (!File.Exists(dbPath))
        {
            return [];
        }

        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT PayloadJson FROM PricingPolicies WHERE ProjectId = $projectId;";
        cmd.Parameters.AddWithValue("$projectId", projectId.ToString());

        var result = new List<PricingPolicyVersion>();
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            PricingPolicyVersion? p = JsonSerializer.Deserialize<PricingPolicyVersion>(reader.GetString(0), JsonOptions);
            if (p is not null)
            {
                result.Add(p);
            }
        }
        return result;
    }

    public void SavePricingLedger(BatchDiffPricingSummary ledger, IEnumerable<AuditEventRecord> audits)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(audits);
        string dbPath = ResolveDbPath(ledger.ProjectId);
        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);

        using SqliteTransaction tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                INSERT INTO PricingLedgers (
                    Id, ProjectId, BatchId, ParentBatchId, BaselineSnapshotId, PolicyVersion,
                    Currency, TotalBillableAmount, PayloadJson, GeneratedAtUtc)
                VALUES (
                    $id, $projectId, $batchId, $parentBatchId, $baselineSnapshotId, $policyVersion,
                    $currency, $total, $payload, $generatedAt)
                ON CONFLICT(Id) DO UPDATE SET
                    TotalBillableAmount = excluded.TotalBillableAmount,
                    PayloadJson = excluded.PayloadJson,
                    GeneratedAtUtc = excluded.GeneratedAtUtc;
                """;
            cmd.Parameters.AddWithValue("$id", ledger.LedgerId.ToString());
            cmd.Parameters.AddWithValue("$projectId", ledger.ProjectId.ToString());
            cmd.Parameters.AddWithValue("$batchId", ledger.BatchId.ToString());
            cmd.Parameters.AddWithValue("$parentBatchId", ledger.ParentBatchId.ToString());
            cmd.Parameters.AddWithValue("$baselineSnapshotId", ledger.BaselineSnapshotId.ToString());
            cmd.Parameters.AddWithValue("$policyVersion", ledger.PolicyVersion);
            cmd.Parameters.AddWithValue("$currency", ledger.Currency);
            cmd.Parameters.AddWithValue("$total", ledger.TotalBillableAmount.ToString(System.Globalization.CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(ledger, JsonOptions));
            cmd.Parameters.AddWithValue("$generatedAt", ledger.GeneratedAtUtc.ToString("O"));
            cmd.ExecuteNonQuery();
        }

        foreach (TraceablePricingLineItem item in ledger.LineItems)
        {
            using var itemCmd = conn.CreateCommand();
            itemCmd.Transaction = tx;
            itemCmd.CommandText =
                """
                INSERT INTO ChargeItems (
                    Id, ProjectId, BatchId, DiffId, Category, Unit, Quantity, Rate, Amount,
                    Currency, PolicyVersion, BaselineSnapshotId, PayloadJson)
                VALUES (
                    $id, $projectId, $batchId, $diffId, $category, $unit, $qty, $rate, $amount,
                    $currency, $policyVersion, $baselineSnapshotId, $payload)
                ON CONFLICT(BatchId, DiffId, PolicyVersion) DO UPDATE SET
                    Category = excluded.Category,
                    Quantity = excluded.Quantity,
                    Rate = excluded.Rate,
                    Amount = excluded.Amount,
                    PayloadJson = excluded.PayloadJson;
                """;
            itemCmd.Parameters.AddWithValue("$id", item.ChargeItemId.ToString());
            itemCmd.Parameters.AddWithValue("$projectId", item.ProjectId.ToString());
            itemCmd.Parameters.AddWithValue("$batchId", item.BatchId.ToString());
            itemCmd.Parameters.AddWithValue("$diffId", item.DiffId.ToString());
            itemCmd.Parameters.AddWithValue("$category", item.Category.ToString());
            itemCmd.Parameters.AddWithValue("$unit", item.Unit);
            itemCmd.Parameters.AddWithValue("$qty", item.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture));
            itemCmd.Parameters.AddWithValue("$rate", item.Rate.ToString(System.Globalization.CultureInfo.InvariantCulture));
            itemCmd.Parameters.AddWithValue("$amount", item.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture));
            itemCmd.Parameters.AddWithValue("$currency", item.Currency);
            itemCmd.Parameters.AddWithValue("$policyVersion", item.PolicyVersion);
            itemCmd.Parameters.AddWithValue("$baselineSnapshotId", item.BaselineSnapshotId.ToString());
            itemCmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(item, JsonOptions));
            itemCmd.ExecuteNonQuery();
        }

        InsertMissingAuditEvents(conn, tx, audits);
        tx.Commit();
    }

    public IReadOnlyList<BatchDiffPricingSummary> GetPricingLedgers(Guid projectId)
    {
        string dbPath = ResolveDbPath(projectId);
        if (!File.Exists(dbPath))
        {
            return [];
        }

        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT PayloadJson FROM PricingLedgers WHERE ProjectId = $projectId ORDER BY GeneratedAtUtc ASC;";
        cmd.Parameters.AddWithValue("$projectId", projectId.ToString());

        var result = new List<BatchDiffPricingSummary>();
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            BatchDiffPricingSummary? ledger = JsonSerializer.Deserialize<BatchDiffPricingSummary>(reader.GetString(0), JsonOptions);
            if (ledger is not null)
            {
                result.Add(ledger);
            }
        }
        return result;
    }

    public void SaveSnapshotRollback(
        SnapshotRollbackRecord rollback,
        BatchSnapshotRecord restoredSnapshot,
        BatchSnapshotRecord? deactivatedSnapshot,
        BatchLineageRecord? updatedBatch,
        IEnumerable<AuditEventRecord> audits)
    {
        ArgumentNullException.ThrowIfNull(rollback);
        ArgumentNullException.ThrowIfNull(restoredSnapshot);
        ArgumentNullException.ThrowIfNull(audits);
        string dbPath = ResolveDbPath(rollback.ProjectId);
        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);

        using SqliteTransaction tx = conn.BeginTransaction();

        using (var clearActive = conn.CreateCommand())
        {
            clearActive.Transaction = tx;
            clearActive.CommandText = "UPDATE BatchSnapshots SET IsActive = 0 WHERE ProjectId = $projectId;";
            clearActive.Parameters.AddWithValue("$projectId", rollback.ProjectId.ToString());
            clearActive.ExecuteNonQuery();
        }

        if (deactivatedSnapshot is not null)
        {
            UpsertBatchSnapshot(conn, tx, deactivatedSnapshot);
        }

        UpsertBatchSnapshot(conn, tx, restoredSnapshot);

        if (updatedBatch is not null)
        {
            UpsertBatchLineage(conn, tx, updatedBatch);
        }

        using (var rbCmd = conn.CreateCommand())
        {
            rbCmd.Transaction = tx;
            rbCmd.CommandText =
                """
                INSERT INTO SnapshotRollbacks (
                    Id, ProjectId, BatchId, FromSnapshotId, RestoredSnapshotId, Actor, Reason,
                    BeforeStateHash, AfterStateHash, PayloadJson, RolledBackAtUtc)
                VALUES (
                    $id, $projectId, $batchId, $fromId, $restoredId, $actor, $reason,
                    $beforeHash, $afterHash, $payload, $rolledBackAt);
                """;
            rbCmd.Parameters.AddWithValue("$id", rollback.RollbackId.ToString());
            rbCmd.Parameters.AddWithValue("$projectId", rollback.ProjectId.ToString());
            rbCmd.Parameters.AddWithValue("$batchId", rollback.BatchId?.ToString() ?? (object)DBNull.Value);
            rbCmd.Parameters.AddWithValue("$fromId", rollback.FromSnapshotId.ToString());
            rbCmd.Parameters.AddWithValue("$restoredId", rollback.RestoredSnapshotId.ToString());
            rbCmd.Parameters.AddWithValue("$actor", rollback.Actor);
            rbCmd.Parameters.AddWithValue("$reason", rollback.Reason);
            rbCmd.Parameters.AddWithValue("$beforeHash", rollback.BeforeStateHash);
            rbCmd.Parameters.AddWithValue("$afterHash", rollback.AfterStateHash);
            rbCmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(rollback, JsonOptions));
            rbCmd.Parameters.AddWithValue("$rolledBackAt", rollback.RolledBackAtUtc.ToString("O"));
            rbCmd.ExecuteNonQuery();
        }

        InsertMissingAuditEvents(conn, tx, audits);
        tx.Commit();
    }

    public IReadOnlyList<SnapshotRollbackRecord> GetSnapshotRollbacks(Guid projectId)
    {
        string dbPath = ResolveDbPath(projectId);
        if (!File.Exists(dbPath))
        {
            return [];
        }

        using var conn = OpenConnection(dbPath);
        EnsureSchema(conn);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT PayloadJson FROM SnapshotRollbacks WHERE ProjectId = $projectId ORDER BY RolledBackAtUtc ASC;";
        cmd.Parameters.AddWithValue("$projectId", projectId.ToString());

        var result = new List<SnapshotRollbackRecord>();
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            SnapshotRollbackRecord? rb = JsonSerializer.Deserialize<SnapshotRollbackRecord>(reader.GetString(0), JsonOptions);
            if (rb is not null)
            {
                result.Add(rb);
            }
        }
        return result;
    }

    private static void UpsertBatchLineage(SqliteConnection conn, SqliteTransaction tx, BatchLineageRecord batch)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            """
            INSERT INTO Batches (
                Id, ProjectId, ParentBatchId, BaselineVersionId, BaselineSnapshotId, BatchName, Status, CreatedAtUtc, CreatedBy)
            VALUES (
                $id, $projectId, $parentBatchId, $baselineVersionId, $baselineSnapshotId, $batchName, $status, $createdAt, $createdBy)
            ON CONFLICT(Id) DO UPDATE SET
                ParentBatchId = excluded.ParentBatchId,
                BaselineVersionId = excluded.BaselineVersionId,
                BaselineSnapshotId = excluded.BaselineSnapshotId,
                BatchName = excluded.BatchName,
                Status = excluded.Status;
            """;
        cmd.Parameters.AddWithValue("$id", batch.BatchId.ToString());
        cmd.Parameters.AddWithValue("$projectId", batch.ProjectId.ToString());
        cmd.Parameters.AddWithValue("$parentBatchId", batch.ParentBatchId?.ToString() ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$baselineVersionId", batch.BaselineVersionId?.ToString() ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$baselineSnapshotId", batch.BaselineSnapshotId?.ToString() ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$batchName", batch.BatchName);
        cmd.Parameters.AddWithValue("$status", batch.Status.ToString());
        cmd.Parameters.AddWithValue("$createdAt", batch.CreatedAtUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$createdBy", batch.CreatedBy);
        cmd.ExecuteNonQuery();
    }

    private static void UpsertBatchSnapshot(SqliteConnection conn, SqliteTransaction tx, BatchSnapshotRecord snapshot)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            """
            INSERT INTO BatchSnapshots (
                Id, ProjectId, BatchId, ParentBatchId, BaselineSnapshotId, BatchName, SnapshotLabel,
                Status, IsExplicitlyAccepted, ContainsUnacceptedRevisions, IsActive, StateSha256, PayloadJson, CreatedAtUtc)
            VALUES (
                $id, $projectId, $batchId, $parentBatchId, $baselineSnapshotId, $batchName, $snapshotLabel,
                $status, $accepted, $unacceptedRevs, $isActive, $stateSha, $payload, $createdAt)
            ON CONFLICT(Id) DO UPDATE SET
                Status = excluded.Status,
                IsExplicitlyAccepted = excluded.IsExplicitlyAccepted,
                ContainsUnacceptedRevisions = excluded.ContainsUnacceptedRevisions,
                IsActive = excluded.IsActive,
                StateSha256 = excluded.StateSha256,
                PayloadJson = excluded.PayloadJson;
            """;
        cmd.Parameters.AddWithValue("$id", snapshot.SnapshotId.ToString());
        cmd.Parameters.AddWithValue("$projectId", snapshot.ProjectId.ToString());
        cmd.Parameters.AddWithValue("$batchId", snapshot.BatchId.ToString());
        cmd.Parameters.AddWithValue("$parentBatchId", snapshot.ParentBatchId?.ToString() ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$baselineSnapshotId", snapshot.BaselineSnapshotId?.ToString() ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$batchName", snapshot.BatchName);
        cmd.Parameters.AddWithValue("$snapshotLabel", snapshot.SnapshotLabel);
        cmd.Parameters.AddWithValue("$status", snapshot.Status.ToString());
        cmd.Parameters.AddWithValue("$accepted", snapshot.IsExplicitlyAccepted ? 1 : 0);
        cmd.Parameters.AddWithValue("$unacceptedRevs", snapshot.ContainsUnacceptedRevisions ? 1 : 0);
        cmd.Parameters.AddWithValue("$isActive", snapshot.IsActive ? 1 : 0);
        cmd.Parameters.AddWithValue("$stateSha", snapshot.StateSha256);
        cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(snapshot, JsonOptions));
        cmd.Parameters.AddWithValue("$createdAt", snapshot.CreatedAtUtc.ToString("O"));
        cmd.ExecuteNonQuery();
    }
}
