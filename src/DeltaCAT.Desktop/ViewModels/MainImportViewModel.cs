using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeltaCAT.Application;
using DeltaCAT.Desktop.Services;
using DeltaCAT.Domain;

namespace DeltaCAT.Desktop.ViewModels;

public sealed class MainImportViewModel : ViewModelBase
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly DesktopServices _services;

    private string _batchName = "2026-Annual-Report-Batch";
    private string _workspacePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DeltaCAT-Batches", "Batch-01");
    private string _yearMappingText = "113=2024, 114=2025, 115=2026";
    private string _excludeSectionsText = "壹、致股東會報告書";
    private OutputMode _selectedOutputMode = OutputMode.TrackRevisions;

    private string _oldZhPath = string.Empty;
    private string _newZhPath = string.Empty;
    private string _oldEnPath = string.Empty;
    private string _comparisonPath = string.Empty;

    private string _overallStatus = "DRAFT";
    private bool _isBlocked;
    private string _blockingBannerMessage = string.Empty;
    private bool _batchInitialized;
    private string _manifestPath = string.Empty;
    private string _databasePath = string.Empty;
    private string _hostEnvironmentSummary = "Checking host environment...";

    public MainImportViewModel(DesktopServices services)
    {
        _services = services;

        RolePreflights =
        [
            new RolePreflightItemViewModel { RoleName = "old_zh", RoleLabel = "Old Chinese (old_zh)", IsOptional = true },
            new RolePreflightItemViewModel { RoleName = "new_zh", RoleLabel = "New Chinese (new_zh)", IsOptional = false },
            new RolePreflightItemViewModel { RoleName = "old_en", RoleLabel = "Old English Master (old_en)", IsOptional = false },
            new RolePreflightItemViewModel { RoleName = "comparison", RoleLabel = "Comparison Redline (comparison)", IsOptional = false }
        ];

        Warnings = [];
        AvailableOutputModes = [OutputMode.TrackRevisions, OutputMode.Redline];

        RunPreflightCommand = new RelayCommand(_ => ExecutePreflight());
        ImportBatchCommand = new RelayCommand(_ => ExecuteImport());

        RefreshHostEnvironment();
    }

    public string BatchName { get => _batchName; set => SetProperty(ref _batchName, value); }
    public string WorkspacePath { get => _workspacePath; set => SetProperty(ref _workspacePath, value); }
    public string YearMappingText { get => _yearMappingText; set => SetProperty(ref _yearMappingText, value); }
    public string ExcludeSectionsText { get => _excludeSectionsText; set => SetProperty(ref _excludeSectionsText, value); }
    public OutputMode SelectedOutputMode { get => _selectedOutputMode; set => SetProperty(ref _selectedOutputMode, value); }

    public string OldZhPath { get => _oldZhPath; set => SetProperty(ref _oldZhPath, value); }
    public string NewZhPath { get => _newZhPath; set => SetProperty(ref _newZhPath, value); }
    public string OldEnPath { get => _oldEnPath; set => SetProperty(ref _oldEnPath, value); }
    public string ComparisonPath { get => _comparisonPath; set => SetProperty(ref _comparisonPath, value); }

    public string OverallStatus { get => _overallStatus; private set => SetProperty(ref _overallStatus, value); }
    public bool IsBlocked { get => _isBlocked; private set => SetProperty(ref _isBlocked, value); }
    public string BlockingBannerMessage { get => _blockingBannerMessage; private set => SetProperty(ref _blockingBannerMessage, value); }
    public bool BatchInitialized { get => _batchInitialized; private set => SetProperty(ref _batchInitialized, value); }
    public string ManifestPath { get => _manifestPath; private set => SetProperty(ref _manifestPath, value); }
    public string DatabasePath { get => _databasePath; private set => SetProperty(ref _databasePath, value); }
    public string HostEnvironmentSummary { get => _hostEnvironmentSummary; private set => SetProperty(ref _hostEnvironmentSummary, value); }

    public ObservableCollection<RolePreflightItemViewModel> RolePreflights { get; }
    public ObservableCollection<string> Warnings { get; }
    public IReadOnlyList<OutputMode> AvailableOutputModes { get; }

    public RelayCommand RunPreflightCommand { get; }
    public RelayCommand ImportBatchCommand { get; }

    public void RefreshHostEnvironment()
    {
        EnvironmentSnapshot snap = _services.EnvironmentChecker.Execute();
        HostEnvironmentSummary = snap.Status == EnvironmentStatus.Ready
            ? $"Offline Local-First • Windows {snap.OsVersion} • .NET {snap.DotNetSdkVersion} • Word {snap.WordVersion}"
            : $"Host {snap.Status}: {string.Join("; ", snap.BlockingReasons)}";
    }

    public void LoadDemoScenario(string fixtureDir, bool blockedScenario, string workspaceDir)
    {
        string fullFixture = Path.GetFullPath(fixtureDir);
        WorkspacePath = workspaceDir;
        YearMappingText = "113=2024, 114=2025, 115=2026";
        ExcludeSectionsText = "壹、致股東會報告書";
        SelectedOutputMode = OutputMode.TrackRevisions;

        if (!blockedScenario)
        {
            BatchName = "2026-Annual-Report-S09-Valid";
            OldZhPath = Path.Combine(fullFixture, "old_zh.docx");
            NewZhPath = Path.Combine(fullFixture, "new_zh.docx");
            OldEnPath = Path.Combine(fullFixture, "old_en.docx");
            ComparisonPath = Path.Combine(fullFixture, "comparison-matching.docx");
            ExecuteImport();
        }
        else
        {
            BatchName = "2026-Annual-Report-Blocked-Check";
            OldZhPath = Path.Combine(fullFixture, "old_zh.docx");
            NewZhPath = Path.Combine(fullFixture, "new_zh.docx");
            OldEnPath = Path.Combine(fullFixture, "old_en.docx");
            ComparisonPath = Path.Combine(fullFixture, "comparison-contradictory.docx");
            ExecuteImport();
        }
    }

    public void ExecutePreflight()
    {
        Warnings.Clear();
        BatchInitialized = false;
        ManifestPath = string.Empty;
        DatabasePath = string.Empty;

        var pathMap = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["old_zh"] = OldZhPath.Trim(),
            ["new_zh"] = NewZhPath.Trim(),
            ["old_en"] = OldEnPath.Trim(),
            ["comparison"] = ComparisonPath.Trim()
        };

        var docInputs = new List<DocumentInput>();
        var perDocFailures = new List<string>();

        foreach (RolePreflightItemViewModel item in RolePreflights)
        {
            string p = pathMap[item.RoleName];
            item.FilePath = p;

            if (string.IsNullOrWhiteSpace(p))
            {
                item.IsPresent = false;
                item.FileName = "(Not Selected)";
                item.ByteSize = 0;
                item.Sha256 = string.Empty;
                item.HasRevisions = false;
                item.HasBlockingRevisions = false;
                item.RevisionSummary = item.IsOptional ? "Optional (omitted)" : "Required role missing";
                item.UnsupportedBoundariesSummary = "None";
                item.ErrorDetail = string.Empty;
                item.StatusBadge = item.IsOptional ? "Review" : "Missing";
                if (item.IsOptional)
                {
                    Warnings.Add("LoweredAlignmentConfidence: Optional role 'old_zh' is omitted; manual review required for ambiguous diffs.");
                }
                continue;
            }

            item.IsPresent = true;
            item.FileName = Path.GetFileName(p);
            docInputs.Add(new DocumentInput(item.RoleName, p));

            DocxInspectionOutcome outcome = _services.DocxInspector.Execute(p);
            if (!outcome.Succeeded || outcome.Inventory is null || outcome.Projection is null)
            {
                item.ByteSize = File.Exists(p) ? new FileInfo(p).Length : 0;
                item.Sha256 = outcome.PreSha256;
                item.HasRevisions = false;
                item.HasBlockingRevisions = false;
                item.RevisionSummary = "Inspection failed";
                item.UnsupportedBoundariesSummary = outcome.BlockReasons.Count > 0
                    ? string.Join(", ", outcome.BlockReasons)
                    : "Blocked";
                item.ErrorDetail = string.Join("; ", outcome.Errors);
                item.StatusBadge = "Blocked";
                perDocFailures.Add($"[{item.RoleName}] {string.Join(", ", outcome.BlockReasons)}: {item.ErrorDetail}");
                continue;
            }

            item.ByteSize = outcome.Inventory.ByteSize;
            item.Sha256 = outcome.PostSha256;
            bool hasSimpleRevs = outcome.Projection.Blocks.Any(b => b.HasSimpleInsertions || b.HasSimpleDeletions);
            item.HasRevisions = hasSimpleRevs || outcome.Projection.HasBlockingRevisions;
            item.HasBlockingRevisions = outcome.Projection.HasBlockingRevisions;
            item.RevisionSummary = outcome.Projection.HasBlockingRevisions
                ? "Blocking revisions detected"
                : (hasSimpleRevs ? "Tracked revisions present" : "Clean (0 revisions)");

            var boundaryNames = outcome.Inventory.UnsupportedBoundaries
                .Select(u => u.Kind.ToString())
                .Distinct(StringComparer.Ordinal)
                .ToList();
            item.UnsupportedBoundariesSummary = boundaryNames.Count > 0
                ? string.Join(", ", boundaryNames)
                : "None";

            if (boundaryNames.Count > 0)
            {
                Warnings.Add($"[{item.RoleName}] Unsupported OOXML boundaries detected: {item.UnsupportedBoundariesSummary}");
            }

            item.ErrorDetail = string.Empty;
            item.StatusBadge = outcome.Projection.HasBlockingRevisions ? "Blocked" : "Ready";
        }

        ProjectCreationResult batchCheck = _services.ProjectCreator.ValidateBatchOnly(new CreateProjectRequest(
            WorkspacePath: WorkspacePath,
            ProjectName: BatchName,
            Documents: docInputs,
            Policy: OfflinePolicy.DefaultOffline(),
            Locale: "zh-TW->en-US",
            ValidateBatchRoles: true));

        if (!batchCheck.Succeeded)
        {
            IsBlocked = true;
            OverallStatus = "BLOCKED";
            var reasons = batchCheck.BlockReasons.Select(r => r.ToString()).ToList();
            var details = perDocFailures.Concat(batchCheck.Errors).Distinct().ToList();
            BlockingBannerMessage = $"BLOCKED ({string.Join(", ", reasons)}): {string.Join(" | ", details)}";
            return;
        }

        IsBlocked = false;
        BlockingBannerMessage = string.Empty;
        OverallStatus = "READY";
    }

    public void ExecuteImport()
    {
        ExecutePreflight();
        if (IsBlocked)
        {
            return;
        }

        var docInputs = RolePreflights
            .Where(r => r.IsPresent && !string.IsNullOrWhiteSpace(r.FilePath))
            .Select(r => new DocumentInput(r.RoleName, r.FilePath))
            .ToArray();

        ProjectCreationResult creation = _services.ProjectCreator.Execute(new CreateProjectRequest(
            WorkspacePath: WorkspacePath,
            ProjectName: BatchName,
            Documents: docInputs,
            Policy: OfflinePolicy.DefaultOffline(),
            Locale: "zh-TW->en-US",
            ValidateBatchRoles: true));

        if (!creation.Succeeded)
        {
            IsBlocked = true;
            BatchInitialized = false;
            OverallStatus = "BLOCKED";
            string reasons = string.Join(", ", creation.BlockReasons);
            BlockingBannerMessage = $"BLOCKED ({reasons}): {string.Join(" | ", creation.Errors)}";
            return;
        }

        IsBlocked = false;
        BatchInitialized = true;
        OverallStatus = "IMPORTED";
        ManifestPath = creation.ManifestPath ?? string.Empty;
        DatabasePath = creation.DatabasePath ?? string.Empty;
    }

    public void ExportPreflightJson(string outputJsonPath)
    {
        var payload = new
        {
            batchName = BatchName,
            workspacePath = WorkspacePath,
            yearMapping = YearMappingText,
            excludeSections = ExcludeSectionsText,
            outputMode = SelectedOutputMode.ToString(),
            overallStatus = OverallStatus,
            isBlocked = IsBlocked,
            blockingBannerMessage = BlockingBannerMessage,
            batchInitialized = BatchInitialized,
            manifestPath = ManifestPath,
            databasePath = DatabasePath,
            hostEnvironmentSummary = HostEnvironmentSummary,
            warnings = Warnings.ToArray(),
            roles = RolePreflights.Select(r => new
            {
                roleName = r.RoleName,
                isOptional = r.IsOptional,
                isPresent = r.IsPresent,
                fileName = r.FileName,
                byteSize = r.ByteSize,
                sha256 = r.Sha256,
                statusBadge = r.StatusBadge,
                hasRevisions = r.HasRevisions,
                hasBlockingRevisions = r.HasBlockingRevisions,
                revisionSummary = r.RevisionSummary,
                unsupportedBoundaries = r.UnsupportedBoundariesSummary,
                errorDetail = r.ErrorDetail
            }).ToArray()
        };

        string fullOut = Path.GetFullPath(outputJsonPath);
        string? dir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        File.WriteAllText(fullOut, JsonSerializer.Serialize(payload, JsonOpts));
    }
}
