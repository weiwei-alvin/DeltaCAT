using System.IO.Compression;
using System.Text;
using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Tests;

public sealed class ImageReviewAndReplaceTests : IDisposable
{
    private readonly string _rootDir;
    private readonly string _s07Dir;
    private readonly string _sourcePath;
    private readonly string _bluePngPath;
    private readonly string _redPngPath;
    private readonly Sha256FileHasher _hasher = new();
    private readonly DocxSafetyInspector _safety = new();

    public ImageReviewAndReplaceTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "deltacat-t16-tests-" + Guid.NewGuid().ToString("N"));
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

    private ImageReviewAndReplaceUseCase CreateUseCase() =>
        new(
            _hasher,
            new OpenXmlImageInventoryReader(_safety, _hasher),
            new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlRedlinePatcher(_safety, _hasher)));

    [Fact]
    public void DomainAndApplication_StayDependencyFreeFromWpfOpenXmlSqliteAndWord()
    {
        string[] forbiddenPrefixes =
        [
            "DocumentFormat.OpenXml",
            "PresentationFramework",
            "PresentationCore",
            "WindowsBase",
            "System.Xaml",
            "Microsoft.Data.Sqlite",
            "SQLitePCLRaw",
            "Microsoft.Office.Interop.Word"
        ];

        foreach (var asm in new[] { typeof(ImageReviewItem).Assembly, typeof(ImageReviewAndReplaceUseCase).Assembly })
        {
            var refs = asm.GetReferencedAssemblies().Select(r => r.Name ?? string.Empty).ToArray();
            foreach (string forbidden in forbiddenPrefixes)
            {
                Assert.DoesNotContain(refs, r => r.StartsWith(forbidden, StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    [Fact]
    public void LoadInventoryForReview_S07_PopulatesLocationSharedGraphPreviewsAndBlockReasons()
    {
        ImageReviewAndReplaceUseCase uc = CreateUseCase();
        ImageInventoryReviewSession session = uc.LoadInventoryForReview(Guid.NewGuid(), _sourcePath);

        Assert.Equal(5, session.Items.Count);
        Assert.Equal(3, session.SupportedCount);
        Assert.Equal(2, session.BlockedCount);
        Assert.Equal(2, session.SharedMediaPartCount);

        ImageReviewItem logo1 = session.Items.Single(i => i.DocPrId == 1);
        Assert.True(logo1.IsSupported);
        Assert.False(logo1.IsBlocked);
        Assert.Equal(ImageObjectKind.InlinePicture, logo1.ObjectKind);
        Assert.True(logo1.IsSharedResource);
        Assert.Equal(2, logo1.MediaReferenceCount);
        Assert.Contains(logo1.SharedSiblingOccurrences, s => s.Contains("Logo2", StringComparison.Ordinal));
        Assert.NotNull(logo1.ContainingBlockPath);
        Assert.Contains("SHARED", logo1.RelationshipGraphSummary, StringComparison.Ordinal);

        Assert.Equal("PNG", logo1.BeforePreview.FormatLabel);
        Assert.Equal(2, logo1.BeforePreview.PixelWidth);
        Assert.Equal(2, logo1.BeforePreview.PixelHeight);
        Assert.NotNull(logo1.BeforePreview.PreviewBytes);
        Assert.Contains("72 pt", logo1.BeforePreview.ExtentDisplay, StringComparison.Ordinal);
        Assert.Contains("L:10%", logo1.BeforePreview.CropDisplay, StringComparison.Ordinal);

        ImageReviewItem floating = session.Items.Single(i => i.DocPrId == 4);
        Assert.True(floating.IsBlocked);
        Assert.Equal(ImageReviewDisposition.Blocked, floating.Disposition);
        Assert.Equal(ImageObjectKind.FloatingAnchorPicture, floating.ObjectKind);
        Assert.Contains(floating.BlockReasons, b => b.BlockReason == BlockReason.FloatingImageUnsupported);

        ImageReviewItem tracked = session.Items.Single(i => i.DocPrId == 5);
        Assert.True(tracked.IsBlocked);
        Assert.Equal(ImageReviewDisposition.Blocked, tracked.Disposition);
        Assert.Equal(ImageObjectKind.TrackedRevisionPicture, tracked.ObjectKind);
        Assert.Contains(tracked.BlockReasons, b => b.BlockReason == BlockReason.TrackedImageUnsupported);
    }

    [Fact]
    public void StageConfirmAndApply_OnlyConfirmedSharedReference_LeavesSiblingAndMediaUntouched()
    {
        ImageReviewAndReplaceUseCase uc = CreateUseCase();
        Guid projectId = Guid.NewGuid();
        ImageInventoryReviewSession session = uc.LoadInventoryForReview(projectId, _sourcePath);

        string preDocSha = _hasher.ComputeSha256(_sourcePath);
        string preBlueSha = _hasher.ComputeSha256(_bluePngPath);
        string redSha = _hasher.ComputeSha256(_redPngPath);

        var items = session.Items.ToList();
        int logo1Idx = items.FindIndex(i => i.DocPrId == 1);

        ImageReviewActionOutcome staged = uc.StageReplacement(items[logo1Idx], _bluePngPath, "translator");
        Assert.True(staged.Succeeded);
        Assert.Equal(ImageReviewDisposition.ReplacementStaged, staged.Item.Disposition);
        Assert.NotNull(staged.Item.AfterPreview);
        Assert.Equal(2, staged.Item.AfterPreview!.PixelWidth);
        Assert.Equal(2, staged.Item.AfterPreview.PixelHeight);
        Assert.Contains("Copy-on-write", staged.Item.AfterPreview.CopyOnWriteNote, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Logo2", staged.Item.AfterPreview.CopyOnWriteNote, StringComparison.Ordinal);
        items[logo1Idx] = staged.Item;

        ImageReviewActionOutcome confirmed = uc.ConfirmReplacement(
            items[logo1Idx],
            "translator",
            session.SourceDocxSha256,
            items[logo1Idx].MediaSha256);
        Assert.True(confirmed.Succeeded);
        Assert.Equal(ImageReviewDisposition.Confirmed, confirmed.Item.Disposition);
        Assert.NotNull(confirmed.Item.ApprovalFingerprint);
        items[logo1Idx] = confirmed.Item;

        string outDocx = Path.Combine(_rootDir, "s07-t16-replaced.docx");
        ImageReplaceExecutionResult exec = uc.ApplyConfirmedReplacements(new ApplyImageReplacementsRequest(
            projectId,
            _sourcePath,
            outDocx,
            items,
            "DeltaCAT-Tester"));

        Assert.True(exec.PatchResult.Succeeded);
        Assert.Equal(1, exec.PatchResult.ReplacedImageCount);
        Assert.Single(exec.PatchResult.CreatedMediaPartUris);
        Assert.Empty(exec.PatchResult.NewSdkErrors);
        Assert.Equal(ImageReviewDisposition.Applied, exec.UpdatedItems[logo1Idx].Disposition);
        Assert.Equal(ImageReviewDisposition.Pending, exec.UpdatedItems.Single(i => i.DocPrId == 2).Disposition);
        Assert.Equal(ImageReviewDisposition.Pending, exec.UpdatedItems.Single(i => i.DocPrId == 3).Disposition);

        // Original media parts and input files must remain bit-identical.
        Assert.Equal(preDocSha, _hasher.ComputeSha256(_sourcePath));
        Assert.Equal(preBlueSha, _hasher.ComputeSha256(_bluePngPath));
        Assert.False(exec.PatchResult.PartHashes.Single(p => p.PartUri == "/word/media/image1.png").Changed);
        Assert.False(exec.PatchResult.PartHashes.Single(p => p.PartUri == "/word/media/image2.png").Changed);

        // Post-apply inventory graph confirms Logo1 switched to new media/rId while Logo2 keeps image1.png + redSha.
        Assert.NotNull(exec.OutputSession);
        ImageReviewItem afterLogo1 = exec.OutputSession!.Items.Single(i => i.DocPrId == 1);
        ImageReviewItem afterLogo2 = exec.OutputSession.Items.Single(i => i.DocPrId == 2);

        Assert.NotEqual("/word/media/image1.png", afterLogo1.TargetMediaPartUri);
        Assert.NotEqual(items[logo1Idx].EmbedRelationshipId, afterLogo1.EmbedRelationshipId);
        Assert.Equal(preBlueSha, afterLogo1.MediaSha256);
        Assert.Equal(914400, afterLogo1.ExtentCx);
        Assert.Equal(914400, afterLogo1.ExtentCy);
        Assert.NotNull(afterLogo1.SourceCrop);
        Assert.NotNull(afterLogo1.BeforePreview.PreviewBytes);
        Assert.NotEmpty(afterLogo1.BeforePreview.PreviewBytes!);
        Assert.Equal("PNG", afterLogo1.BeforePreview.FormatLabel);
        Assert.Equal(2, afterLogo1.BeforePreview.PixelWidth);
        Assert.Equal(2, afterLogo1.BeforePreview.PixelHeight);

        Assert.Equal("/word/media/image1.png", afterLogo2.TargetMediaPartUri);
        Assert.Equal(items[logo1Idx].EmbedRelationshipId, afterLogo2.EmbedRelationshipId);
        Assert.Equal(redSha, afterLogo2.MediaSha256);
        Assert.Equal(1, afterLogo2.MediaReferenceCount);
        Assert.NotNull(afterLogo2.BeforePreview.PreviewBytes);
    }

    [Fact]
    public void UnsupportedTypes_LinkedChartSmartArtGroupedVmlAndUnsupportedFormat_AreBlockedWithReasons()
    {
        string unsupportedDocx = Path.Combine(_rootDir, "unsupported-images.docx");
        CreateUnsupportedImagesDocx(unsupportedDocx);

        ImageReviewAndReplaceUseCase uc = CreateUseCase();
        ImageInventoryReviewSession session = uc.LoadInventoryForReview(Guid.NewGuid(), unsupportedDocx);

        Assert.Equal(0, session.SupportedCount);
        Assert.Equal(6, session.BlockedCount);

        ImageReviewItem linked = session.Items.Single(i => i.DocPrName == "LinkedPic");
        Assert.Equal(ImageObjectKind.LinkedExternalImage, linked.ObjectKind);
        Assert.Contains(linked.BlockReasons, b => b.ReasonCode == "ExternalOrLinkedImage" && b.BlockReason == BlockReason.ExternalImageUnsupported);

        ImageReviewItem chart = session.Items.Single(i => i.DocPrName == "SalesChart");
        Assert.Equal(ImageObjectKind.ChartGraphic, chart.ObjectKind);
        Assert.Contains(chart.BlockReasons, b => b.ReasonCode == "ChartGraphicUnsupported");

        ImageReviewItem smartArt = session.Items.Single(i => i.DocPrName == "OrgDiagram");
        Assert.Equal(ImageObjectKind.SmartArtGraphic, smartArt.ObjectKind);
        Assert.Contains(smartArt.BlockReasons, b => b.ReasonCode == "SmartArtGraphicUnsupported");

        ImageReviewItem grouped = session.Items.Single(i => i.DocPrName == "GroupBox");
        Assert.Equal(ImageObjectKind.GroupedGraphic, grouped.ObjectKind);
        Assert.Contains(grouped.BlockReasons, b => b.ReasonCode == "GroupedGraphicUnsupported");

        ImageReviewItem svg = session.Items.Single(i => i.DocPrName == "VectorSvg");
        Assert.Equal(ImageObjectKind.UnsupportedFormat, svg.ObjectKind);
        Assert.Contains(svg.BlockReasons, b => b.ReasonCode == "UnsupportedImageFormat" && b.BlockReason == BlockReason.InvalidImageFormat);

        ImageReviewItem vml = session.Items.Single(i => i.ObjectKind == ImageObjectKind.VmlPicture);
        Assert.True(vml.IsBlocked);
        Assert.Contains(vml.BlockReasons, b => b.ReasonCode == "VmlPictureUnsupported");

        // All blocked items must fail closed on StageReplacement and ConfirmReplacement.
        foreach (ImageReviewItem item in session.Items)
        {
            Assert.True(item.IsBlocked);
            Assert.Equal(ImageReviewDisposition.Blocked, item.Disposition);

            ImageReviewActionOutcome stageRes = uc.StageReplacement(item, _bluePngPath, "translator");
            Assert.False(stageRes.Succeeded);
            Assert.Equal(ImageReviewDisposition.Blocked, stageRes.Item.Disposition);

            ImageReviewActionOutcome confirmRes = uc.ConfirmReplacement(item, "translator", session.SourceDocxSha256, item.MediaSha256);
            Assert.False(confirmRes.Succeeded);
            Assert.Equal(ImageReviewDisposition.Blocked, confirmRes.Item.Disposition);
        }

        string blockedOut = Path.Combine(_rootDir, "should-not-exist.docx");
        ImageReplaceExecutionResult applyRes = uc.ApplyConfirmedReplacements(new ApplyImageReplacementsRequest(
            session.ProjectId,
            unsupportedDocx,
            blockedOut,
            session.Items,
            "DeltaCAT-Tester"));
        Assert.False(applyRes.PatchResult.Succeeded);
        Assert.False(File.Exists(blockedOut));
    }

    [Fact]
    public void InvalidReplacementFormat_StaleHashDrift_AndReopen_BlockUnsafeApply()
    {
        ImageReviewAndReplaceUseCase uc = CreateUseCase();
        ImageInventoryReviewSession session = uc.LoadInventoryForReview(Guid.NewGuid(), _sourcePath);
        ImageReviewItem logo1 = session.Items.Single(i => i.DocPrId == 1);

        // 1. Corrupt / unsupported replacement format blocked at staging time.
        string badSvg = Path.Combine(_rootDir, "not-an-image.svg");
        File.WriteAllText(badSvg, "<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>", Encoding.UTF8);
        ImageReviewActionOutcome badStage = uc.StageReplacement(logo1, badSvg, "translator");
        Assert.False(badStage.Succeeded);
        Assert.Null(badStage.Item.AfterPreview);

        // 2. Stage valid PNG, confirm, then simulate stale drift -> Apply blocked.
        ImageReviewActionOutcome staged = uc.StageReplacement(logo1, _bluePngPath, "translator");
        Assert.True(staged.Succeeded);
        ImageReviewActionOutcome confirmed = uc.ConfirmReplacement(staged.Item, "translator", session.SourceDocxSha256, logo1.MediaSha256);
        Assert.True(confirmed.Succeeded);

        ImageReviewActionOutcome stale = uc.ValidateFreshness(confirmed.Item, "drifted-source-hash", logo1.MediaSha256, "watch");
        Assert.False(stale.Succeeded);
        Assert.Equal(ImageReviewDisposition.StaleInvalidated, stale.Item.Disposition);

        string staleOut = Path.Combine(_rootDir, "stale-blocked.docx");
        ImageReplaceExecutionResult staleExec = uc.ApplyConfirmedReplacements(new ApplyImageReplacementsRequest(
            session.ProjectId, _sourcePath, staleOut, [stale.Item], "DeltaCAT-Tester"));
        Assert.False(staleExec.PatchResult.Succeeded);
        Assert.Contains(BlockReason.StaleLocator, staleExec.PatchResult.BlockReasons);
        Assert.False(File.Exists(staleOut));

        // 3. Reopen voids confirmation and requires re-confirmation before apply.
        ImageReviewActionOutcome reopened = uc.ReopenItem(confirmed.Item, "translator", "recheck");
        Assert.True(reopened.Succeeded);
        Assert.Equal(ImageReviewDisposition.Reopened, reopened.Item.Disposition);
        Assert.Null(reopened.Item.ApprovalFingerprint);

        string reopenOut = Path.Combine(_rootDir, "reopen-blocked.docx");
        ImageReplaceExecutionResult reopenExec = uc.ApplyConfirmedReplacements(new ApplyImageReplacementsRequest(
            session.ProjectId, _sourcePath, reopenOut, [reopened.Item], "DeltaCAT-Tester"));
        Assert.False(reopenExec.PatchResult.Succeeded);
        Assert.Contains(BlockReason.RequiresManualConfirmation, reopenExec.PatchResult.BlockReasons);
    }

    private void CreateUnsupportedImagesDocx(string outputPath)
    {
        byte[] redBytes = File.ReadAllBytes(_redPngPath);
        byte[] svgBytes = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"/>");

        using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);

        WriteZipText(archive, "[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<Default Extension=\"png\" ContentType=\"image/png\"/>" +
            "<Default Extension=\"svg\" ContentType=\"image/svg+xml\"/>" +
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
            "<Relationship Id=\"rId10\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/vector.svg\"/>" +
            "</Relationships>");

        WriteZipText(archive, "word/document.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
            "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" " +
            "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
            "xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\" " +
            "xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" " +
            "xmlns:dgm=\"http://schemas.openxmlformats.org/drawingml/2006/diagram\" " +
            "xmlns:wpg=\"http://schemas.microsoft.com/office/word/2010/wordprocessingGroup\" " +
            "xmlns:v=\"urn:schemas-microsoft-com:vml\" " +
            "xmlns:o=\"urn:schemas-microsoft-com:office:office\">" +
            "<w:body>" +
            // 1. Linked/external blip
            "<w:p><w:r><w:drawing><wp:inline><wp:extent cx=\"914400\" cy=\"914400\"/><wp:docPr id=\"10\" name=\"LinkedPic\"/>" +
            "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic><pic:nvPicPr><pic:cNvPr id=\"10\" name=\"LinkedPic\"/><pic:cNvPicPr/></pic:nvPicPr>" +
            "<pic:blipFill><a:blip r:link=\"rId9\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
            "<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"914400\" cy=\"914400\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>" +
            "</pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>" +
            // 2. Chart graphic
            "<w:p><w:r><w:drawing><wp:inline><wp:extent cx=\"1828800\" cy=\"914400\"/><wp:docPr id=\"11\" name=\"SalesChart\"/>" +
            "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/chart\"><c:chart r:id=\"rId9\"/></a:graphicData></a:graphic>" +
            "</wp:inline></w:drawing></w:r></w:p>" +
            // 3. SmartArt diagram
            "<w:p><w:r><w:drawing><wp:inline><wp:extent cx=\"1828800\" cy=\"914400\"/><wp:docPr id=\"12\" name=\"OrgDiagram\"/>" +
            "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/diagram\"><dgm:relIds r:dm=\"rId9\"/></a:graphicData></a:graphic>" +
            "</wp:inline></w:drawing></w:r></w:p>" +
            // 4. Grouped drawing
            "<w:p><w:r><w:drawing><wp:inline><wp:extent cx=\"1828800\" cy=\"914400\"/><wp:docPr id=\"13\" name=\"GroupBox\"/>" +
            "<a:graphic><a:graphicData uri=\"http://schemas.microsoft.com/office/word/2010/wordprocessingGroup\"><wpg:wgp><wpg:cNvGrpSpPr/></wpg:wgp></a:graphicData></a:graphic>" +
            "</wp:inline></w:drawing></w:r></w:p>" +
            // 5. Unsupported format (SVG)
            "<w:p><w:r><w:drawing><wp:inline><wp:extent cx=\"914400\" cy=\"914400\"/><wp:docPr id=\"14\" name=\"VectorSvg\"/>" +
            "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic><pic:nvPicPr><pic:cNvPr id=\"14\" name=\"VectorSvg\"/><pic:cNvPicPr/></pic:nvPicPr>" +
            "<pic:blipFill><a:blip r:embed=\"rId10\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
            "<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"914400\" cy=\"914400\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>" +
            "</pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>" +
            // 6. VML legacy w:pict
            "<w:p><w:r><w:pict><v:shape id=\"VmlLegacy1\" alt=\"LegacyVmlLogo\" style=\"width:72pt;height:72pt\"><v:imagedata r:id=\"rId9\"/></v:shape></w:pict></w:r></w:p>" +
            "<w:sectPr/></w:body></w:document>");

        WriteZipBytes(archive, "word/media/image1.png", redBytes);
        WriteZipBytes(archive, "word/media/vector.svg", svgBytes);
    }

    private static void WriteZipText(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private static void WriteZipBytes(ZipArchive archive, string name, byte[] bytes)
    {
        var entry = archive.CreateEntry(name);
        using Stream s = entry.Open();
        s.Write(bytes, 0, bytes.Length);
    }
}
