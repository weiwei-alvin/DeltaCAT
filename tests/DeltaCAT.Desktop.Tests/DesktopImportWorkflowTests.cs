using System.IO;
using System.Threading;
using DeltaCAT.Desktop.Services;
using DeltaCAT.Desktop.ViewModels;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Desktop.Tests;

public sealed class DesktopImportWorkflowTests : IDisposable
{
    private readonly string _rootDir;
    private readonly Sha256FileHasher _hasher = new();

    public DesktopImportWorkflowTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"deltacat-t11-tdd-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_rootDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    private static MainImportViewModel BuildViewModel() => new(DesktopServiceFactory.CreateImportOrchestrator());

    [Fact]
    public void ValidFourDocImport_PopulatesPreflightHashesRevisionStatus_AndInitializesReadOnly()
    {
        string s09Dir = Path.Combine(_rootDir, "s09");
        var hashes = SyntheticFixtureGenerator.GenerateS09Fixtures(s09Dir);
        string workspaceDir = Path.Combine(_rootDir, "ws-valid");

        MainImportViewModel vm = BuildViewModel();
        Assert.Equal("113=2024, 114=2025, 115=2026", vm.YearMappingText);
        Assert.Contains("壹、致股東會報告書", vm.ExcludeSectionsText, StringComparison.Ordinal);

        vm.BatchName = "2026-Annual-Report-T11";
        vm.WorkspacePath = workspaceDir;
        vm.SelectedOutputMode = OutputMode.TrackRevisions;
        vm.OldZhPath = Path.Combine(s09Dir, "old_zh.docx");
        vm.NewZhPath = Path.Combine(s09Dir, "new_zh.docx");
        vm.OldEnPath = Path.Combine(s09Dir, "old_en.docx");
        vm.ComparisonPath = Path.Combine(s09Dir, "comparison-matching.docx");

        vm.RunPreflightCommand.Execute(null);
        Assert.False(vm.IsBlocked);
        Assert.Equal("READY", vm.OverallStatus);
        Assert.Equal(4, vm.RolePreflights.Count(r => r.IsPresent));
        Assert.All(vm.RolePreflights.Where(r => r.IsPresent), r =>
        {
            Assert.Equal("Ready", r.StatusBadge);
            Assert.True(r.ByteSize > 0);
            Assert.Equal(64, r.Sha256.Length);
        });
        Assert.Contains(vm.RolePreflights, r => r.RoleName == "comparison" && r.HasRevisions);

        vm.ImportBatchCommand.Execute(null);
        Assert.True(vm.BatchInitialized);
        Assert.False(vm.IsBlocked);
        Assert.Equal("IMPORTED", vm.OverallStatus);
        Assert.True(File.Exists(vm.ManifestPath));
        Assert.True(File.Exists(vm.DatabasePath));

        foreach (var kv in hashes)
        {
            Assert.Equal(kv.Value, _hasher.ComputeSha256(Path.Combine(s09Dir, kv.Key)));
        }
    }

    [Fact]
    public void ThreeDocWithoutOldZh_SetsLoweredAlignmentConfidenceWarning_AndPermitsImport()
    {
        string s09Dir = Path.Combine(_rootDir, "s09-3doc");
        SyntheticFixtureGenerator.GenerateS09Fixtures(s09Dir);
        string workspaceDir = Path.Combine(_rootDir, "ws-3doc");

        MainImportViewModel vm = BuildViewModel();
        vm.BatchName = "2026-3Doc-Batch";
        vm.WorkspacePath = workspaceDir;
        vm.OldZhPath = string.Empty;
        vm.NewZhPath = Path.Combine(s09Dir, "new_zh.docx");
        vm.OldEnPath = Path.Combine(s09Dir, "old_en.docx");
        vm.ComparisonPath = Path.Combine(s09Dir, "comparison-matching.docx");

        vm.RunPreflightCommand.Execute(null);
        Assert.False(vm.IsBlocked);
        Assert.Contains(vm.Warnings, w => w.Contains("LoweredAlignmentConfidence", StringComparison.OrdinalIgnoreCase));

        vm.ImportBatchCommand.Execute(null);
        Assert.True(vm.BatchInitialized);
        Assert.False(vm.IsBlocked);
    }

    [Fact]
    public void UnsupportedOoxmlBoundaries_HeaderFooterTextBoxFloatingField_AreSurfacedInPreflight()
    {
        string s08Dir = Path.Combine(_rootDir, "s08");
        SyntheticFixtureGenerator.GenerateS08Fixtures(s08Dir);

        MainImportViewModel vm = BuildViewModel();
        vm.WorkspacePath = Path.Combine(_rootDir, "ws-s08");
        vm.OldEnPath = Path.Combine(s08Dir, "stories-and-protected.docx");
        vm.NewZhPath = Path.Combine(s08Dir, "stories-and-protected.docx");

        vm.RunPreflightCommand.Execute(null);
        RolePreflightItemViewModel oldEn = Assert.Single(vm.RolePreflights, r => r.RoleName == "old_en");
        Assert.Contains("Header", oldEn.UnsupportedBoundariesSummary, StringComparison.Ordinal);
        Assert.Contains("Footer", oldEn.UnsupportedBoundariesSummary, StringComparison.Ordinal);
        Assert.Contains("TextBox", oldEn.UnsupportedBoundariesSummary, StringComparison.Ordinal);
        Assert.Contains("FloatingObject", oldEn.UnsupportedBoundariesSummary, StringComparison.Ordinal);
        Assert.Contains("Field", oldEn.UnsupportedBoundariesSummary, StringComparison.Ordinal);
    }

    [Fact]
    public void CorruptOrContradictoryComparison_ShowsBlockedBanner_RefusesImport_AndPreservesHashes()
    {
        string s09Dir = Path.Combine(_rootDir, "s09-bad");
        string s10Dir = Path.Combine(_rootDir, "s10-bad");
        var s09Hashes = SyntheticFixtureGenerator.GenerateS09Fixtures(s09Dir);
        var s10Hashes = SyntheticFixtureGenerator.GenerateS10Fixtures(s10Dir);

        // Case 1: Contradictory comparison
        string wsContradictory = Path.Combine(_rootDir, "ws-contradictory");
        MainImportViewModel vm1 = BuildViewModel();
        vm1.BatchName = "Bad-Comparison";
        vm1.WorkspacePath = wsContradictory;
        vm1.OldZhPath = Path.Combine(s09Dir, "old_zh.docx");
        vm1.NewZhPath = Path.Combine(s09Dir, "new_zh.docx");
        vm1.OldEnPath = Path.Combine(s09Dir, "old_en.docx");
        vm1.ComparisonPath = Path.Combine(s09Dir, "comparison-contradictory.docx");

        vm1.ImportBatchCommand.Execute(null);
        Assert.False(vm1.BatchInitialized);
        Assert.True(vm1.IsBlocked);
        Assert.Equal("BLOCKED", vm1.OverallStatus);
        Assert.Contains("ContradictoryComparison", vm1.BlockingBannerMessage, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(wsContradictory, "project.manifest.json")));

        // Case 2: Corrupt DOCX
        string wsCorrupt = Path.Combine(_rootDir, "ws-corrupt");
        MainImportViewModel vm2 = BuildViewModel();
        vm2.BatchName = "Corrupt-Doc";
        vm2.WorkspacePath = wsCorrupt;
        vm2.OldEnPath = Path.Combine(s10Dir, "corrupt.docx");
        vm2.NewZhPath = Path.Combine(s09Dir, "new_zh.docx");

        vm2.ImportBatchCommand.Execute(null);
        Assert.False(vm2.BatchInitialized);
        Assert.True(vm2.IsBlocked);
        Assert.Equal("BLOCKED", vm2.OverallStatus);
        Assert.Contains("InvalidZip", vm2.BlockingBannerMessage, StringComparison.Ordinal);

        Assert.Equal(s10Hashes["corrupt.docx"], _hasher.ComputeSha256(Path.Combine(s10Dir, "corrupt.docx")));
        Assert.Equal(s09Hashes["comparison-contradictory.docx"], _hasher.ComputeSha256(Path.Combine(s09Dir, "comparison-contradictory.docx")));
    }

    [Fact]
    public void StaMainWindow_KeyboardBindingsAndOffscreenScreenshotCapture_WorkForValidAndBlocked()
    {
        string s09Dir = Path.Combine(_rootDir, "s09-ui");
        SyntheticFixtureGenerator.GenerateS09Fixtures(s09Dir);

        string validPng = Path.Combine(_rootDir, "valid.png");
        string blockedPng = Path.Combine(_rootDir, "blocked.png");

        Exception? staEx = null;
        int bindingCount = 0;

        var thread = new Thread(() =>
        {
            try
            {
                var window = new MainWindow(BuildViewModel());
                bindingCount = window.InputBindings.Count;
                window.ViewModel.LoadDemoScenario(s09Dir, blockedScenario: false, Path.Combine(_rootDir, "ws-ui-ok"));
                WindowScreenshotService.CaptureToPng(window, validPng);

                window.ViewModel.LoadDemoScenario(s09Dir, blockedScenario: true, Path.Combine(_rootDir, "ws-ui-bad"));
                WindowScreenshotService.CaptureToPng(window, blockedPng);
                window.Close();
            }
            catch (Exception ex)
            {
                staEx = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(staEx);
        Assert.True(bindingCount >= 2);
        Assert.True(File.Exists(validPng));
        Assert.True(File.Exists(blockedPng));

        byte[] png1 = File.ReadAllBytes(validPng);
        byte[] png2 = File.ReadAllBytes(blockedPng);
        Assert.True(png1.Length > 5_000);
        Assert.True(png2.Length > 5_000);
        // Verify PNG magic signature.
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png1[..4]);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png2[..4]);
    }
}
