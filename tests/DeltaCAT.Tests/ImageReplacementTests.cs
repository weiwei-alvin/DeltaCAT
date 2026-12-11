using System.IO.Compression;
using System.Text;
using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Tests;

public sealed class ImageReplacementTests : IDisposable
{
    private readonly string _rootDir;
    private readonly string _s07Dir;
    private readonly string _sourcePath;
    private readonly string _bluePngPath;
    private readonly string _redPngPath;
    private readonly Sha256FileHasher _hasher = new();
    private readonly DocxSafetyInspector _safety = new();

    public ImageReplacementTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "deltacat-p0-007-tests-" + Guid.NewGuid().ToString("N"));
        _s07Dir = Path.Combine(_rootDir, "s07");
        SyntheticFixtureGenerator.GenerateS07Fixtures(_s07Dir);
        _sourcePath = Path.Combine(_s07Dir, "old_en.docx");
        _bluePngPath = Path.Combine(_s07Dir, "replacement-blue.png");
        _redPngPath = Path.Combine(_s07Dir, "original-red.png");
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    [Fact]
    public void S07_ImageInventory_MapsDrawingsMediaPartsAndSharedReferenceCounts()
    {
        var reader = new OpenXmlImageInventoryReader(_safety, _hasher);
        DocxImageInventoryReport report = reader.ReadImages(_sourcePath);

        Assert.Equal(5, report.Drawings.Count);
        Assert.Equal(2, report.MediaParts.Count);

        DrawingImageReference logo1 = report.Drawings.Single(d => d.DocPrId == 1);
        Assert.Equal(DrawingPlacementKind.Inline, logo1.Placement);
        Assert.Equal("Logo1", logo1.DocPrName);
        Assert.Equal("/word/media/image1.png", logo1.TargetMediaPartUri);
        Assert.Equal(2, logo1.MediaReferenceCount);
        Assert.Equal(914400, logo1.ExtentCx);
        Assert.Equal(914400, logo1.ExtentCy);
        Assert.NotNull(logo1.SourceCrop);
        Assert.Equal(10000, logo1.SourceCrop!.Left);
        Assert.Equal(10000, logo1.SourceCrop.Right);
        Assert.False(logo1.IsInsideTrackedRevision);

        DrawingImageReference logo2 = report.Drawings.Single(d => d.DocPrId == 2);
        Assert.Equal("/word/media/image1.png", logo2.TargetMediaPartUri);
        Assert.Equal(2, logo2.MediaReferenceCount);

        DrawingImageReference floating = report.Drawings.Single(d => d.DocPrId == 4);
        Assert.Equal(DrawingPlacementKind.FloatingAnchor, floating.Placement);

        DrawingImageReference tracked = report.Drawings.Single(d => d.DocPrId == 5);
        Assert.True(tracked.IsInsideTrackedRevision);
    }

    [Fact]
    public void S07_ReplaceImage_CopyOnWrite_ReplacesTargetOnly_PreservesSharedMediaCropAndExtent()
    {
        var reader = new OpenXmlImageInventoryReader(_safety, _hasher);
        DocxImageInventoryReport beforeReport = reader.ReadImages(_sourcePath);
        DrawingImageReference logo1 = beforeReport.Drawings.Single(d => d.DocPrId == 1);

        string outPath = Path.Combine(_rootDir, "s07-replaced.docx");
        FileIntegritySnapshot preDocSnap = _hasher.CaptureSnapshot(_sourcePath);
        FileIntegritySnapshot preBlueSnap = _hasher.CaptureSnapshot(_bluePngPath);
        string redPngSha = _hasher.ComputeSha256(_redPngPath);

        var plan = new PatchPlan(
            PlanId: Guid.NewGuid(),
            SourceDocxPath: _sourcePath,
            OutputDocxPath: outPath,
            Mode: OutputMode.Redline,
            Patches: [],
            ReplaceImagePatches:
            [
                new ReplaceImagePatch(
                    Guid.NewGuid(),
                    new ImageLocator(
                        "/word/document.xml",
                        logo1.DrawingPath,
                        logo1.DocPrId,
                        logo1.MediaSha256!,
                        logo1.EmbedRelationshipId),
                    _bluePngPath)
            ]);

        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlRedlinePatcher(_safety, _hasher));
        PatchExecutionResult result = useCase.Execute(plan);

        FileIntegritySnapshot postDocSnap = _hasher.CaptureSnapshot(_sourcePath);
        FileIntegritySnapshot postBlueSnap = _hasher.CaptureSnapshot(_bluePngPath);
        Assert.Equal(preDocSnap.Sha256, postDocSnap.Sha256);
        Assert.Equal(preDocSnap.LastWriteTimeUtc, postDocSnap.LastWriteTimeUtc);
        Assert.Equal(preBlueSnap.Sha256, postBlueSnap.Sha256);
        Assert.Equal(preBlueSnap.LastWriteTimeUtc, postBlueSnap.LastWriteTimeUtc);

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.ReplacedImageCount);
        Assert.Single(result.CreatedMediaPartUris);
        Assert.Empty(result.NewSdkErrors);

        // Original media parts and non-target parts must remain bit-identical.
        foreach (string unchanged in new[] { "/word/media/image1.png", "/word/media/image2.png", "/word/styles.xml", "/_rels/.rels" })
        {
            Assert.False(result.PartHashes.Single(p => p.PartUri == unchanged).Changed);
        }

        DocxImageInventoryReport afterReport = reader.ReadImages(outPath);
        DrawingImageReference afterLogo1 = afterReport.Drawings.Single(d => d.DocPrId == 1);
        DrawingImageReference afterLogo2 = afterReport.Drawings.Single(d => d.DocPrId == 2);

        Assert.NotEqual(logo1.TargetMediaPartUri, afterLogo1.TargetMediaPartUri);
        Assert.NotEqual(logo1.EmbedRelationshipId, afterLogo1.EmbedRelationshipId);
        Assert.Equal(preBlueSnap.Sha256, afterLogo1.MediaSha256);
        Assert.Equal(914400, afterLogo1.ExtentCx);
        Assert.Equal(914400, afterLogo1.ExtentCy);
        Assert.NotNull(afterLogo1.SourceCrop);
        Assert.Equal(10000, afterLogo1.SourceCrop!.Left);

        // Shared Logo2 must keep original image1.png and its SHA-256!
        Assert.Equal("/word/media/image1.png", afterLogo2.TargetMediaPartUri);
        Assert.Equal(logo1.EmbedRelationshipId, afterLogo2.EmbedRelationshipId);
        Assert.Equal(redPngSha, afterLogo2.MediaSha256);
    }

    [Fact]
    public void S07_Floating_Tracked_ExternalLink_CorruptImage_AndStaleHash_AreBlocked()
    {
        var reader = new OpenXmlImageInventoryReader(_safety, _hasher);
        DocxImageInventoryReport report = reader.ReadImages(_sourcePath);
        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlRedlinePatcher(_safety, _hasher));

        // 1. Floating image (wp:anchor)
        DrawingImageReference floating = report.Drawings.Single(d => d.DocPrId == 4);
        string outFloat = Path.Combine(_rootDir, "blocked-float.docx");
        PatchExecutionResult floatRes = useCase.Execute(new PatchPlan(
            Guid.NewGuid(), _sourcePath, outFloat, OutputMode.Redline, [],
            ReplaceImagePatches:
            [
                new ReplaceImagePatch(Guid.NewGuid(),
                    new ImageLocator("/word/document.xml", floating.DrawingPath, floating.DocPrId, floating.MediaSha256!),
                    _bluePngPath)
            ]));
        Assert.False(floatRes.Succeeded);
        Assert.Contains(BlockReason.FloatingImageUnsupported, floatRes.BlockReasons);
        Assert.False(File.Exists(outFloat));

        // 2. Tracked revision image (w:ins)
        DrawingImageReference tracked = report.Drawings.Single(d => d.DocPrId == 5);
        string outTracked = Path.Combine(_rootDir, "blocked-tracked.docx");
        PatchExecutionResult trackedRes = useCase.Execute(new PatchPlan(
            Guid.NewGuid(), _sourcePath, outTracked, OutputMode.Redline, [],
            ReplaceImagePatches:
            [
                new ReplaceImagePatch(Guid.NewGuid(),
                    new ImageLocator("/word/document.xml", tracked.DrawingPath, tracked.DocPrId, tracked.MediaSha256!),
                    _bluePngPath)
            ]));
        Assert.False(trackedRes.Succeeded);
        Assert.Contains(BlockReason.TrackedImageUnsupported, trackedRes.BlockReasons);
        Assert.False(File.Exists(outTracked));

        // 3. Corrupt replacement image bytes
        DrawingImageReference logo1 = report.Drawings.Single(d => d.DocPrId == 1);
        string badPng = Path.Combine(_rootDir, "bad.png");
        File.WriteAllText(badPng, "NOT A VALID PNG", Encoding.UTF8);
        string outBadImg = Path.Combine(_rootDir, "blocked-badimg.docx");
        PatchExecutionResult badImgRes = useCase.Execute(new PatchPlan(
            Guid.NewGuid(), _sourcePath, outBadImg, OutputMode.Redline, [],
            ReplaceImagePatches:
            [
                new ReplaceImagePatch(Guid.NewGuid(),
                    new ImageLocator("/word/document.xml", logo1.DrawingPath, logo1.DocPrId, logo1.MediaSha256!),
                    badPng)
            ]));
        Assert.False(badImgRes.Succeeded);
        Assert.Contains(BlockReason.InvalidImageFormat, badImgRes.BlockReasons);
        Assert.False(File.Exists(outBadImg));

        // 4. Stale media SHA-256
        string outStale = Path.Combine(_rootDir, "blocked-stale.docx");
        PatchExecutionResult staleRes = useCase.Execute(new PatchPlan(
            Guid.NewGuid(), _sourcePath, outStale, OutputMode.Redline, [],
            ReplaceImagePatches:
            [
                new ReplaceImagePatch(Guid.NewGuid(),
                    new ImageLocator("/word/document.xml", logo1.DrawingPath, logo1.DocPrId, "0000deadbeef"),
                    _bluePngPath)
            ]));
        Assert.False(staleRes.Succeeded);
        Assert.Contains(BlockReason.ImageHashMismatch, staleRes.BlockReasons);
        Assert.False(File.Exists(outStale));
    }

    [Fact]
    public void S07_ExternalLinkedBlip_IsBlockedAsExternalImageUnsupported()
    {
        // Build a synthetic DOCX with a blip using @r:link (without TargetMode="External" in rels so safety passes package scan, or internal link attr).
        string linkedDocx = Path.Combine(_rootDir, "linked-blip.docx");
        using (var fs = new FileStream(linkedDocx, FileMode.Create, FileAccess.Write))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipText(archive, "[Content_Types].xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                "<Default Extension=\"png\" ContentType=\"image/png\"/>" +
                "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
                "</Types>");
            WriteZipText(archive, "_rels/.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
                "</Relationships>");
            WriteZipText(archive, "word/_rels/document.xml.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId9\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/image1.png\"/>" +
                "</Relationships>");
            WriteZipText(archive, "word/document.xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
                "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
                "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\">" +
                "<w:body><w:p><w:r><w:drawing><wp:inline><wp:extent cx=\"914400\" cy=\"914400\"/>" +
                "<wp:docPr id=\"10\" name=\"LinkedPic\"/>" +
                "<a:graphic xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\">" +
                "<a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">" +
                "<pic:pic xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">" +
                "<pic:nvPicPr><pic:cNvPr id=\"10\" name=\"LinkedPic\"/><pic:cNvPicPr/></pic:nvPicPr>" +
                "<pic:blipFill><a:blip r:link=\"rId9\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
                "<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"914400\" cy=\"914400\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>" +
                "</pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p><w:sectPr/></w:body></w:document>");
            var mediaEntry = archive.CreateEntry("word/media/image1.png");
            using var ms = mediaEntry.Open();
            byte[] redBytes = File.ReadAllBytes(_redPngPath);
            ms.Write(redBytes, 0, redBytes.Length);
        }

        var reader = new OpenXmlImageInventoryReader(_safety, _hasher);
        DocxImageInventoryReport report = reader.ReadImages(linkedDocx);
        DrawingImageReference linked = Assert.Single(report.Drawings);
        Assert.True(linked.IsExternalLink);

        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlRedlinePatcher(_safety, _hasher));
        string outPath = Path.Combine(_rootDir, "blocked-linked.docx");
        PatchExecutionResult res = useCase.Execute(new PatchPlan(
            Guid.NewGuid(), linkedDocx, outPath, OutputMode.Redline, [],
            ReplaceImagePatches:
            [
                new ReplaceImagePatch(Guid.NewGuid(),
                    new ImageLocator("/word/document.xml", linked.DrawingPath, linked.DocPrId, string.Empty, linked.LinkRelationshipId),
                    _bluePngPath)
            ]));

        Assert.False(res.Succeeded);
        Assert.Contains(BlockReason.ExternalImageUnsupported, res.BlockReasons);
        Assert.False(File.Exists(outPath));
    }

    private static void WriteZipText(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }
}
