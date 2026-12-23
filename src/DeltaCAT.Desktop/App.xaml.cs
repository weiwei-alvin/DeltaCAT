using System.IO;
using System.Windows;
using DeltaCAT.Desktop.Services;
using DeltaCAT.Desktop.ViewModels;
using DeltaCAT.Domain;

namespace DeltaCAT.Desktop;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string? captureScreenshot = null;
        string? demoFixture = null;
        string view = "import";
        string scenario = "valid";
        string? preflightOut = null;
        string? workbenchOut = null;
        string? termsOut = null;
        string? csvOut = null;
        string? aiAuditOut = null;
        string? reviewOut = null;
        string? redlineOut = null;
        string? trackedOut = null;
        string? bundleOut = null;
        string? wordTrace = null;
        string? ledgerOut = null;
        string? workspaceDir = null;
        int width = 1280;
        int height = 840;

        string[] args = e.Args;
        for (int i = 0; i < args.Length; i++)
        {
            if (i + 1 >= args.Length)
            {
                break;
            }

            switch (args[i].ToLowerInvariant())
            {
                case "--capture-screenshot": captureScreenshot = args[++i]; break;
                case "--demo-fixture": demoFixture = args[++i]; break;
                case "--view": view = args[++i]; break;
                case "--scenario": scenario = args[++i]; break;
                case "--preflight-out": preflightOut = args[++i]; break;
                case "--workbench-out": workbenchOut = args[++i]; break;
                case "--terms-out": termsOut = args[++i]; break;
                case "--csv-out": csvOut = args[++i]; break;
                case "--ai-audit-out": aiAuditOut = args[++i]; break;
                case "--review-out": reviewOut = args[++i]; break;
                case "--redline-out": redlineOut = args[++i]; break;
                case "--tracked-out": trackedOut = args[++i]; break;
                case "--bundle-out": bundleOut = args[++i]; break;
                case "--word-trace": wordTrace = args[++i]; break;
                case "--ledger-out": ledgerOut = args[++i]; break;
                case "--workspace": workspaceDir = args[++i]; break;
                case "--width":
                    if (int.TryParse(args[++i], out int w) && w >= 640) width = w;
                    break;
                case "--height":
                    if (int.TryParse(args[++i], out int h) && h >= 480) height = h;
                    break;
            }
        }

        DesktopServices services = DesktopServiceFactory.CreateImportOrchestrator();
        var shellVm = new MainShellViewModel(services);
        var window = new MainWindow(shellVm);

        if (!string.IsNullOrWhiteSpace(captureScreenshot))
        {
            try
            {
                if (string.Equals(view, "pricing", StringComparison.OrdinalIgnoreCase))
                {
                    string s08Dir = demoFixture ?? Path.Combine(AppContext.BaseDirectory, "tests", "fixtures", "synthetic", "s08-align");
                    string ws = workspaceDir ?? Path.Combine(Path.GetTempPath(), $"deltacat-pricing-smoke-{Guid.NewGuid():N}");
                    shellVm.LoadBatchPricingDemo(s08Dir, ws);
                    shellVm.BatchReusePricingViewModel.ExportLedgerAndAuditJson(ledgerOut, reviewOut);
                }
                else if (string.Equals(view, "delivery", StringComparison.OrdinalIgnoreCase))
                {
                    string p009Dir = demoFixture ?? Path.Combine(AppContext.BaseDirectory, "tests", "fixtures", "synthetic", "p0-009");
                    string ws = workspaceDir ?? Path.Combine(Path.GetTempPath(), $"deltacat-delivery-smoke-{Guid.NewGuid():N}");
                    shellVm.LoadDeliveryDemo(p009Dir, ws);
                    QaDeliveryViewModel dv = shellVm.QaDeliveryViewModel;

                    dv.ResolveAllBlockers("Verified in desktop QA & Windows Word layout inspection.", "DeltaCAT-Desktop");

                    if (!string.IsNullOrWhiteSpace(bundleOut) &&
                        !string.IsNullOrWhiteSpace(wordTrace) &&
                        File.Exists(Path.Combine(Path.GetFullPath(bundleOut), "delivery-manifest.json")))
                    {
                        var traceRes = dv.AttachWordCheckJsonToExistingBundle(bundleOut, wordTrace, "DeltaCAT-Desktop");
                        if (!traceRes.Succeeded)
                        {
                            throw new InvalidOperationException($"Word trace attachment failed: {traceRes.Message}");
                        }
                    }
                    else
                    {
                        if (!string.IsNullOrWhiteSpace(bundleOut))
                        {
                            var pubRes = dv.PublishDeliveryBundle(bundleOut);
                            if (!pubRes.Succeeded)
                            {
                                throw new InvalidOperationException($"Delivery bundle publish failed: {string.Join("; ", pubRes.Errors)}");
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(wordTrace))
                        {
                            var traceRes = dv.AttachWordCheckJson(wordTrace, "DeltaCAT-Desktop");
                            if (!traceRes.Succeeded)
                            {
                                throw new InvalidOperationException($"Word trace attachment failed: {traceRes.Message}");
                            }
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(reviewOut))
                    {
                        dv.ExportDashboardAuditJson(reviewOut);
                    }
                }
                else if (string.Equals(view, "image", StringComparison.OrdinalIgnoreCase))
                {
                    string s07Dir = demoFixture ?? Path.Combine(AppContext.BaseDirectory, "tests", "fixtures", "synthetic", "s07");
                    shellVm.LoadImageDemo(s07Dir);
                    ImageReviewViewModel iv = shellVm.ImageReviewViewModel;

                    ImageReviewItemViewModel? logo1 = iv.ImageItems.FirstOrDefault(i => i.IsSupported && i.DocPrId == 1)
                        ?? iv.ImageItems.FirstOrDefault(i => i.IsSupported);
                    if (logo1 is not null)
                    {
                        iv.SelectedItem = logo1;
                        if (!iv.ConfirmSelectedCommand.CanExecute(null))
                        {
                            throw new InvalidOperationException("Expected staged replacement image on Logo1 before confirmation.");
                        }
                        iv.ConfirmSelectedCommand.Execute(null);
                    }

                    if (!string.IsNullOrWhiteSpace(redlineOut))
                    {
                        var imgRes = iv.ApplyConfirmedReplacements(redlineOut);
                        if (!imgRes.PatchResult.Succeeded)
                        {
                            throw new InvalidOperationException($"Image copy-on-write replacement failed: {string.Join("; ", imgRes.PatchResult.Errors)}");
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(reviewOut))
                    {
                        iv.ExportAuditJson(reviewOut);
                    }
                }
                else if (string.Equals(view, "numeric", StringComparison.OrdinalIgnoreCase))
                {
                    string nDir = demoFixture ?? Path.Combine(AppContext.BaseDirectory, "tests", "fixtures", "synthetic", "n01-n12");
                    string ws = workspaceDir ?? Path.Combine(Path.GetTempPath(), $"deltacat-numeric-smoke-{Guid.NewGuid():N}");
                    NumericTableReviewViewModel nv = shellVm.NumericViewModel;

                    // Exercise s06 natural-language merged cell + nested/irregular blocking if sibling s06 exists.
                    string? s06Candidate = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(nDir)) ?? string.Empty, "s06");
                    if (Directory.Exists(s06Candidate))
                    {
                        string s06OldEn = Path.Combine(s06Candidate, "old_en.docx");
                        if (File.Exists(s06OldEn))
                        {
                            var s06Session = services.NumericTableReviewUseCase.LoadReviewSession(new DeltaCAT.Application.LoadNumericTableReviewRequest(
                                Guid.NewGuid(),
                                "s06",
                                s06OldEn,
                                s06OldEn,
                                s06OldEn,
                                NumericTableReviewViewModel.DefaultApprovedPolicy(),
                                [
                                    new DeltaCAT.Application.NaturalLanguageCellSeed("/w:document/w:body/w:tbl[2]", 0, 1, "巢狀", "Blocked nested"),
                                    new DeltaCAT.Application.NaturalLanguageCellSeed("/w:document/w:body/w:tbl[3]", 0, 1, "不規則", "Blocked irregular")
                                ]));
                            if (s06Session.Items.Any(i => i.Kind == NumericReviewItemKind.TableNaturalLanguage && !i.IsBlocked))
                            {
                                var nlItem = s06Session.Items.First(i => i.Kind == NumericReviewItemKind.TableNaturalLanguage && !i.IsBlocked);
                                var confirmed = services.NumericTableReviewUseCase.ConfirmItem(
                                    s06Session, nlItem.Id, "Updated merged cell text", "DeltaCAT-Desktop", explicitConfirmation: true);
                                if (!confirmed.Succeeded)
                                {
                                    throw new InvalidOperationException($"S06 natural-language cell confirmation failed: {confirmed.Message}");
                                }
                            }
                        }
                    }

                    // Load n02 for primary table/numeric Redline + Tracked outputs + independent NIE QA + zero table-numeric TM check.
                    shellVm.LoadNumericDemo(nDir, ws, "n02");
                    nv.ApproveAllExactCommand.Execute(null);

                    if (!string.IsNullOrWhiteSpace(trackedOut))
                    {
                        var trkRes = nv.ApplyDraft(OutputMode.TrackRevisions, trackedOut, routeVerifiedProseToTm: true);
                        if (!trkRes.Succeeded)
                        {
                            throw new InvalidOperationException($"Numeric tracked export failed: {trkRes.Message}");
                        }
                        // Reload & re-approve so Redline export and screenshot both show full Applied + QA PASS state.
                        shellVm.LoadNumericDemo(nDir, Path.Combine(ws, "redline-pass"), "n02");
                        nv.ApproveAllExactCommand.Execute(null);
                    }

                    if (!string.IsNullOrWhiteSpace(redlineOut))
                    {
                        var redRes = nv.ApplyDraft(OutputMode.Redline, redlineOut, routeVerifiedProseToTm: true);
                        if (!redRes.Succeeded)
                        {
                            throw new InvalidOperationException($"Numeric redline export failed: {redRes.Message}");
                        }
                    }

                    if (nv.LastQaReport is { Succeeded: false } or { ZeroTableNumericTmPollutionVerified: false })
                    {
                        throw new InvalidOperationException("Numeric post-update NIE QA or zero table-numeric TM pollution check failed.");
                    }

                    nv.SelectedItem = nv.ReviewItems.FirstOrDefault(r => r.SuggestedTargetText == "56,000") ?? nv.ReviewItems.FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(reviewOut))
                    {
                        nv.ExportAuditJson(reviewOut);
                    }
                }
                else if (string.Equals(view, "review", StringComparison.OrdinalIgnoreCase))
                {
                    string s05Path = demoFixture ?? Path.Combine(AppContext.BaseDirectory, "tests", "fixtures", "synthetic", "s05");
                    string ws = workspaceDir ?? Path.Combine(Path.GetTempPath(), $"deltacat-review-smoke-{Guid.NewGuid():N}");
                    shellVm.LoadReviewDemo(s05Path, ws);
                    ReviewAndApplyViewModel rv = shellVm.ReviewViewModel;

                    // Exercise reopen + void patch on low-confidence item, then approve the 3 clean items & apply drafts.
                    ReviewItemViewModel lowItem = rv.ReviewItems.First(r => r.IsLowConfidence);
                    rv.SelectedItem = lowItem;
                    rv.ManualDraftText = "Duplicate paragraph manually reviewed & confirmed.";
                    rv.ApproveSelectedCommand.Execute(null);
                    rv.ReopenSelectedCommand.Execute(null);

                    foreach (ReviewItemViewModel item in rv.ReviewItems.Where(r => !r.IsLowConfidence))
                    {
                        rv.SelectedItem = item;
                        rv.ApproveSelectedCommand.Execute(null);
                    }

                    if (!string.IsNullOrWhiteSpace(redlineOut))
                    {
                        rv.ApplyDraft(OutputMode.Redline, redlineOut);
                    }

                    // Re-approve for tracked revisions output so both outputs carry all 3 approved changes cleanly.
                    foreach (ReviewItemViewModel item in rv.ReviewItems.Where(r => !r.IsLowConfidence))
                    {
                        rv.SelectedItem = item;
                        rv.ApproveSelectedCommand.Execute(null);
                    }

                    if (!string.IsNullOrWhiteSpace(trackedOut))
                    {
                        rv.ApplyDraft(OutputMode.TrackRevisions, trackedOut);
                    }

                    rv.SelectedItem = rv.ReviewItems[0];
                    if (!string.IsNullOrWhiteSpace(reviewOut))
                    {
                        rv.ExportAuditJson(reviewOut);
                    }
                }
                else if (string.Equals(view, "terms", StringComparison.OrdinalIgnoreCase))
                {
                    shellVm.LoadTermsDemo();
                    if (string.Equals(scenario, "consented", StringComparison.OrdinalIgnoreCase))
                    {
                        shellVm.TermsViewModel.RequestAiSuggestionCommand.Execute(null);
                        shellVm.TermsViewModel.GrantAiConsentCommand.Execute(null);
                        shellVm.TermsViewModel.RequestAiSuggestionCommand.Execute(null);
                    }
                    if (!string.IsNullOrWhiteSpace(csvOut))
                    {
                        shellVm.TermsViewModel.ExportPendingTermsCsv(csvOut);
                    }
                    if (!string.IsNullOrWhiteSpace(termsOut))
                    {
                        shellVm.TermsViewModel.ExportStateJson(termsOut, aiAuditOut);
                    }
                }
                else if (string.Equals(view, "workbench", StringComparison.OrdinalIgnoreCase))
                {
                    string fixturePath = demoFixture ?? Path.Combine(AppContext.BaseDirectory, "tests", "fixtures", "synthetic", "s08-align");
                    shellVm.LoadWorkbenchDemo(fixturePath, "壹、致股東會報告書, I. Letter to Shareholders");
                    if (!string.IsNullOrWhiteSpace(workbenchOut))
                    {
                        shellVm.WorkbenchViewModel.ExportWorkbenchStateJson(workbenchOut);
                    }
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(demoFixture))
                    {
                        bool blocked = string.Equals(scenario, "blocked", StringComparison.OrdinalIgnoreCase);
                        string ws = workspaceDir ?? Path.Combine(Path.GetTempPath(), $"deltacat-desktop-smoke-{Guid.NewGuid():N}");
                        shellVm.ImportViewModel.LoadDemoScenario(demoFixture, blocked, ws);
                    }
                    else
                    {
                        shellVm.ImportViewModel.ExecutePreflight();
                    }

                    if (!string.IsNullOrWhiteSpace(preflightOut))
                    {
                        shellVm.ImportViewModel.ExportPreflightJson(preflightOut);
                    }
                }

                WindowScreenshotService.CaptureToPng(window, captureScreenshot, width, height);
                window.Close();
                Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Desktop screenshot smoke failed: {ex.Message}");
                window.Close();
                Shutdown(1);
            }
            return;
        }

        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
    }
}
