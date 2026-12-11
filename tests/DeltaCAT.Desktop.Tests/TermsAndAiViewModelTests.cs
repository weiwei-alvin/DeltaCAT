using System.IO;
using System.Threading;
using DeltaCAT.Desktop.Services;
using DeltaCAT.Desktop.ViewModels;
using DeltaCAT.Domain;

namespace DeltaCAT.Desktop.Tests;

public sealed class TermsAndAiViewModelTests : IDisposable
{
    private readonly string _rootDir;

    public TermsAndAiViewModelTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"deltacat-t13-ui-{Guid.NewGuid():N}");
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
    public void TermsViewModel_BlocksAiUntilExplicitConsent_SupportsDecisions_AndExportsCsv()
    {
        var vm = new TermsAndAiViewModel(DesktopServiceFactory.CreateImportOrchestrator());
        vm.LoadDemoTerms();

        Assert.True(vm.AllTerms.Count >= 4);
        Assert.Contains(vm.AllTerms, t => t.Status == TermStatus.ExistingConfirmed);
        Assert.Contains(vm.AllTerms, t => t.Status == TermStatus.ConflictNeedsTranslator && t.ReferenceSource!.Contains("G0400022", StringComparison.Ordinal));
        Assert.False(vm.IsAiConsented);
        Assert.Equal("OFFLINE • AI OFF", vm.AiStatusBadge);

        // Unconsented AI request MUST be blocked.
        vm.SelectedTerm = vm.AllTerms.First(t => t.Status == TermStatus.ConflictNeedsTranslator);
        vm.RequestAiSuggestionCommand.Execute(null);
        Assert.False(vm.LatestSuggestionAcceptedOrAvailable);
        Assert.Contains("OfflinePolicyBlocked", vm.AiFeedback, StringComparison.Ordinal);

        // Grant consent -> suggestion returned, NEVER written to DOCX; accept/edit/reject works.
        vm.GrantAiConsentCommand.Execute(null);
        Assert.True(vm.IsAiConsented);
        Assert.Contains("SUGGESTION ONLY", vm.AiStatusBadge, StringComparison.Ordinal);

        vm.RequestAiSuggestionCommand.Execute(null);
        Assert.True(vm.LatestSuggestionAcceptedOrAvailable);
        Assert.NotNull(vm.CurrentSuggestion);
        Assert.False(vm.CurrentSuggestion!.WrittenToDocument);

        vm.AcceptAiSuggestionCommand.Execute(null);
        Assert.Equal(AiSuggestionDecision.Accepted, vm.CurrentSuggestion.Decision);
        Assert.False(vm.CurrentSuggestion.WrittenToDocument);

        string csvPath = Path.Combine(_rootDir, "Pending-Terms.csv");
        vm.ExportPendingTermsCsv(csvPath);
        Assert.True(File.Exists(csvPath));
        byte[] bytes = File.ReadAllBytes(csvPath);
        Assert.Equal(0xEF, bytes[0]);
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);
    }

    [Fact]
    public void StaMainWindow_TermsAndAiView_RendersCleanScreenshot()
    {
        string pngPath = Path.Combine(_rootDir, "t13-terms-ai.png");
        Exception? staEx = null;

        var thread = new Thread(() =>
        {
            try
            {
                var shell = new MainShellViewModel(DesktopServiceFactory.CreateImportOrchestrator());
                var window = new MainWindow(shell);
                shell.LoadTermsDemo();
                WindowScreenshotService.CaptureToPng(window, pngPath, 1440, 880);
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
        Assert.True(File.Exists(pngPath));
        Assert.True(new FileInfo(pngPath).Length > 10_000);
    }
}
