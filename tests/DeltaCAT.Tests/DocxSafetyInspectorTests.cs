using System.IO.Compression;
using System.Text;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Tests;

public sealed class DocxSafetyInspectorTests : IDisposable
{
    private readonly string _tempDir;
    private readonly Sha256FileHasher _hasher = new();
    private readonly DocxSafetyInspector _inspector = new();

    public DocxSafetyInspectorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "deltacat-safety-tests-" + Guid.NewGuid().ToString("N"));
        SyntheticFixtureGenerator.GenerateS10Fixtures(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("old_zh.docx")]
    [InlineData("old_en.docx")]
    [InlineData("new_zh.docx")]
    [InlineData("comparison.docx")]
    [InlineData("hyperlink-rel.docx")]
    public void ValidS10Fixtures_PassSafetyInspection_WithUnchangedHashAndTimestamp(string fileName)
    {
        string path = Path.Combine(_tempDir, fileName);
        var before = _hasher.CaptureSnapshot(path);

        SafetyValidationResult result = _inspector.Inspect(path);

        var after = _hasher.CaptureSnapshot(path);
        Assert.True(result.IsSafe);
        Assert.Equal("PASS", result.Status);
        Assert.Empty(result.BlockReasons);
        Assert.Equal(before.Sha256, result.FileSha256);
        Assert.Equal(before.Sha256, after.Sha256);
        Assert.Equal(before.LastWriteTimeUtc, after.LastWriteTimeUtc);
    }

    [Theory]
    [InlineData("corrupt.docx", BlockReason.InvalidZip)]
    [InlineData("not-a-docx.docx", BlockReason.NotADocx)]
    [InlineData("encrypted-ole.docx", BlockReason.EncryptedOle2)]
    [InlineData("zip-slip.docx", BlockReason.ZipSlipPathTraversal)]
    [InlineData("external-rel.docx", BlockReason.UnsafeExternalRelationship)]
    [InlineData("zip-bomb.docx", BlockReason.ZipBombLimitExceeded)]
    [InlineData("macro-embedded.docx", BlockReason.EmbeddedMacro)]
    public void NegativeS10Fixtures_AreBlockedWithExpectedReason_AndUnchangedInput(
        string fileName,
        BlockReason expectedReason)
    {
        string path = Path.Combine(_tempDir, fileName);
        var before = _hasher.CaptureSnapshot(path);

        SafetyValidationResult result = _inspector.Inspect(path);

        var after = _hasher.CaptureSnapshot(path);
        Assert.False(result.IsSafe);
        Assert.Equal("BLOCKED", result.Status);
        Assert.Contains(expectedReason, result.BlockReasons);
        Assert.Equal(before.Sha256, after.Sha256);
        Assert.Equal(before.LastWriteTimeUtc, after.LastWriteTimeUtc);
    }

    [Fact]
    public void PlainZipWithoutDocxParts_IsBlockedAsNotADocx()
    {
        string path = Path.Combine(_tempDir, "plain-zip.docx");
        using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("hello.txt");
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write("not an ooxml package");
        }

        SafetyValidationResult result = _inspector.Inspect(path);

        Assert.False(result.IsSafe);
        Assert.Contains(BlockReason.NotADocx, result.BlockReasons);
    }

    [Fact]
    public void DocxWithXmlDtdDeclaration_IsBlockedWithDtdDisabled()
    {
        string path = Path.Combine(_tempDir, "dtd-xxe.docx");
        using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteEntry(archive, "[Content_Types].xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                "</Types>");
            WriteEntry(archive, "_rels/.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
                "</Relationships>");
            WriteEntry(archive, "word/document.xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                "<!DOCTYPE foo [<!ENTITY xxe SYSTEM \"file:///C:/Windows/win.ini\">]>" +
                "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>&xxe;</w:t></w:r></w:p></w:body></w:document>");
        }

        SafetyValidationResult result = _inspector.Inspect(path);

        Assert.False(result.IsSafe);
        Assert.Contains(BlockReason.UnsafeXmlDtd, result.BlockReasons);
    }

    private static void WriteEntry(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }
}
