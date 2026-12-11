using System.Text.Json;
using DeltaCAT.Cli;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Tests;

public sealed class CliSmokeTests : IDisposable
{
    private readonly string _rootDir;
    private readonly string _fixturesDir;
    private readonly Sha256FileHasher _hasher = new();

    public CliSmokeTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "deltacat-cli-tests-" + Guid.NewGuid().ToString("N"));
        _fixturesDir = Path.Combine(_rootDir, "fixtures");
        SyntheticFixtureGenerator.GenerateS10Fixtures(_fixturesDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    [Fact]
    public void Cli_EnvCheck_ReturnsZero_AndWritesSnapshotJson()
    {
        string outJson = Path.Combine(_rootDir, "env-snapshot.json");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        int exitCode = CliRunner.Run(["env-check", "--json", outJson], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(outJson));
        using var doc = JsonDocument.Parse(File.ReadAllText(outJson));
        Assert.Equal("Ready", doc.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public void Cli_ProjectInit_ValidS10_ReturnsZero_AndWritesManifestAndHashes()
    {
        string workspace = Path.Combine(_rootDir, "cli-ws");
        string manifestOut = Path.Combine(_rootDir, "import-manifest.json");
        string hashesOut = Path.Combine(_rootDir, "hashes.json");

        string oldZh = Path.Combine(_fixturesDir, "old_zh.docx");
        string oldEn = Path.Combine(_fixturesDir, "old_en.docx");
        string newZh = Path.Combine(_fixturesDir, "new_zh.docx");
        string comp = Path.Combine(_fixturesDir, "comparison.docx");

        string preOldZhHash = _hasher.ComputeSha256(oldZh);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exitCode = CliRunner.Run(
            [
                "project", "init",
                "--workspace", workspace,
                "--name", "S10-Smoke",
                "--doc", $"old_zh={oldZh}",
                "--doc", $"old_en={oldEn}",
                "--doc", $"new_zh={newZh}",
                "--doc", $"comparison={comp}",
                "--manifest-out", manifestOut,
                "--hashes-out", hashesOut
            ],
            stdout,
            stderr);

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(manifestOut));
        Assert.True(File.Exists(hashesOut));
        Assert.Equal(preOldZhHash, _hasher.ComputeSha256(oldZh));
    }

    [Fact]
    public void Cli_ProjectInit_WithCorruptDocx_ReturnsNonZero_AndPreservesInputHash()
    {
        string workspace = Path.Combine(_rootDir, "cli-ws-bad");
        string corrupt = Path.Combine(_fixturesDir, "corrupt.docx");
        string preHash = _hasher.ComputeSha256(corrupt);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exitCode = CliRunner.Run(
            [
                "project", "init",
                "--workspace", workspace,
                "--name", "S10-Bad",
                "--doc", $"old_zh={corrupt}"
            ],
            stdout,
            stderr);

        Assert.NotEqual(0, exitCode);
        Assert.Equal(preHash, _hasher.ComputeSha256(corrupt));
        Assert.Contains("BLOCKED", stdout.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Cli_DocxInspect_WritesInventoryProjectionAndHashes_AndPreservesInputHash()
    {
        string s04Dir = Path.Combine(_rootDir, "s04");
        SyntheticFixtureGenerator.GenerateS04Fixtures(s04Dir);
        string inputDoc = Path.Combine(s04Dir, "comparison-simple.docx");
        string preHash = _hasher.ComputeSha256(inputDoc);
        string outDir = Path.Combine(_rootDir, "inspect-out");

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exitCode = CliRunner.Run(
            ["docx", "inspect", "--input", inputDoc, "--out", outDir],
            stdout,
            stderr);

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(Path.Combine(outDir, "inventory.json")));
        Assert.True(File.Exists(Path.Combine(outDir, "projection.json")));
        Assert.True(File.Exists(Path.Combine(outDir, "hashes.json")));
        Assert.Equal(preHash, _hasher.ComputeSha256(inputDoc));
    }

    [Fact]
    public void Cli_PatchRedline_AppliesPatchAndOutputsDiffHashesAndValidation()
    {
        string s03Dir = Path.Combine(_rootDir, "s03");
        SyntheticFixtureGenerator.GenerateS03Fixtures(s03Dir);
        string srcDoc = Path.Combine(s03Dir, "old_en.docx");
        string preHash = _hasher.ComputeSha256(srcDoc);

        var inv = new OpenXmlDocxInventoryReader(new DocxSafetyInspector(), _hasher).ReadInventory(srcDoc);
        var p1 = inv.MainBodyBlocks[0];
        int start = p1.Text.IndexOf("NT$100 billion", StringComparison.Ordinal);

        string planPath = Path.Combine(_rootDir, "plan.json");
        var plan = new
        {
            planId = Guid.NewGuid(),
            sourceDocxPath = srcDoc,
            outputDocxPath = Path.Combine(_rootDir, "patched.docx"),
            mode = "Redline",
            patches = new[]
            {
                new
                {
                    patchId = Guid.NewGuid(),
                    locator = new
                    {
                        partUri = "/word/document.xml",
                        structuralPath = p1.StructuralPath,
                        expectedTextHash = p1.TextHash
                    },
                    startUtf16 = start,
                    endUtf16 = start + "NT$100 billion".Length,
                    expectedOriginalSlice = "NT$100 billion",
                    replacementText = "NT$120 billion",
                    conflictPolicy = "Block"
                }
            }
        };
        File.WriteAllText(planPath, JsonSerializer.Serialize(plan));

        string outDoc = Path.Combine(_rootDir, "patched.docx");
        string partHashes = Path.Combine(_rootDir, "part-hashes.json");
        string sdkVal = Path.Combine(_rootDir, "sdk-validation.json");
        string xmlDiff = Path.Combine(_rootDir, "xml-diff.txt");

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exitCode = CliRunner.Run(
            [
                "patch", "redline",
                "--input", srcDoc,
                "--plan", planPath,
                "--out", outDoc,
                "--part-hashes", partHashes,
                "--sdk-validation", sdkVal,
                "--xml-diff", xmlDiff
            ],
            stdout,
            stderr);

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(outDoc));
        Assert.True(File.Exists(partHashes));
        Assert.True(File.Exists(sdkVal));
        Assert.True(File.Exists(xmlDiff));
        Assert.Equal(preHash, _hasher.ComputeSha256(srcDoc));
    }

    [Fact]
    public void Cli_PatchTrack_CreatesTrackedDocxAndPreservesSourceHash()
    {
        string s04TrackDir = Path.Combine(_rootDir, "s04-track");
        SyntheticFixtureGenerator.GenerateS04TrackFixtures(s04TrackDir);
        string srcDoc = Path.Combine(s04TrackDir, "old_en.docx");
        string preHash = _hasher.ComputeSha256(srcDoc);

        var inv = new OpenXmlDocxInventoryReader(new DocxSafetyInspector(), _hasher).ReadInventory(srcDoc);
        var p1 = inv.MainBodyBlocks[0];
        int start = p1.Text.IndexOf("NT$100 billion", StringComparison.Ordinal);

        string planPath = Path.Combine(_rootDir, "track-plan.json");
        var plan = new
        {
            planId = Guid.NewGuid(),
            sourceDocxPath = srcDoc,
            outputDocxPath = Path.Combine(_rootDir, "tracked.docx"),
            mode = "TrackRevisions",
            patches = new[]
            {
                new
                {
                    patchId = Guid.NewGuid(),
                    locator = new
                    {
                        partUri = "/word/document.xml",
                        structuralPath = p1.StructuralPath,
                        expectedTextHash = p1.TextHash
                    },
                    startUtf16 = start,
                    endUtf16 = start + "NT$100 billion".Length,
                    expectedOriginalSlice = "NT$100 billion",
                    replacementText = "NT$120 billion",
                    conflictPolicy = "Block"
                }
            }
        };
        File.WriteAllText(planPath, JsonSerializer.Serialize(plan));

        string outDoc = Path.Combine(_rootDir, "tracked.docx");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exitCode = CliRunner.Run(
            [
                "patch", "track",
                "--input", srcDoc,
                "--plan", planPath,
                "--out", outDoc,
                "--author", "DeltaCAT-CLI",
                "--timestamp", "2026-12-09T01:20:00Z"
            ],
            stdout,
            stderr);

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(outDoc));
        Assert.Equal(preHash, _hasher.ComputeSha256(srcDoc));
    }

    [Fact]
    public void Cli_AlignCompare_AndAlignConfirm_ProducesCandidatesAndConfirmedLocators()
    {
        string s08Dir = Path.Combine(_rootDir, "s08-align");
        var hashes = SyntheticFixtureGenerator.GenerateS08AlignFixtures(s08Dir);

        string oldZh = Path.Combine(s08Dir, "old_zh.docx");
        string newZh = Path.Combine(s08Dir, "new_zh.docx");
        string oldEn = Path.Combine(s08Dir, "old_en.docx");
        string candidatesPath = Path.Combine(_rootDir, "candidates.json");

        using var stdout1 = new StringWriter();
        using var stderr1 = new StringWriter();
        int exit1 = CliRunner.Run(
            [
                "align", "compare",
                "--old-zh", oldZh,
                "--new-zh", newZh,
                "--old-en", oldEn,
                "--exclude", "壹、致股東會報告書",
                "--exclude", "I. Letter to Shareholders",
                "--out", candidatesPath
            ],
            stdout1,
            stderr1);

        Assert.Equal(0, exit1);
        Assert.True(File.Exists(candidatesPath));

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(candidatesPath));
        Guid reportId = doc.RootElement.GetProperty("reportId").GetGuid();
        JsonElement items = doc.RootElement.GetProperty("items");
        JsonElement splitItem = items.EnumerateArray()
            .First(x => x.GetProperty("kind").GetString() == "Split");
        Guid splitId = splitItem.GetProperty("diffId").GetGuid();
        string[] newZhPaths = splitItem.GetProperty("newZhBlocks")
            .EnumerateArray()
            .Select(b => b.GetProperty("structuralPath").GetString()!)
            .ToArray();
        JsonElement oldEnBlock = splitItem.GetProperty("oldEnBlocks")[0];
        string oldEnPath = oldEnBlock.GetProperty("structuralPath").GetString()!;
        string oldEnHash = oldEnBlock.GetProperty("textHash").GetString()!;

        string confirmReqPath = Path.Combine(_rootDir, "confirm-req.json");
        string confirmOutPath = Path.Combine(_rootDir, "confirmed.json");
        var confirmReq = new
        {
            reportId,
            confirmations = new[]
            {
                new
                {
                    diffId = splitId,
                    confirmedNewZhPaths = newZhPaths,
                    confirmedOldEnPaths = new[] { oldEnPath },
                    expectedOldEnHashes = new Dictionary<string, string>
                    {
                        [oldEnPath] = oldEnHash
                    },
                    confirmedBy = "cli-smoke-tester",
                    rationale = "Verified 1:N split mapping"
                }
            }
        };
        File.WriteAllText(confirmReqPath, JsonSerializer.Serialize(confirmReq));

        using var stdout2 = new StringWriter();
        using var stderr2 = new StringWriter();
        int exit2 = CliRunner.Run(
            [
                "align", "confirm",
                "--report", candidatesPath,
                "--confirmations", confirmReqPath,
                "--out", confirmOutPath
            ],
            stdout2,
            stderr2);

        Assert.Equal(0, exit2);
        Assert.True(File.Exists(confirmOutPath));
        Assert.Equal(hashes["old_zh.docx"], _hasher.ComputeSha256(oldZh));
        Assert.Equal(hashes["new_zh.docx"], _hasher.ComputeSha256(newZh));
        Assert.Equal(hashes["old_en.docx"], _hasher.ComputeSha256(oldEn));
    }

    [Fact]
    public void Cli_NieAnalyzeAndVerify_PassesFullN01ToN12Suite_WithTmSinkIsolation()
    {
        string nDir = Path.Combine(_rootDir, "n01-n12");
        var hashes = SyntheticFixtureGenerator.GenerateN01ToN12Fixtures(nDir);

        string actualPath = Path.Combine(_rootDir, "actual-numeric.json");
        string tmLogPath = Path.Combine(_rootDir, "tm-fake-sink.log");
        string qaReportPath = Path.Combine(_rootDir, "qa-report.json");

        using var stdout1 = new StringWriter();
        using var stderr1 = new StringWriter();
        int exit1 = CliRunner.Run(
            [
                "nie", "analyze",
                "--suite-dir", nDir,
                "--policy", Path.Combine(nDir, "policy.json"),
                "--approve-tm-cases", "n06",
                "--out", actualPath,
                "--tm-log", tmLogPath
            ],
            stdout1,
            stderr1);

        Assert.Equal(0, exit1);
        Assert.True(File.Exists(actualPath));
        Assert.True(File.Exists(tmLogPath));
        string tmLog = File.ReadAllText(tmLogPath);
        Assert.Contains("Entries=1", tmLog);
        Assert.Contains("case=n06", tmLog);
        Assert.DoesNotContain("case=n07", tmLog);

        using var stdout2 = new StringWriter();
        using var stderr2 = new StringWriter();
        int exit2 = CliRunner.Run(
            [
                "nie", "verify",
                "--actual", actualPath,
                "--expected", Path.Combine(nDir, "expected-numeric.json"),
                "--out", qaReportPath
            ],
            stdout2,
            stderr2);

        Assert.Equal(0, exit2);
        Assert.True(File.Exists(qaReportPath));

        foreach (var kv in hashes.Where(k => k.Key.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)))
        {
            Assert.Equal(kv.Value, _hasher.ComputeSha256(Path.Combine(nDir, kv.Key)));
        }
    }

    [Fact]
    public void Cli_ExportPublish_ValidAndFaultInjected_EnforcesTransactionalGate()
    {
        string p009Dir = Path.Combine(_rootDir, "p0-009");
        var hashes = SyntheticFixtureGenerator.GenerateP009Fixtures(p009Dir);
        string srcEn = Path.Combine(p009Dir, "old_en.docx");

        var inv = new OpenXmlDocxInventoryReader(new DocxSafetyInspector(), _hasher).ReadInventory(srcEn);
        var p1 = inv.MainBodyBlocks[0];
        int start = p1.Text.IndexOf("2025", StringComparison.Ordinal);

        string planPath = Path.Combine(_rootDir, "export-plan.json");
        var plan = new
        {
            planId = Guid.NewGuid(),
            sourceDocxPath = srcEn,
            outputDocxPath = Path.Combine(_rootDir, "dest.docx"),
            mode = "Redline",
            patches = new[]
            {
                new
                {
                    patchId = Guid.NewGuid(),
                    locator = new
                    {
                        partUri = "/word/document.xml",
                        structuralPath = p1.StructuralPath,
                        expectedTextHash = p1.TextHash
                    },
                    startUtf16 = start,
                    endUtf16 = start + "2025".Length,
                    expectedOriginalSlice = "2025",
                    replacementText = "2026",
                    conflictPolicy = "Block"
                }
            }
        };
        File.WriteAllText(planPath, JsonSerializer.Serialize(plan));

        string outOk = Path.Combine(_rootDir, "published.docx");
        string reportOk = Path.Combine(_rootDir, "export-ok.json");
        using var stdout1 = new StringWriter();
        using var stderr1 = new StringWriter();
        int exitOk = CliRunner.Run(
            [
                "export", "publish",
                "--input", srcEn,
                "--plan", planPath,
                "--out", outOk,
                "--expected-source-sha256", hashes["old_en.docx"],
                "--allow-part", "/word/document.xml",
                "--report", reportOk
            ],
            stdout1,
            stderr1);

        Assert.Equal(0, exitOk);
        Assert.True(File.Exists(outOk));

        string outFail = Path.Combine(_rootDir, "should-not-exist.docx");
        using var stdout2 = new StringWriter();
        using var stderr2 = new StringWriter();
        int exitFail = CliRunner.Run(
            [
                "export", "publish",
                "--input", srcEn,
                "--plan", planPath,
                "--out", outFail,
                "--fault-inject", "MidFlightValidationFailure"
            ],
            stdout2,
            stderr2);

        Assert.Equal(3, exitFail);
        Assert.False(File.Exists(outFail));
        Assert.Equal(hashes["old_en.docx"], _hasher.ComputeSha256(srcEn));
    }
}
