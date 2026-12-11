using System.IO;
using System.Threading;
using System.Windows;
using DeltaCAT.Desktop.Services;
using DeltaCAT.Desktop.ViewModels;
using DeltaCAT.Desktop.Views;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Desktop.Tests;

public sealed class QaDeliveryViewModelTests : IDisposable
{
    private readonly string _rootDir;
    private readonly Sha256FileHasher _hasher = new();

    public QaDeliveryViewModelTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"deltacat-t17-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_rootDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    [Fact]
    public void QaDeliveryViewModel_BlocksUntilResolved_PublishesBundle_LinksWordTrace_AndPersistsSqlite()
    {
        string p009Dir = Path.Combine(_rootDir, "p009");
        var hashes = SyntheticFixtureGenerator.GenerateP009Fixtures(p009Dir);
        string wsDir = Path.Combine(_rootDir, "ws");
        string bundleDir = Path.Combine(_rootDir, "bundle");

        DesktopServices services = DesktopServiceFactory.CreateImportOrchestrator();
        var vm = new QaDeliveryViewModel(services);
        vm.LoadDemoScenario(p009Dir, wsDir);

        Assert.NotNull(vm.CurrentQaReport);
        Assert.True(vm.IsPublishBlocked);
        Assert.False(vm.CurrentQaReport!.CanPublishFormalDelivery);
        Assert.True(vm.AllFindings.Count > 0);

        // Attempting formal bundle publish before resolving blockers must fail closed.
        var blockedRes = vm.PublishDeliveryBundle(bundleDir);
        Assert.False(blockedRes.Succeeded);
        Assert.Contains(BlockReason.UnresolvedQaBlockers, blockedRes.BlockReasons);
        Assert.False(Directory.Exists(bundleDir));

        // Resolve all blockers and verify formal publish succeeds.
        int resolvedCount = vm.ResolveAllBlockers("Verified in QA dashboard", "ui-tester");
        Assert.True(resolvedCount >= 1);
        Assert.False(vm.IsPublishBlocked);
        Assert.True(vm.CurrentQaReport.CanPublishFormalDelivery);

        var pubRes = vm.PublishDeliveryBundle(bundleDir);
        Assert.True(pubRes.Succeeded, string.Join("; ", pubRes.Errors));
        Assert.True(vm.IsPublished);
        Assert.NotNull(vm.CurrentManifest);
        Assert.Equal(5, vm.BundleArtifacts.Count);

        // Link Word check JSON trace and verify manifest + SQLite persistence.
        string wordCheckJson = Path.Combine(_rootDir, "word-check.json");
        File.WriteAllText(wordCheckJson, """
            {
              "wordVersion": "16.0",
              "wordBuild": "16.0.20625",
              "openedWithoutRepair": true,
              "trackRevisionsEnabled": true,
              "revisionCount": 12,
              "acceptAllVerified": true,
              "rejectAllVerified": true,
              "acceptOutcomeSummary": "All 2026 values verified",
              "rejectOutcomeSummary": "All 2025 baseline values restored",
              "beforeWinwordPids": [28180],
              "afterWinwordPids": [28180],
              "newLingeringWinwordPids": []
            }
            """);

        var traceRes = vm.AttachWordCheckJson(wordCheckJson, "ui-tester");
        Assert.True(traceRes.Succeeded, traceRes.Message);
        Assert.NotNull(vm.CurrentWordTrace);
        Assert.Equal(6, vm.BundleArtifacts.Count);

        Guid projectId = vm.CurrentManifest!.ProjectId;
        var snapshots = services.ProjectRepository.GetDeliverySnapshots(projectId);
        Assert.Equal(2, snapshots.Count);
        Assert.Null(snapshots[0].WordTraceId);
        Assert.Equal(vm.CurrentWordTrace!.TraceId, snapshots[1].WordTraceId);
        Assert.Single(services.ProjectRepository.GetWordVerificationTraces(projectId));

        string auditJson = Path.Combine(_rootDir, "t17-audit.json");
        vm.ExportDashboardAuditJson(auditJson);
        Assert.True(File.Exists(auditJson));
        Assert.Equal(hashes["old_en.docx"], _hasher.ComputeSha256(Path.Combine(p009Dir, "old_en.docx")));
    }

    [Fact]
    public void StaQaDeliveryView_And_MainWindow_RenderCleanScreenshots()
    {
        string p009Dir = Path.Combine(_rootDir, "p009-ui");
        SyntheticFixtureGenerator.GenerateP009Fixtures(p009Dir);
        string wsDir = Path.Combine(_rootDir, "ws-ui");
        string bundleDir = Path.Combine(_rootDir, "bundle-ui");
        string viewPng = Path.Combine(_rootDir, "t17-view.png");
        string mainPng = Path.Combine(_rootDir, "t17-main.png");
        Exception? staEx = null;

        var thread = new Thread(() =>
        {
            try
            {
                var shell = new MainShellViewModel(DesktopServiceFactory.CreateImportOrchestrator());
                var window = new MainWindow(shell);
                shell.LoadDeliveryDemo(p009Dir, wsDir);
                Assert.True(shell.IsDeliveryActive);

                shell.QaDeliveryViewModel.ResolveAllBlockers("Verified in STA test", "sta-tester");
                var pub = shell.QaDeliveryViewModel.PublishDeliveryBundle(bundleDir);
                Assert.True(pub.Succeeded);

                WindowScreenshotService.CaptureToPng(window, mainPng, 1480, 900);
                window.Close();

                var standalone = new Window
                {
                    Title = "DeltaCAT — QA & Transactional Delivery",
                    Content = new QaDeliveryView { DataContext = shell.QaDeliveryViewModel },
                    Width = 1480,
                    Height = 900
                };
                WindowScreenshotService.CaptureToPng(standalone, viewPng, 1480, 900);
                standalone.Close();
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
        Assert.True(File.Exists(mainPng));
        Assert.True(new FileInfo(mainPng).Length > 10_000);
        Assert.True(File.Exists(viewPng));
        Assert.True(new FileInfo(viewPng).Length > 10_000);
    }
}
