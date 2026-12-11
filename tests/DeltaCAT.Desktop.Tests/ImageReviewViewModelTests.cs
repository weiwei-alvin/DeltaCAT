using System.IO;
using System.Threading;
using System.Windows;
using DeltaCAT.Application;
using DeltaCAT.Desktop.Services;
using DeltaCAT.Desktop.ViewModels;
using DeltaCAT.Desktop.Views;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DeltaCAT.Desktop.Tests;

public sealed class ImageReviewViewModelTests : IDisposable
{
    private readonly string _rootDir;
    private readonly Sha256FileHasher _hasher = new();
    private readonly DocxSafetyInspector _safety = new();

    public ImageReviewViewModelTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"deltacat-t16-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_rootDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    private ImageReviewViewModel CreateViewModel()
    {
        var reader = new OpenXmlImageInventoryReader(_safety, _hasher);
        var apply = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlRedlinePatcher(_safety, _hasher));
        var useCase = new ImageReviewAndReplaceUseCase(_hasher, reader, apply);
        return new ImageReviewViewModel(useCase, _hasher);
    }

    [Fact]
    public void ImageReviewViewModel_ShowsGraphAndPreviews_BlocksUnsupported_AndReplacesConfirmedOnly()
    {
        string s07Dir = Path.Combine(_rootDir, "s07");
        var hashes = SyntheticFixtureGenerator.GenerateS07Fixtures(s07Dir);

        ImageReviewViewModel vm = CreateViewModel();
        vm.LoadDemoScenario(s07Dir);

        Assert.Equal(5, vm.ImageItems.Count);
        Assert.Equal(2, vm.RelationshipGraphNodes.Count);

        ImageReviewItemViewModel logo1 = Assert.Single(vm.ImageItems, i => i.DocPrId == 1);
        ImageReviewItemViewModel logo2 = Assert.Single(vm.ImageItems, i => i.DocPrId == 2);
        ImageReviewItemViewModel floating = Assert.Single(vm.ImageItems, i => i.DocPrId == 4);
        ImageReviewItemViewModel tracked = Assert.Single(vm.ImageItems, i => i.DocPrId == 5);

        // LoadDemoScenario stages blue PNG on first supported item (Logo1) without confirming it.
        Assert.Equal(ImageReviewDisposition.ReplacementStaged, logo1.Disposition);
        Assert.True(logo1.IsSharedResource);
        Assert.NotNull(logo1.BeforeThumbnail);
        Assert.NotNull(logo1.AfterThumbnail);
        Assert.Contains("Logo2", logo1.SharedSiblingsDisplay, StringComparison.Ordinal);

        // Unsupported items must block confirmation & staging.
        vm.SelectedItem = floating;
        Assert.True(floating.IsBlocked);
        Assert.False(vm.ConfirmSelectedCommand.CanExecute(null));
        Assert.False(vm.StageReplacementImage(Path.Combine(s07Dir, "replacement-blue.png")));

        vm.SelectedItem = tracked;
        Assert.True(tracked.IsBlocked);
        Assert.False(vm.ConfirmSelectedCommand.CanExecute(null));

        // Confirm ONLY Logo1 and apply.
        vm.SelectedItem = logo1;
        Assert.True(vm.ConfirmSelectedCommand.CanExecute(null));
        vm.ConfirmSelectedCommand.Execute(null);
        Assert.Equal(ImageReviewDisposition.Confirmed, logo1.Disposition);

        string outDocx = Path.Combine(_rootDir, "s07-vm-replaced.docx");
        ImageReplaceExecutionResult res = vm.ApplyConfirmedReplacements(outDocx);
        Assert.True(res.PatchResult.Succeeded);
        Assert.True(File.Exists(outDocx));
        Assert.Equal(1, res.PatchResult.ReplacedImageCount);
        Assert.Equal(ImageReviewDisposition.Applied, logo1.Disposition);
        Assert.Equal(ImageReviewDisposition.Pending, logo2.Disposition);
        Assert.Equal(3, vm.RelationshipGraphNodes.Count);

        string auditJson = Path.Combine(_rootDir, "t16-audit.json");
        vm.ExportAuditJson(auditJson);
        Assert.True(File.Exists(auditJson));

        Assert.Equal(hashes["old_en.docx"], _hasher.ComputeSha256(Path.Combine(s07Dir, "old_en.docx")));
    }

    [Fact]
    public void StaImageReviewView_RendersCleanScreenshot()
    {
        string s07Dir = Path.Combine(_rootDir, "s07-ui");
        SyntheticFixtureGenerator.GenerateS07Fixtures(s07Dir);
        string pngPath = Path.Combine(_rootDir, "t16-image-review.png");
        Exception? staEx = null;

        var thread = new Thread(() =>
        {
            try
            {
                ImageReviewViewModel vm = CreateViewModel();
                vm.LoadDemoScenario(s07Dir);

                var view = new ImageReviewView { DataContext = vm };
                var window = new Window
                {
                    Title = "DeltaCAT — Image Review & Safe Replacement",
                    Content = view,
                    Width = 1480,
                    Height = 900
                };
                WindowScreenshotService.CaptureToPng(window, pngPath, 1480, 900);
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

    [Fact]
    public void StaMainWindow_ImageReviewTab_RendersCleanScreenshot()
    {
        string s07Dir = Path.Combine(_rootDir, "s07-main");
        SyntheticFixtureGenerator.GenerateS07Fixtures(s07Dir);
        string pngPath = Path.Combine(_rootDir, "t16-main-image-review.png");
        Exception? staEx = null;

        var thread = new Thread(() =>
        {
            try
            {
                var shell = new MainShellViewModel(DesktopServiceFactory.CreateImportOrchestrator());
                var window = new MainWindow(shell);
                shell.LoadImageDemo(s07Dir);
                Assert.True(shell.IsImageActive);
                WindowScreenshotService.CaptureToPng(window, pngPath, 1480, 900);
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
