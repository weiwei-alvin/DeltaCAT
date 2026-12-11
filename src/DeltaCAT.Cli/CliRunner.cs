using System.Text.Json;
using System.Text.Json.Serialization;
using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Cli;

public static class CliRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0)
        {
            PrintUsage(stderr);
            return 1;
        }

        return args[0].ToLowerInvariant() switch
        {
            "env-check" => RunEnvCheck(args[1..], stdout, stderr),
            "project" when args.Length >= 2 && string.Equals(args[1], "init", StringComparison.OrdinalIgnoreCase)
                => RunProjectInit(args[2..], stdout, stderr),
            "docx" when args.Length >= 2 && string.Equals(args[1], "inspect", StringComparison.OrdinalIgnoreCase)
                => RunDocxInspect(args[2..], stdout, stderr),
            "docx" when args.Length >= 2 && string.Equals(args[1], "tables", StringComparison.OrdinalIgnoreCase)
                => RunDocxTables(args[2..], stdout, stderr),
            "docx" when args.Length >= 2 && string.Equals(args[1], "images", StringComparison.OrdinalIgnoreCase)
                => RunDocxImages(args[2..], stdout, stderr),
            "patch" when args.Length >= 2 && (string.Equals(args[1], "redline", StringComparison.OrdinalIgnoreCase) ||
                                              string.Equals(args[1], "image", StringComparison.OrdinalIgnoreCase))
                => RunPatchRedline(args[2..], stdout, stderr),
            "patch" when args.Length >= 2 && string.Equals(args[1], "track", StringComparison.OrdinalIgnoreCase)
                => RunPatchTrack(args[2..], stdout, stderr),
            "align" when args.Length >= 2 && string.Equals(args[1], "compare", StringComparison.OrdinalIgnoreCase)
                => RunAlignCompare(args[2..], stdout, stderr),
            "align" when args.Length >= 2 && string.Equals(args[1], "confirm", StringComparison.OrdinalIgnoreCase)
                => RunAlignConfirm(args[2..], stdout, stderr),
            "nie" when args.Length >= 2 && string.Equals(args[1], "analyze", StringComparison.OrdinalIgnoreCase)
                => RunNieAnalyze(args[2..], stdout, stderr),
            "nie" when args.Length >= 2 && string.Equals(args[1], "verify", StringComparison.OrdinalIgnoreCase)
                => RunNieVerify(args[2..], stdout, stderr),
            "export" when args.Length >= 2 && string.Equals(args[1], "publish", StringComparison.OrdinalIgnoreCase)
                => RunExportPublish(args[2..], stdout, stderr),
            "--help" or "-h" or "help" => PrintUsageAndZero(stdout),
            _ => UnknownCommand(args[0], stderr)
        };
    }

    private static int RunEnvCheck(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? jsonOutPath = null;

        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--json", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                jsonOutPath = args[++i];
            }
            else
            {
                stderr.WriteLine($"Unknown or incomplete option for env-check: '{args[i]}'.");
                return 1;
            }
        }

        var service = new EnvironmentCheckService(new WindowsEnvironmentProbe());
        EnvironmentSnapshot snapshot = service.Execute();
        string json = JsonSerializer.Serialize(snapshot, JsonOptions);

        if (!string.IsNullOrWhiteSpace(jsonOutPath))
        {
            string fullOut = Path.GetFullPath(jsonOutPath);
            string? dir = Path.GetDirectoryName(fullOut);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(fullOut, json);
        }

        stdout.WriteLine(json);
        return snapshot.Status == EnvironmentStatus.Ready ? 0 : 2;
    }

    private static int RunProjectInit(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? workspace = null;
        string? name = null;
        string locale = "zh-TW->en-US";
        string? manifestOut = null;
        string? hashesOut = null;
        bool validateBatch = false;
        var docs = new List<DocumentInput>();

        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            if (string.Equals(flag, "--validate-batch", StringComparison.OrdinalIgnoreCase))
            {
                validateBatch = true;
                continue;
            }

            if (i + 1 >= args.Length)
            {
                stderr.WriteLine($"Missing value for option '{flag}'.");
                return 1;
            }

            string value = args[++i];
            switch (flag.ToLowerInvariant())
            {
                case "--workspace":
                    workspace = value;
                    break;
                case "--name":
                    name = value;
                    break;
                case "--locale":
                    locale = value;
                    break;
                case "--manifest-out":
                    manifestOut = value;
                    break;
                case "--hashes-out":
                    hashesOut = value;
                    break;
                case "--doc":
                    int eq = value.IndexOf('=');
                    if (eq <= 0 || eq >= value.Length - 1)
                    {
                        stderr.WriteLine($"Invalid --doc specification '{value}'. Expected <role>=<path>.");
                        return 1;
                    }
                    docs.Add(new DocumentInput(value[..eq], value[(eq + 1)..]));
                    break;
                default:
                    stderr.WriteLine($"Unknown option for project init: '{flag}'.");
                    return 1;
            }
        }

        if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(name) || docs.Count == 0)
        {
            stderr.WriteLine("Usage: deltacat project init --workspace <dir> --name <name> --doc <role>=<path>...");
            return 1;
        }

        var hasher = new Sha256FileHasher();
        var inspector = new DocxSafetyInspector();
        var repository = new LocalProjectRepository();
        var projector = new OpenXmlRevisionProjector(inspector, hasher);
        var inventoryReader = new OpenXmlDocxInventoryReader(inspector, hasher);
        var useCase = new CreateProjectAndRegisterSourcesUseCase(hasher, inspector, repository, projector, inventoryReader);

        ProjectCreationResult result = useCase.Execute(new CreateProjectRequest(
            WorkspacePath: workspace,
            ProjectName: name,
            Documents: docs,
            Policy: OfflinePolicy.DefaultOffline(),
            Locale: locale,
            ValidateBatchRoles: validateBatch));

        string resultJson = JsonSerializer.Serialize(result, JsonOptions);
        stdout.WriteLine(resultJson);

        if (!result.Succeeded || result.Manifest is null)
        {
            return 3;
        }

        if (!string.IsNullOrWhiteSpace(manifestOut) && result.ManifestPath is not null)
        {
            string fullManifestOut = Path.GetFullPath(manifestOut);
            EnsureParentDir(fullManifestOut);
            File.Copy(result.ManifestPath, fullManifestOut, overwrite: true);
        }

        if (!string.IsNullOrWhiteSpace(hashesOut))
        {
            string fullHashesOut = Path.GetFullPath(hashesOut);
            EnsureParentDir(fullHashesOut);
            var hashSummary = result.Manifest.Sources.Select(s => new
            {
                role = s.Role.ToCanonicalString(),
                originalPath = s.OriginalPath,
                vaultPath = s.VaultPath,
                sha256 = s.Sha256,
                byteSize = s.ByteSize,
                registeredAtUtc = s.RegisteredAtUtc
            });
            File.WriteAllText(fullHashesOut, JsonSerializer.Serialize(hashSummary, JsonOptions));
        }

        return 0;
    }

    private static int RunDocxInspect(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? inputPath = null;
        string? outDir = null;

        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            if (i + 1 >= args.Length)
            {
                stderr.WriteLine($"Missing value for option '{flag}'.");
                return 1;
            }

            string value = args[++i];
            switch (flag.ToLowerInvariant())
            {
                case "--input":
                    inputPath = value;
                    break;
                case "--out":
                    outDir = value;
                    break;
                default:
                    stderr.WriteLine($"Unknown option for docx inspect: '{flag}'.");
                    return 1;
            }
        }

        if (string.IsNullOrWhiteSpace(inputPath) || string.IsNullOrWhiteSpace(outDir))
        {
            stderr.WriteLine("Usage: deltacat docx inspect --input <path> --out <dir>");
            return 1;
        }

        var hasher = new Sha256FileHasher();
        var safety = new DocxSafetyInspector();
        var useCase = new InspectDocxUseCase(
            hasher,
            safety,
            new OpenXmlDocxInventoryReader(safety, hasher),
            new OpenXmlRevisionProjector(safety, hasher));

        DocxInspectionOutcome outcome = useCase.Execute(inputPath);
        if (!outcome.Succeeded || outcome.Inventory is null || outcome.Projection is null)
        {
            stdout.WriteLine(JsonSerializer.Serialize(outcome, JsonOptions));
            return 3;
        }

        string fullOutDir = Path.GetFullPath(outDir);
        Directory.CreateDirectory(fullOutDir);

        string invPath = Path.Combine(fullOutDir, "inventory.json");
        string projPath = Path.Combine(fullOutDir, "projection.json");
        string hashesPath = Path.Combine(fullOutDir, "hashes.json");

        File.WriteAllText(invPath, JsonSerializer.Serialize(outcome.Inventory, JsonOptions));
        File.WriteAllText(projPath, JsonSerializer.Serialize(outcome.Projection, JsonOptions));

        var hashPayload = new
        {
            inputPath = outcome.Inventory.FilePath,
            preSha256 = outcome.PreSha256,
            postSha256 = outcome.PostSha256,
            sha256Invariant = string.Equals(outcome.PreSha256, outcome.PostSha256, StringComparison.Ordinal),
            parts = outcome.Inventory.Parts.Select(p => new
            {
                partUri = p.PartUri,
                uncompressedSha256 = p.UncompressedSha256,
                uncompressedSize = p.UncompressedSize
            })
        };
        File.WriteAllText(hashesPath, JsonSerializer.Serialize(hashPayload, JsonOptions));

        stdout.WriteLine(JsonSerializer.Serialize(new
        {
            status = outcome.Status,
            inputPath = outcome.Inventory.FilePath,
            preSha256 = outcome.PreSha256,
            postSha256 = outcome.PostSha256,
            partCount = outcome.Inventory.Parts.Count,
            mainBodyBlockCount = outcome.Inventory.MainBodyBlocks.Count,
            unsupportedBoundaryCount = outcome.Inventory.UnsupportedBoundaries.Count,
            hasBlockingRevisions = outcome.Projection.HasBlockingRevisions,
            inventoryPath = invPath,
            projectionPath = projPath,
            hashesPath
        }, JsonOptions));

        return 0;
    }

    private static int RunDocxTables(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? inputPath = null;
        string? outPath = null;

        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            if (i + 1 >= args.Length)
            {
                stderr.WriteLine($"Missing value for option '{flag}'.");
                return 1;
            }

            string value = args[++i];
            switch (flag.ToLowerInvariant())
            {
                case "--input":
                    inputPath = value;
                    break;
                case "--out":
                    outPath = value;
                    break;
                default:
                    stderr.WriteLine($"Unknown option for docx tables: '{flag}'.");
                    return 1;
            }
        }

        if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath))
        {
            stderr.WriteLine("Usage: deltacat docx tables --input <path> [--out <jsonPath>]");
            return 1;
        }

        var hasher = new Sha256FileHasher();
        var safety = new DocxSafetyInspector();
        SafetyValidationResult safetyRes = safety.Inspect(inputPath);
        if (!safetyRes.IsSafe)
        {
            stdout.WriteLine(JsonSerializer.Serialize(safetyRes, JsonOptions));
            return 3;
        }

        DocxTableInventoryReport report = new OpenXmlTableInventoryReader(safety, hasher).ReadTables(inputPath);
        string json = JsonSerializer.Serialize(report, JsonOptions);
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            string fullOut = Path.GetFullPath(outPath);
            EnsureParentDir(fullOut);
            File.WriteAllText(fullOut, json);
        }

        stdout.WriteLine(json);
        return 0;
    }

    private static int RunDocxImages(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? inputPath = null;
        string? outPath = null;

        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            if (i + 1 >= args.Length)
            {
                stderr.WriteLine($"Missing value for option '{flag}'.");
                return 1;
            }

            string value = args[++i];
            switch (flag.ToLowerInvariant())
            {
                case "--input":
                    inputPath = value;
                    break;
                case "--out":
                    outPath = value;
                    break;
                default:
                    stderr.WriteLine($"Unknown option for docx images: '{flag}'.");
                    return 1;
            }
        }

        if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath))
        {
            stderr.WriteLine("Usage: deltacat docx images --input <path> [--out <jsonPath>]");
            return 1;
        }

        var hasher = new Sha256FileHasher();
        var safety = new DocxSafetyInspector();
        SafetyValidationResult safetyRes = safety.Inspect(inputPath);
        if (!safetyRes.IsSafe)
        {
            stdout.WriteLine(JsonSerializer.Serialize(safetyRes, JsonOptions));
            return 3;
        }

        DocxImageInventoryReport report = new OpenXmlImageInventoryReader(safety, hasher).ReadImages(inputPath);
        string json = JsonSerializer.Serialize(report, JsonOptions);
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            string fullOut = Path.GetFullPath(outPath);
            EnsureParentDir(fullOut);
            File.WriteAllText(fullOut, json);
        }

        stdout.WriteLine(json);
        return 0;
    }

    private static int RunPatchRedline(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? inputPath = null;
        string? planPath = null;
        string? outPath = null;
        string? reportPath = null;
        string? partHashesPath = null;
        string? sdkValidationPath = null;
        string? xmlDiffPath = null;

        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            if (i + 1 >= args.Length)
            {
                stderr.WriteLine($"Missing value for option '{flag}'.");
                return 1;
            }

            string value = args[++i];
            switch (flag.ToLowerInvariant())
            {
                case "--input":
                    inputPath = value;
                    break;
                case "--plan":
                    planPath = value;
                    break;
                case "--out":
                    outPath = value;
                    break;
                case "--report":
                    reportPath = value;
                    break;
                case "--part-hashes":
                    partHashesPath = value;
                    break;
                case "--sdk-validation":
                    sdkValidationPath = value;
                    break;
                case "--xml-diff":
                    xmlDiffPath = value;
                    break;
                default:
                    stderr.WriteLine($"Unknown option for patch redline: '{flag}'.");
                    return 1;
            }
        }

        if (string.IsNullOrWhiteSpace(inputPath) || string.IsNullOrWhiteSpace(planPath) || string.IsNullOrWhiteSpace(outPath))
        {
            stderr.WriteLine("Usage: deltacat patch redline --input <source.docx> --plan <plan.json> --out <output.docx> [--report <path>] [--part-hashes <path>] [--sdk-validation <path>] [--xml-diff <path>]");
            return 1;
        }

        string fullPlanPath = Path.GetFullPath(planPath);
        if (!File.Exists(fullPlanPath))
        {
            stderr.WriteLine($"Patch plan not found: {fullPlanPath}");
            return 1;
        }

        PatchPlan? loadedPlan = JsonSerializer.Deserialize<PatchPlan>(File.ReadAllText(fullPlanPath), JsonOptions);
        if (loadedPlan is null)
        {
            stderr.WriteLine("Failed to parse patch plan JSON.");
            return 1;
        }

        PatchPlan effectivePlan = loadedPlan with
        {
            SourceDocxPath = Path.GetFullPath(inputPath),
            OutputDocxPath = Path.GetFullPath(outPath),
            Mode = OutputMode.Redline
        };

        var hasher = new Sha256FileHasher();
        var safety = new DocxSafetyInspector();
        var useCase = new ApplyPatchPlanUseCase(hasher, safety, new OpenXmlRedlinePatcher(safety, hasher));
        PatchExecutionResult result = useCase.Execute(effectivePlan);

        string resultJson = JsonSerializer.Serialize(result, JsonOptions);
        stdout.WriteLine(resultJson);

        if (!string.IsNullOrWhiteSpace(reportPath))
        {
            string fullReport = Path.GetFullPath(reportPath);
            EnsureParentDir(fullReport);
            File.WriteAllText(fullReport, resultJson);
        }

        if (!result.Succeeded)
        {
            return 3;
        }

        if (!string.IsNullOrWhiteSpace(partHashesPath))
        {
            string fullPartHashes = Path.GetFullPath(partHashesPath);
            EnsureParentDir(fullPartHashes);
            File.WriteAllText(fullPartHashes, JsonSerializer.Serialize(result.PartHashes, JsonOptions));
        }

        if (!string.IsNullOrWhiteSpace(sdkValidationPath))
        {
            string fullSdk = Path.GetFullPath(sdkValidationPath);
            EnsureParentDir(fullSdk);
            var sdkObj = new
            {
                baselineErrorCount = result.BaselineSdkErrors.Count,
                postPatchErrorCount = result.PostPatchSdkErrors.Count,
                newErrorCount = result.NewSdkErrors.Count,
                baselineSdkErrors = result.BaselineSdkErrors,
                postPatchSdkErrors = result.PostPatchSdkErrors,
                newSdkErrors = result.NewSdkErrors
            };
            File.WriteAllText(fullSdk, JsonSerializer.Serialize(sdkObj, JsonOptions));
        }

        if (!string.IsNullOrWhiteSpace(xmlDiffPath) && result.OutputDocxPath is not null)
        {
            string fullXmlDiff = Path.GetFullPath(xmlDiffPath);
            EnsureParentDir(fullXmlDiff);
            string beforeXml = ReadZipEntryText(result.SourceDocxPath, "word/document.xml");
            string afterXml = ReadZipEntryText(result.OutputDocxPath, "word/document.xml");
            File.WriteAllText(
                fullXmlDiff,
                $"=== SOURCE word/document.xml (SHA-256 {result.SourcePreSha256}) ===\n{beforeXml}\n\n" +
                $"=== PATCHED word/document.xml (SHA-256 {result.OutputSha256}) ===\n{afterXml}\n");
        }

        return 0;
    }

    private static int RunPatchTrack(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? inputPath = null;
        string? planPath = null;
        string? outPath = null;
        string? author = null;
        DateTimeOffset? timestamp = null;
        PreExistingRevisionPolicy? preExistingPolicy = null;
        bool acknowledgeBaseline = false;
        string? reportPath = null;
        string? partHashesPath = null;
        string? sdkValidationPath = null;
        string? xmlDiffPath = null;

        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            if (string.Equals(flag, "--acknowledge-baseline", StringComparison.OrdinalIgnoreCase))
            {
                acknowledgeBaseline = true;
                continue;
            }

            if (i + 1 >= args.Length)
            {
                stderr.WriteLine($"Missing value for option '{flag}'.");
                return 1;
            }

            string value = args[++i];
            switch (flag.ToLowerInvariant())
            {
                case "--input":
                    inputPath = value;
                    break;
                case "--plan":
                    planPath = value;
                    break;
                case "--out":
                    outPath = value;
                    break;
                case "--author":
                    author = value;
                    break;
                case "--timestamp":
                    if (!DateTimeOffset.TryParse(value, out DateTimeOffset parsedTs))
                    {
                        stderr.WriteLine($"Invalid ISO timestamp '{value}'.");
                        return 1;
                    }
                    timestamp = parsedTs;
                    break;
                case "--preexisting-policy":
                    if (!Enum.TryParse<PreExistingRevisionPolicy>(value, ignoreCase: true, out PreExistingRevisionPolicy parsedPolicy))
                    {
                        stderr.WriteLine($"Invalid preexisting policy '{value}'. Expected Block, KeepAndLayer, or RequireBaseline.");
                        return 1;
                    }
                    preExistingPolicy = parsedPolicy;
                    break;
                case "--report":
                    reportPath = value;
                    break;
                case "--part-hashes":
                    partHashesPath = value;
                    break;
                case "--sdk-validation":
                    sdkValidationPath = value;
                    break;
                case "--xml-diff":
                    xmlDiffPath = value;
                    break;
                default:
                    stderr.WriteLine($"Unknown option for patch track: '{flag}'.");
                    return 1;
            }
        }

        if (string.IsNullOrWhiteSpace(inputPath) || string.IsNullOrWhiteSpace(planPath) || string.IsNullOrWhiteSpace(outPath))
        {
            stderr.WriteLine("Usage: deltacat patch track --input <source.docx> --plan <plan.json> --out <output.docx> [--author <name>] [--timestamp <iso>] [--preexisting-policy <Block|KeepAndLayer|RequireBaseline>] [--acknowledge-baseline] [--report <path>] [--part-hashes <path>] [--sdk-validation <path>] [--xml-diff <path>]");
            return 1;
        }

        string fullPlanPath = Path.GetFullPath(planPath);
        if (!File.Exists(fullPlanPath))
        {
            stderr.WriteLine($"Patch plan not found: {fullPlanPath}");
            return 1;
        }

        PatchPlan? loadedPlan = JsonSerializer.Deserialize<PatchPlan>(File.ReadAllText(fullPlanPath), JsonOptions);
        if (loadedPlan is null)
        {
            stderr.WriteLine("Failed to parse patch plan JSON.");
            return 1;
        }

        PatchPlan effectivePlan = loadedPlan with
        {
            SourceDocxPath = Path.GetFullPath(inputPath),
            OutputDocxPath = Path.GetFullPath(outPath),
            Mode = OutputMode.TrackRevisions,
            RevisionAuthor = author ?? loadedPlan.RevisionAuthor,
            RevisionTimestampUtc = timestamp ?? loadedPlan.RevisionTimestampUtc,
            PreExistingPolicy = preExistingPolicy ?? loadedPlan.PreExistingPolicy,
            BaselineRevisionAcknowledged = acknowledgeBaseline || loadedPlan.BaselineRevisionAcknowledged
        };

        var hasher = new Sha256FileHasher();
        var safety = new DocxSafetyInspector();
        var useCase = new ApplyPatchPlanUseCase(hasher, safety, new OpenXmlTrackedRevisionPatcher(safety, hasher));
        PatchExecutionResult result = useCase.Execute(effectivePlan);

        string resultJson = JsonSerializer.Serialize(result, JsonOptions);
        stdout.WriteLine(resultJson);

        if (!string.IsNullOrWhiteSpace(reportPath))
        {
            string fullReport = Path.GetFullPath(reportPath);
            EnsureParentDir(fullReport);
            File.WriteAllText(fullReport, resultJson);
        }

        if (!result.Succeeded)
        {
            return 3;
        }

        if (!string.IsNullOrWhiteSpace(partHashesPath))
        {
            string fullPartHashes = Path.GetFullPath(partHashesPath);
            EnsureParentDir(fullPartHashes);
            File.WriteAllText(fullPartHashes, JsonSerializer.Serialize(result.PartHashes, JsonOptions));
        }

        if (!string.IsNullOrWhiteSpace(sdkValidationPath))
        {
            string fullSdk = Path.GetFullPath(sdkValidationPath);
            EnsureParentDir(fullSdk);
            var sdkObj = new
            {
                baselineErrorCount = result.BaselineSdkErrors.Count,
                postPatchErrorCount = result.PostPatchSdkErrors.Count,
                newErrorCount = result.NewSdkErrors.Count,
                baselineSdkErrors = result.BaselineSdkErrors,
                postPatchSdkErrors = result.PostPatchSdkErrors,
                newSdkErrors = result.NewSdkErrors
            };
            File.WriteAllText(fullSdk, JsonSerializer.Serialize(sdkObj, JsonOptions));
        }

        if (!string.IsNullOrWhiteSpace(xmlDiffPath) && result.OutputDocxPath is not null)
        {
            string fullXmlDiff = Path.GetFullPath(xmlDiffPath);
            EnsureParentDir(fullXmlDiff);
            string beforeXml = ReadZipEntryText(result.SourceDocxPath, "word/document.xml");
            string afterXml = ReadZipEntryText(result.OutputDocxPath, "word/document.xml");
            string settingsXml = ReadZipEntryText(result.OutputDocxPath, "word/settings.xml");
            File.WriteAllText(
                fullXmlDiff,
                $"=== SOURCE word/document.xml (SHA-256 {result.SourcePreSha256}) ===\n{beforeXml}\n\n" +
                $"=== TRACKED word/document.xml (SHA-256 {result.OutputSha256}) ===\n{afterXml}\n\n" +
                $"=== TRACKED word/settings.xml ===\n{settingsXml}\n");
        }

        return 0;
    }

    private static int RunAlignCompare(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? oldZh = null;
        string? newZh = null;
        string? oldEn = null;
        string? comparison = null;
        string? outPath = null;
        var excludes = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            if (i + 1 >= args.Length)
            {
                stderr.WriteLine($"Missing value for option '{flag}'.");
                return 1;
            }

            string value = args[++i];
            switch (flag.ToLowerInvariant())
            {
                case "--old-zh": oldZh = value; break;
                case "--new-zh": newZh = value; break;
                case "--old-en": oldEn = value; break;
                case "--comparison": comparison = value; break;
                case "--exclude": excludes.Add(value); break;
                case "--out": outPath = value; break;
                default:
                    stderr.WriteLine($"Unknown option for align compare: '{flag}'.");
                    return 1;
            }
        }

        // --new-zh may be omitted only in comparison-only mode, where the
        // tracked comparison document supplies both Chinese baselines.
        if (string.IsNullOrWhiteSpace(oldEn) ||
            (string.IsNullOrWhiteSpace(newZh) && string.IsNullOrWhiteSpace(comparison)))
        {
            stderr.WriteLine("Usage: deltacat align compare [--old-zh <path>] --new-zh <path> --old-en <path> [--comparison <path>] [--exclude <pattern>...] [--out <jsonPath>]");
            stderr.WriteLine("   or: deltacat align compare --comparison <tracked-zh.docx> --old-en <path> [--exclude <pattern>...] [--out <jsonPath>]");
            return 1;
        }

        var hasher = new Sha256FileHasher();
        var safety = new DocxSafetyInspector();
        var useCase = new CrossLanguageAlignmentUseCase(
            hasher,
            safety,
            new OpenXmlDocxInventoryReader(safety, hasher),
            new OpenXmlRevisionProjector(safety, hasher));

        AlignmentReport report = useCase.CompareAndAlign(new CompareAndAlignRequest(
            OldZhPath: oldZh,
            NewZhPath: newZh,
            OldEnPath: oldEn,
            ComparisonPath: comparison,
            ExcludeSectionPatterns: excludes));

        string json = JsonSerializer.Serialize(report, JsonOptions);
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            string fullOut = Path.GetFullPath(outPath);
            EnsureParentDir(fullOut);
            File.WriteAllText(fullOut, json);
        }

        stdout.WriteLine(json);
        return report.GlobalBlockReasons.Count > 0 ? 3 : 0;
    }

    private static int RunAlignConfirm(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? reportPath = null;
        string? confirmPath = null;
        string? outPath = null;

        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            if (i + 1 >= args.Length)
            {
                stderr.WriteLine($"Missing value for option '{flag}'.");
                return 1;
            }

            string value = args[++i];
            switch (flag.ToLowerInvariant())
            {
                case "--report": reportPath = value; break;
                case "--confirmations": confirmPath = value; break;
                case "--out": outPath = value; break;
                default:
                    stderr.WriteLine($"Unknown option for align confirm: '{flag}'.");
                    return 1;
            }
        }

        if (string.IsNullOrWhiteSpace(reportPath) || string.IsNullOrWhiteSpace(confirmPath))
        {
            stderr.WriteLine("Usage: deltacat align confirm --report <candidates.json> --confirmations <confirm.json> [--out <confirmed.json>]");
            return 1;
        }

        AlignmentReport? report = JsonSerializer.Deserialize<AlignmentReport>(File.ReadAllText(Path.GetFullPath(reportPath)), JsonOptions);
        ManualConfirmationRequest? req = JsonSerializer.Deserialize<ManualConfirmationRequest>(File.ReadAllText(Path.GetFullPath(confirmPath)), JsonOptions);
        if (report is null || req is null)
        {
            stderr.WriteLine("Failed to parse alignment report or confirmation request JSON.");
            return 1;
        }

        var hasher = new Sha256FileHasher();
        var safety = new DocxSafetyInspector();
        var useCase = new CrossLanguageAlignmentUseCase(
            hasher,
            safety,
            new OpenXmlDocxInventoryReader(safety, hasher),
            new OpenXmlRevisionProjector(safety, hasher));

        ConfirmedAlignmentResult result = useCase.ConfirmAlignments(report, req);
        string json = JsonSerializer.Serialize(result, JsonOptions);
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            string fullOut = Path.GetFullPath(outPath);
            EnsureParentDir(fullOut);
            File.WriteAllText(fullOut, json);
        }

        stdout.WriteLine(json);
        return result.Succeeded ? 0 : 3;
    }

    private static int RunNieAnalyze(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? caseId = null;
        string? suiteDir = null;
        string? oldZh = null;
        string? newZh = null;
        string? oldEn = null;
        string? policyPath = null;
        string? outPath = null;
        string? tmLogPath = null;
        bool approveTm = false;
        var approveTmCases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            if (string.Equals(flag, "--approve-tm", StringComparison.OrdinalIgnoreCase))
            {
                approveTm = true;
                continue;
            }

            if (i + 1 >= args.Length)
            {
                stderr.WriteLine($"Missing value for option '{flag}'.");
                return 1;
            }

            string value = args[++i];
            switch (flag.ToLowerInvariant())
            {
                case "--case": caseId = value; break;
                case "--suite-dir": suiteDir = value; break;
                case "--old-zh": oldZh = value; break;
                case "--new-zh": newZh = value; break;
                case "--old-en": oldEn = value; break;
                case "--policy": policyPath = value; break;
                case "--approve-tm-cases":
                    foreach (string c in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        approveTmCases.Add(c);
                    }
                    break;
                case "--out": outPath = value; break;
                case "--tm-log": tmLogPath = value; break;
                default:
                    stderr.WriteLine($"Unknown option for nie analyze: '{flag}'.");
                    return 1;
            }
        }

        if (string.IsNullOrWhiteSpace(policyPath) ||
            (string.IsNullOrWhiteSpace(suiteDir) && (string.IsNullOrWhiteSpace(newZh) || string.IsNullOrWhiteSpace(oldEn))))
        {
            stderr.WriteLine("Usage: deltacat nie analyze (--suite-dir <dir> | [--case <id>] [--old-zh <p>] --new-zh <p> --old-en <p>) --policy <policy.json> [--approve-tm] [--approve-tm-cases <c1,c2>] [--out <actual.json>] [--tm-log <tm.log>]");
            return 1;
        }

        NumericPolicy? policy = JsonSerializer.Deserialize<NumericPolicy>(File.ReadAllText(Path.GetFullPath(policyPath)), JsonOptions);
        if (policy is null)
        {
            stderr.WriteLine("Failed to parse numeric policy JSON.");
            return 1;
        }

        var hasher = new Sha256FileHasher();
        var safety = new DocxSafetyInspector();
        var tmSink = new InMemoryFakeTmSink();
        var useCase = new NumericIntelligenceUseCase(
            hasher,
            safety,
            new OpenXmlDocxInventoryReader(safety, hasher),
            new OpenXmlTableInventoryReader(safety, hasher),
            tmSink);

        var results = new List<NumericAnalysisResult>();
        if (!string.IsNullOrWhiteSpace(suiteDir))
        {
            string fullSuite = Path.GetFullPath(suiteDir);
            foreach (string subDir in Directory.GetDirectories(fullSuite).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string cid = Path.GetFileName(subDir);
                string cNewZh = Path.Combine(subDir, "new_zh.docx");
                string cOldEn = Path.Combine(subDir, "old_en.docx");
                string cOldZh = Path.Combine(subDir, "old_zh.docx");
                if (!File.Exists(cNewZh) || !File.Exists(cOldEn))
                {
                    continue;
                }

                results.Add(useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
                    cid,
                    File.Exists(cOldZh) ? cOldZh : null,
                    cNewZh,
                    cOldEn,
                    policy,
                    ApproveFullParagraphForTm: approveTm || approveTmCases.Contains(cid))));
            }
        }
        else
        {
            results.Add(useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
                caseId ?? "case-01",
                oldZh,
                newZh!,
                oldEn!,
                policy,
                ApproveFullParagraphForTm: approveTm)));
        }

        string json = JsonSerializer.Serialize(results, JsonOptions);
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            string fullOut = Path.GetFullPath(outPath);
            EnsureParentDir(fullOut);
            File.WriteAllText(fullOut, json);
        }

        if (!string.IsNullOrWhiteSpace(tmLogPath))
        {
            string fullTmLog = Path.GetFullPath(tmLogPath);
            EnsureParentDir(fullTmLog);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"# Fake TM Sink Log (Entries={tmSink.Entries.Count})");
            foreach (TmEntry entry in tmSink.Entries)
            {
                sb.AppendLine($"[{entry.RecordedAtUtc:O}] case={entry.CaseId} route={entry.Route} path={entry.BlockStructuralPath} approved={entry.IsApproved} qa={entry.IsQaVerified} zh=\"{entry.SourceZhParagraph}\" en=\"{entry.TargetEnParagraph}\"");
            }
            File.WriteAllText(fullTmLog, sb.ToString());
        }

        stdout.WriteLine(json);
        bool anyBlockedFailure = results.Any(r => !r.Succeeded);
        return anyBlockedFailure ? 3 : 0;
    }

    private static int RunNieVerify(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? actualPath = null;
        string? expectedPath = null;
        string? outPath = null;

        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            if (i + 1 >= args.Length)
            {
                stderr.WriteLine($"Missing value for option '{flag}'.");
                return 1;
            }

            string value = args[++i];
            switch (flag.ToLowerInvariant())
            {
                case "--actual": actualPath = value; break;
                case "--expected": expectedPath = value; break;
                case "--out": outPath = value; break;
                default:
                    stderr.WriteLine($"Unknown option for nie verify: '{flag}'.");
                    return 1;
            }
        }

        if (string.IsNullOrWhiteSpace(actualPath) || string.IsNullOrWhiteSpace(expectedPath))
        {
            stderr.WriteLine("Usage: deltacat nie verify --actual <actual.json> --expected <expected-numeric.json> [--out <qa-report.json>]");
            return 1;
        }

        List<NumericAnalysisResult>? results = JsonSerializer.Deserialize<List<NumericAnalysisResult>>(File.ReadAllText(Path.GetFullPath(actualPath)), JsonOptions);
        if (results is null)
        {
            stderr.WriteLine("Failed to parse actual NIE results JSON.");
            return 1;
        }

        var hasher = new Sha256FileHasher();
        var safety = new DocxSafetyInspector();
        var useCase = new NumericIntelligenceUseCase(
            hasher,
            safety,
            new OpenXmlDocxInventoryReader(safety, hasher),
            new OpenXmlTableInventoryReader(safety, hasher),
            new InMemoryFakeTmSink());

        NumericQaReport report = useCase.VerifyAgainstExpectedManifest(results, Path.GetFullPath(expectedPath));
        string json = JsonSerializer.Serialize(report, JsonOptions);
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            string fullOut = Path.GetFullPath(outPath);
            EnsureParentDir(fullOut);
            File.WriteAllText(fullOut, json);
        }

        stdout.WriteLine(json);
        return report.Succeeded ? 0 : 3;
    }

    private static int RunExportPublish(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? inputPath = null;
        string? planPath = null;
        string? outPath = null;
        string? expectedSourceSha = null;
        string? nieQaPath = null;
        string? reportPath = null;
        var allowedParts = new HashSet<string>(StringComparer.Ordinal);
        ExportFaultInjectionKind fault = ExportFaultInjectionKind.None;

        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            if (i + 1 >= args.Length)
            {
                stderr.WriteLine($"Missing value for option '{flag}'.");
                return 1;
            }

            string value = args[++i];
            switch (flag.ToLowerInvariant())
            {
                case "--input": inputPath = value; break;
                case "--plan": planPath = value; break;
                case "--out": outPath = value; break;
                case "--expected-source-sha256": expectedSourceSha = value; break;
                case "--nie-qa": nieQaPath = value; break;
                case "--allow-part": allowedParts.Add(value); break;
                case "--fault-inject":
                    if (!Enum.TryParse(value, ignoreCase: true, out fault))
                    {
                        stderr.WriteLine($"Invalid fault-inject mode: '{value}'.");
                        return 1;
                    }
                    break;
                case "--report": reportPath = value; break;
                default:
                    stderr.WriteLine($"Unknown option for export publish: '{flag}'.");
                    return 1;
            }
        }

        if (string.IsNullOrWhiteSpace(inputPath) || string.IsNullOrWhiteSpace(planPath) || string.IsNullOrWhiteSpace(outPath))
        {
            stderr.WriteLine("Usage: deltacat export publish --input <src.docx> --plan <plan.json> --out <dest.docx> [--expected-source-sha256 <hex>] [--nie-qa <qa.json>] [--allow-part <uri>...] [--fault-inject <None|SourceHashDriftBeforePublish|MidFlightValidationFailure>] [--report <path>]");
            return 1;
        }

        PatchPlan? parsedPlan = JsonSerializer.Deserialize<PatchPlan>(File.ReadAllText(Path.GetFullPath(planPath)), JsonOptions);
        if (parsedPlan is null)
        {
            stderr.WriteLine("Failed to parse patch plan JSON.");
            return 1;
        }

        NumericQaReport? qaReport = null;
        if (!string.IsNullOrWhiteSpace(nieQaPath))
        {
            qaReport = JsonSerializer.Deserialize<NumericQaReport>(File.ReadAllText(Path.GetFullPath(nieQaPath)), JsonOptions);
        }

        var hasher = new Sha256FileHasher();
        var safety = new DocxSafetyInspector();
        var useCase = new TransactionalExportUseCase(
            hasher,
            safety,
            new OpenXmlDocxInventoryReader(safety, hasher),
            new OpenXmlRevisionProjector(safety, hasher),
            new ApplyPatchPlanUseCase(hasher, safety, new OpenXmlRedlinePatcher(safety, hasher)),
            new ApplyPatchPlanUseCase(hasher, safety, new OpenXmlTrackedRevisionPatcher(safety, hasher)));

        PatchPlan effectivePlan = parsedPlan with
        {
            SourceDocxPath = Path.GetFullPath(inputPath),
            OutputDocxPath = Path.GetFullPath(outPath)
        };

        TransactionalExportResult result = useCase.Execute(new TransactionalExportRequest(
            Plan: effectivePlan,
            DestinationPath: Path.GetFullPath(outPath),
            ExpectedSourceSha256: expectedSourceSha,
            NumericQa: qaReport,
            AllowedMutatedPartUris: allowedParts.Count > 0 ? allowedParts : null,
            FaultInjection: fault));

        string json = JsonSerializer.Serialize(result, JsonOptions);
        if (!string.IsNullOrWhiteSpace(reportPath))
        {
            string fullRep = Path.GetFullPath(reportPath);
            EnsureParentDir(fullRep);
            File.WriteAllText(fullRep, json);
        }

        stdout.WriteLine(json);
        return result.Succeeded ? 0 : 3;
    }

    private static string ReadZipEntryText(string docxPath, string entryPath)
    {
        using var fs = new FileStream(docxPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Read, leaveOpen: false);
        var entry = archive.GetEntry(entryPath);
        if (entry is null)
        {
            return string.Empty;
        }
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    private static void EnsureParentDir(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    private static int PrintUsageAndZero(TextWriter stdout)
    {
        PrintUsage(stdout);
        return 0;
    }

    private static int UnknownCommand(string cmd, TextWriter stderr)
    {
        stderr.WriteLine($"Unknown command '{cmd}'.");
        PrintUsage(stderr);
        return 1;
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("DeltaCAT CLI (P0-001/P0-002/P0-003/P0-004)");
        writer.WriteLine("Commands:");
        writer.WriteLine("  env-check [--json <path>]");
        writer.WriteLine("  project init --workspace <dir> --name <name> --doc <role>=<path> [--doc <role>=<path>...] [--locale <locale>] [--validate-batch] [--manifest-out <path>] [--hashes-out <path>]");
        writer.WriteLine("  docx inspect --input <path> --out <dir>");
        writer.WriteLine("  patch redline --input <source.docx> --plan <plan.json> --out <output.docx> [--report <path>] [--part-hashes <path>] [--sdk-validation <path>] [--xml-diff <path>]");
        writer.WriteLine("  patch track --input <source.docx> --plan <plan.json> --out <output.docx> [--author <name>] [--timestamp <iso>] [--preexisting-policy <Block|KeepAndLayer|RequireBaseline>] [--acknowledge-baseline] [--report <path>] [--part-hashes <path>] [--sdk-validation <path>] [--xml-diff <path>]");
    }
}
