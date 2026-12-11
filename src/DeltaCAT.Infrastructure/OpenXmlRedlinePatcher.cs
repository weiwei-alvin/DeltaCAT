using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using DeltaCAT.Application;
using DeltaCAT.Domain;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DeltaCAT.Infrastructure;

public sealed class OpenXmlRedlinePatcher(
    IDocxSafetyInspector safetyInspector,
    IFileHasher hasher) : IDocxPatcher
{
    private sealed record TextSegment(
        int Start,
        int End,
        string Text,
        Run? Run,
        bool IsProtected,
        string? ProtectionReason,
        bool HasColorConflict,
        string? ExistingColorHex);

    public PatchExecutionResult ApplyPatches(PatchPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (plan.Mode != OutputMode.Redline)
        {
            return BuildBlocked(plan, string.Empty, [], [], [], [BlockReason.IoError], [$"Unsupported output mode '{plan.Mode}' in P0-003."]);
        }

        string sourceFull = Path.GetFullPath(plan.SourceDocxPath);
        string outputFull = Path.GetFullPath(plan.OutputDocxPath);
        string sourcePreSha = hasher.ComputeSha256(sourceFull);

        Dictionary<string, string> sourcePartHashes = ReadUncompressedEntryHashes(sourceFull);
        List<string> baselineSdkErrors;
        using (var srcStream = new FileStream(sourceFull, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (WordprocessingDocument srcDoc = WordprocessingDocument.Open(srcStream, isEditable: false))
        {
            baselineSdkErrors = ValidateDoc(srcDoc);
        }

        string? outDir = Path.GetDirectoryName(outputFull);
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
        }

        string stagingPath = Path.Combine(
            outDir ?? Path.GetTempPath(),
            $".deltacat-patch-{Guid.NewGuid():N}.docx");

        try
        {
            CopyReadOnly(sourceFull, stagingPath);

            var outcomes = new List<PatchItemOutcome>(
                plan.Patches.Count + plan.InsertBlocks.Count + plan.DeleteBlocks.Count + plan.ReplaceCellPatches.Count + plan.ReplaceImagePatches.Count);
            var blockReasons = new List<BlockReason>();
            var errors = new List<string>();
            bool anyModified = false;
            int insertedBlocks = 0;
            int deletedBlocks = 0;
            int replacedCells = 0;
            int replacedImages = 0;
            var createdMediaUris = new List<string>();
            var deletedTexts = new List<string>();

            using (var stagingStream = new FileStream(stagingPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (WordprocessingDocument doc = WordprocessingDocument.Open(stagingStream, isEditable: true, new OpenSettings { AutoSave = false }))
            {
                Body? body = doc.MainDocumentPart?.Document?.Body;
                if (body is null)
                {
                    return BuildBlocked(plan, sourcePreSha, outcomes, [], baselineSdkErrors, [BlockReason.NotADocx], ["Main document body is missing."]);
                }

                Dictionary<string, Paragraph> paragraphMap = MapBodyParagraphs(body);
                Dictionary<string, int> bodyHashCounts = OpenXmlPatchHelper.CountBodyParagraphTextHashes(body);

                List<ReplaceTextPatch> cellTextPatches = OpenXmlPatchHelper.ConvertCellPatchesToTextPatches(
                    body, plan, outcomes, blockReasons, errors);
                HashSet<Guid> cellPatchIds = cellTextPatches.Select(c => c.PatchId).ToHashSet();
                List<ReplaceTextPatch> allTextPatches = plan.Patches.Concat(cellTextPatches).ToList();

                // Validate all patches before applying any mutation (atomic fail-closed).
                var validatedPatches = new List<(ReplaceTextPatch Patch, Paragraph Paragraph, List<TextSegment> Segments, bool IsNoOp)>();
                var validatedInserts = new List<(InsertBlockPatch Patch, Paragraph Anchor)>();
                var validatedDeletes = new List<(DeleteBlockPatch Patch, Paragraph Target, string FullText)>();
                var deleteTargets = new HashSet<Paragraph>();

                // Check overlapping patch ranges on the same structural path.
                foreach (var group in allTextPatches.GroupBy(p => p.Locator.StructuralPath, StringComparer.Ordinal))
                {
                    var ordered = group.OrderBy(p => p.StartUtf16).ToList();
                    for (int i = 1; i < ordered.Count; i++)
                    {
                        if (ordered[i].StartUtf16 < ordered[i - 1].EndUtf16)
                        {
                            blockReasons.Add(BlockReason.ProtectedBoundaryCrossed);
                            errors.Add($"Overlapping patch ranges on '{group.Key}'.");
                        }
                    }
                }

                foreach (ReplaceTextPatch patch in allTextPatches)
                {
                    if (!string.Equals(patch.Locator.PartUri, "/word/document.xml", StringComparison.OrdinalIgnoreCase))
                    {
                        AddItemBlocked(outcomes, blockReasons, errors, patch, BlockReason.ProtectedBoundaryCrossed,
                            $"Only '/word/document.xml' is patchable in P0-003 (requested '{patch.Locator.PartUri}').");
                        continue;
                    }

                    if (!paragraphMap.TryGetValue(patch.Locator.StructuralPath, out Paragraph? paragraph))
                    {
                        AddItemBlocked(outcomes, blockReasons, errors, patch, BlockReason.StaleLocator,
                            $"Target block '{patch.Locator.StructuralPath}' not found.");
                        continue;
                    }

                    var (fullText, segments, boundaryOffsets) = AnalyzeParagraph(paragraph);
                    string actualTextHash = ComputeStringSha256(fullText);

                    if (!string.Equals(actualTextHash, patch.Locator.ExpectedTextHash, StringComparison.OrdinalIgnoreCase))
                    {
                        AddItemBlocked(outcomes, blockReasons, errors, patch, BlockReason.StaleLocator,
                            $"Text hash mismatch at '{patch.Locator.StructuralPath}': expected={patch.Locator.ExpectedTextHash}, actual={actualTextHash}.");
                        continue;
                    }

                    if (patch.StartUtf16 < 0 || patch.EndUtf16 < patch.StartUtf16 || patch.EndUtf16 > fullText.Length)
                    {
                        AddItemBlocked(outcomes, blockReasons, errors, patch, BlockReason.InvalidUtf16Boundary,
                            $"UTF-16 range [{patch.StartUtf16}, {patch.EndUtf16}) out of bounds for length {fullText.Length}.");
                        continue;
                    }

                    if (IsMidGraphemeOrSurrogate(fullText, patch.StartUtf16) || IsMidGraphemeOrSurrogate(fullText, patch.EndUtf16))
                    {
                        AddItemBlocked(outcomes, blockReasons, errors, patch, BlockReason.InvalidUtf16Boundary,
                            $"Patch boundaries [{patch.StartUtf16}, {patch.EndUtf16}) split a UTF-16 surrogate pair or combining character.");
                        continue;
                    }

                    string actualSlice = fullText[patch.StartUtf16..patch.EndUtf16];
                    if (!string.Equals(actualSlice, patch.ExpectedOriginalSlice, StringComparison.Ordinal))
                    {
                        AddItemBlocked(outcomes, blockReasons, errors, patch, BlockReason.StaleLocator,
                            $"Original slice mismatch at '{patch.Locator.StructuralPath}': expected='{patch.ExpectedOriginalSlice}', actual='{actualSlice}'.");
                        continue;
                    }

                    if (string.Equals(actualSlice, patch.ReplacementText, StringComparison.Ordinal))
                    {
                        outcomes.Add(new PatchItemOutcome(
                            patch.PatchId,
                            patch.Locator.StructuralPath,
                            PatchOperationStatus.NoOp,
                            BlockReason.None,
                            "No-op diff: replacement equals original text; target XML untouched.",
                            TargetXmlModified: false));
                        validatedPatches.Add((patch, paragraph, segments, IsNoOp: true));
                        continue;
                    }

                    // Check boundary crossings (bookmark/field markers inside range or touching protected segments).
                    if (boundaryOffsets.Any(b => b > patch.StartUtf16 && b < patch.EndUtf16))
                    {
                        AddItemBlocked(outcomes, blockReasons, errors, patch, BlockReason.ProtectedBoundaryCrossed,
                            $"Patch [{patch.StartUtf16}, {patch.EndUtf16}) crosses a protected XML boundary (bookmark/field).");
                        continue;
                    }

                    var overlapping = segments
                        .Where(s => s.End > patch.StartUtf16 && s.Start < patch.EndUtf16)
                        .ToList();

                    if (overlapping.Count == 0)
                    {
                        AddItemBlocked(outcomes, blockReasons, errors, patch, BlockReason.ProtectedBoundaryCrossed,
                            "Zero-length or non-run patch target is unsupported.");
                        continue;
                    }

                    TextSegment? prot = overlapping.FirstOrDefault(s => s.IsProtected || s.Run is null);
                    if (prot is not null)
                    {
                        AddItemBlocked(outcomes, blockReasons, errors, patch, BlockReason.ProtectedBoundaryCrossed,
                            $"Patch touches protected boundary '{prot.ProtectionReason}'.");
                        continue;
                    }

                    if (overlapping.Any(s => s.Run!.Parent != overlapping[0].Run!.Parent))
                    {
                        AddItemBlocked(outcomes, blockReasons, errors, patch, BlockReason.ProtectedBoundaryCrossed,
                            "Patch spans across incompatible parent containers.");
                        continue;
                    }

                    if (patch.ConflictPolicy == ColorConflictPolicy.Block &&
                        overlapping.Any(s => s.HasColorConflict))
                    {
                        string colors = string.Join(", ", overlapping.Where(s => s.HasColorConflict).Select(s => s.ExistingColorHex));
                        AddItemBlocked(outcomes, blockReasons, errors, patch, BlockReason.ColorConflict,
                            $"Target span has existing non-default color ({colors}) under strict Block policy.");
                        continue;
                    }

                    validatedPatches.Add((patch, paragraph, segments, IsNoOp: false));
                }

                foreach (DeleteBlockPatch delPatch in plan.DeleteBlocks)
                {
                    var res = OpenXmlPatchHelper.ResolveUniqueBodyParagraph(body, paragraphMap, bodyHashCounts, delPatch.TargetLocator);
                    if (!res.Ok || res.Paragraph is null)
                    {
                        AddBlockOpBlocked(outcomes, blockReasons, errors, delPatch.PatchId, delPatch.TargetLocator.StructuralPath, res.Reason, res.Message);
                        continue;
                    }

                    if (!string.Equals(res.FullText, delPatch.ExpectedText, StringComparison.Ordinal))
                    {
                        AddBlockOpBlocked(outcomes, blockReasons, errors, delPatch.PatchId, delPatch.TargetLocator.StructuralPath, BlockReason.StaleLocator,
                            $"DeleteBlock expected text mismatch at '{delPatch.TargetLocator.StructuralPath}'.");
                        continue;
                    }

                    if (OpenXmlPatchHelper.HasSectionBreak(res.Paragraph))
                    {
                        AddBlockOpBlocked(outcomes, blockReasons, errors, delPatch.PatchId, delPatch.TargetLocator.StructuralPath, BlockReason.SectionBreakProtected,
                            $"Cannot delete paragraph containing section break (w:sectPr) at '{delPatch.TargetLocator.StructuralPath}'.");
                        continue;
                    }

                    if (OpenXmlPatchHelper.HasProtectedBlockElements(res.Paragraph))
                    {
                        AddBlockOpBlocked(outcomes, blockReasons, errors, delPatch.PatchId, delPatch.TargetLocator.StructuralPath, BlockReason.ProtectedBoundaryCrossed,
                            $"Cannot delete paragraph containing protected elements at '{delPatch.TargetLocator.StructuralPath}'.");
                        continue;
                    }

                    if (!deleteTargets.Add(res.Paragraph))
                    {
                        AddBlockOpBlocked(outcomes, blockReasons, errors, delPatch.PatchId, delPatch.TargetLocator.StructuralPath, BlockReason.AmbiguousLocator,
                            $"Duplicate DeleteBlock target '{delPatch.TargetLocator.StructuralPath}'.");
                        continue;
                    }

                    validatedDeletes.Add((delPatch, res.Paragraph, res.FullText));
                }

                foreach (InsertBlockPatch insPatch in plan.InsertBlocks)
                {
                    var res = OpenXmlPatchHelper.ResolveUniqueBodyParagraph(body, paragraphMap, bodyHashCounts, insPatch.AnchorLocator);
                    if (!res.Ok || res.Paragraph is null)
                    {
                        AddBlockOpBlocked(outcomes, blockReasons, errors, insPatch.PatchId, insPatch.AnchorLocator.StructuralPath, res.Reason, res.Message);
                        continue;
                    }

                    if (deleteTargets.Contains(res.Paragraph))
                    {
                        AddBlockOpBlocked(outcomes, blockReasons, errors, insPatch.PatchId, insPatch.AnchorLocator.StructuralPath, BlockReason.ProtectedBoundaryCrossed,
                            $"InsertBlock anchor '{insPatch.AnchorLocator.StructuralPath}' is also marked for deletion.");
                        continue;
                    }

                    if (insPatch.Position == InsertPosition.After && OpenXmlPatchHelper.HasSectionBreak(res.Paragraph))
                    {
                        AddBlockOpBlocked(outcomes, blockReasons, errors, insPatch.PatchId, insPatch.AnchorLocator.StructuralPath, BlockReason.SectionBreakProtected,
                            $"Cannot insert paragraph after section break (w:sectPr) at '{insPatch.AnchorLocator.StructuralPath}'.");
                        continue;
                    }

                    if (OpenXmlPatchHelper.HasProtectedBlockElements(res.Paragraph))
                    {
                        AddBlockOpBlocked(outcomes, blockReasons, errors, insPatch.PatchId, insPatch.AnchorLocator.StructuralPath, BlockReason.ProtectedBoundaryCrossed,
                            $"Anchor paragraph '{insPatch.AnchorLocator.StructuralPath}' contains protected elements.");
                        continue;
                    }

                    validatedInserts.Add((insPatch, res.Paragraph));
                }

                var (_, validatedImages) = OpenXmlPatchHelper.ValidateImagePatches(
                    doc.MainDocumentPart!, body, plan, outcomes, blockReasons, errors);

                if (blockReasons.Count > 0)
                {
                    return BuildBlocked(plan, sourcePreSha, outcomes, [], baselineSdkErrors, blockReasons, errors);
                }

                // Apply non-no-op patches in descending StartUtf16 order per paragraph.
                var toApply = validatedPatches
                    .Where(v => !v.IsNoOp)
                    .OrderByDescending(v => v.Patch.StartUtf16)
                    .ToList();

                if (toApply.Count > 0 || validatedInserts.Count > 0 || validatedDeletes.Count > 0 || validatedImages.Count > 0)
                {
                    foreach (var (patch, paragraph, _, _) in toApply)
                    {
                        // Re-analyze paragraph segments for exact run references when multiple patches share a paragraph.
                        var (_, currentSegments, _) = AnalyzeParagraph(paragraph);
                        ApplySingleRedlinePatch(patch, currentSegments);
                        if (cellPatchIds.Contains(patch.PatchId))
                        {
                            replacedCells++;
                        }
                        outcomes.Add(new PatchItemOutcome(
                            patch.PatchId,
                            patch.Locator.StructuralPath,
                            PatchOperationStatus.Applied,
                            BlockReason.None,
                            "Applied surgical redline replacement.",
                            TargetXmlModified: true));
                    }

                    foreach (var (insPatch, anchor) in validatedInserts)
                    {
                        Paragraph newP = OpenXmlPatchHelper.BuildRedlineInsertedParagraph(anchor, insPatch);
                        if (insPatch.Position == InsertPosition.Before)
                        {
                            body.InsertBefore(newP, anchor);
                        }
                        else
                        {
                            body.InsertAfter(newP, anchor);
                        }
                        insertedBlocks++;
                        outcomes.Add(new PatchItemOutcome(
                            insPatch.PatchId,
                            insPatch.AnchorLocator.StructuralPath,
                            PatchOperationStatus.Applied,
                            BlockReason.None,
                            $"Inserted redline paragraph ({insPatch.Position}).",
                            TargetXmlModified: true));
                    }

                    foreach (var (delPatch, target, fullText) in validatedDeletes)
                    {
                        target.Remove();
                        deletedBlocks++;
                        deletedTexts.Add(fullText);
                        outcomes.Add(new PatchItemOutcome(
                            delPatch.PatchId,
                            delPatch.TargetLocator.StructuralPath,
                            PatchOperationStatus.Applied,
                            BlockReason.None,
                            "Removed deleted paragraph in Redline mode.",
                            TargetXmlModified: true));
                    }

                    if (validatedImages.Count > 0)
                    {
                        createdMediaUris.AddRange(OpenXmlPatchHelper.ApplyValidatedImagePatches(
                            doc.MainDocumentPart!, validatedImages, outcomes));
                        replacedImages = validatedImages.Count;
                    }

                    doc.MainDocumentPart!.Document!.Save();
                    anyModified = true;
                }
            }

            // Re-open read-only to validate SDK compliance and compare uncompressed part hashes.
            SafetyValidationResult safetyAfter = safetyInspector.Inspect(stagingPath);
            if (!safetyAfter.IsSafe)
            {
                return BuildBlocked(plan, sourcePreSha, outcomes, [], baselineSdkErrors, safetyAfter.BlockReasons, safetyAfter.Details);
            }

            List<string> postSdkErrors;
            using (var verifyStream = new FileStream(stagingPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (WordprocessingDocument verifyDoc = WordprocessingDocument.Open(verifyStream, isEditable: false))
            {
                postSdkErrors = ValidateDoc(verifyDoc);
            }

            List<string> newSdkErrors = postSdkErrors.Except(baselineSdkErrors, StringComparer.Ordinal).ToList();
            if (newSdkErrors.Count > 0)
            {
                return BuildBlocked(
                    plan,
                    sourcePreSha,
                    outcomes,
                    [],
                    baselineSdkErrors,
                    [BlockReason.SdkValidationRegression],
                    [$"Patch introduced {newSdkErrors.Count} new OpenXML SDK validation error(s): {string.Join("; ", newSdkErrors)}"]);
            }

            Dictionary<string, string> outputPartHashes = ReadUncompressedEntryHashes(stagingPath);
            List<PartHashComparison> comparisons = ComparePartHashes(sourcePartHashes, outputPartHashes);

            // Enforce non-target part invariance (and total invariance on no-op).
            foreach (PartHashComparison comp in comparisons)
            {
                if (!anyModified && comp.Changed)
                {
                    return BuildBlocked(
                        plan,
                        sourcePreSha,
                        outcomes,
                        comparisons,
                        baselineSdkErrors,
                        [BlockReason.SourceHashDrift],
                        [$"No-op patch unexpectedly modified part '{comp.PartUri}'."]);
                }

                if (anyModified && !IsAllowedRedlineTargetPart(comp.PartUri, createdMediaUris) && comp.Changed)
                {
                    return BuildBlocked(
                        plan,
                        sourcePreSha,
                        outcomes,
                        comparisons,
                        baselineSdkErrors,
                        [BlockReason.SourceHashDrift],
                        [$"Non-target part '{comp.PartUri}' payload hash changed during patching."]);
                }
            }

            File.Move(stagingPath, outputFull, overwrite: true);
            string outputSha = hasher.ComputeSha256(outputFull);
            string sourcePostSha = hasher.ComputeSha256(sourceFull);

            return new PatchExecutionResult(
                Succeeded: true,
                Status: "PASS",
                SourceDocxPath: sourceFull,
                SourcePreSha256: sourcePreSha,
                SourcePostSha256: sourcePostSha,
                OutputDocxPath: outputFull,
                OutputSha256: outputSha,
                AnyTargetXmlModified: anyModified,
                ItemOutcomes: outcomes,
                PartHashes: comparisons,
                BaselineSdkErrors: baselineSdkErrors,
                PostPatchSdkErrors: postSdkErrors,
                NewSdkErrors: newSdkErrors,
                BlockReasons: [],
                Errors: [],
                InsertedBlockCount: insertedBlocks,
                DeletedBlockCount: deletedBlocks,
                DeletedParagraphTexts: deletedTexts,
                ReplacedCellCount: replacedCells,
                ReplacedImageCount: replacedImages,
                CreatedMediaPartUris: createdMediaUris);
        }
        finally
        {
            if (File.Exists(stagingPath))
            {
                try { File.Delete(stagingPath); } catch { }
            }
        }
    }

    private static bool IsAllowedRedlineTargetPart(string partUri, IReadOnlyList<string> createdMediaUris)
    {
        if (string.Equals(partUri, "/word/document.xml", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (createdMediaUris.Count > 0 &&
            (createdMediaUris.Contains(partUri, StringComparer.OrdinalIgnoreCase) ||
             string.Equals(partUri, "/word/_rels/document.xml.rels", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(partUri, "/[Content_Types].xml", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    private static void ApplySingleRedlinePatch(ReplaceTextPatch patch, List<TextSegment> segments)
    {
        List<TextSegment> overlapping = segments
            .Where(s => s.End > patch.StartUtf16 && s.Start < patch.EndUtf16)
            .ToList();

        TextSegment firstSeg = overlapping[0];
        TextSegment lastSeg = overlapping[^1];
        Run firstRun = firstSeg.Run!;
        Run lastRun = lastSeg.Run!;
        OpenXmlElement parent = firstRun.Parent!;

        int prefixLen = patch.StartUtf16 - firstSeg.Start;
        int suffixStartInLast = patch.EndUtf16 - lastSeg.Start;

        var replacementNodes = new List<Run>();

        if (prefixLen > 0)
        {
            string prefixText = firstSeg.Text[..prefixLen];
            replacementNodes.Add(CloneRunWithText(firstRun, prefixText, overrideColorHex: null));
        }

        if (patch.ReplacementText.Length > 0)
        {
            string? targetColorHex = patch.ConflictPolicy == ColorConflictPolicy.PreserveExisting && firstSeg.HasColorConflict
                ? firstSeg.ExistingColorHex
                : "FF0000";

            replacementNodes.Add(CloneRunWithText(firstRun, patch.ReplacementText, targetColorHex));
        }

        if (suffixStartInLast < lastSeg.Text.Length)
        {
            string suffixText = lastSeg.Text[suffixStartInLast..];
            replacementNodes.Add(CloneRunWithText(lastRun, suffixText, overrideColorHex: null));
        }

        // Insert new runs right before firstRun, then remove all overlapped runs.
        foreach (Run newRun in replacementNodes)
        {
            parent.InsertBefore(newRun, firstRun);
        }

        foreach (Run oldRun in overlapping.Select(s => s.Run!).Distinct())
        {
            oldRun.Remove();
        }
    }

    private static Run CloneRunWithText(Run templateRun, string text, string? overrideColorHex)
    {
        var newRun = new Run();
        RunProperties? clonedProps = templateRun.RunProperties is not null
            ? (RunProperties)templateRun.RunProperties.CloneNode(true)
            : null;

        if (overrideColorHex is not null)
        {
            clonedProps ??= new RunProperties();
            clonedProps.Color = new Color { Val = overrideColorHex };
        }

        if (clonedProps is not null && clonedProps.HasChildren)
        {
            newRun.AppendChild(clonedProps);
        }

        var textEl = new Text(text);
        if (NeedsPreserveSpace(text))
        {
            textEl.Space = SpaceProcessingModeValues.Preserve;
        }
        newRun.AppendChild(textEl);
        return newRun;
    }

    private static bool NeedsPreserveSpace(string text) =>
        text.Length > 0 && (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1]));

    private static Dictionary<string, Paragraph> MapBodyParagraphs(Body body)
    {
        var map = new Dictionary<string, Paragraph>(StringComparer.Ordinal);
        int pOrd = 0;
        int tblOrd = 0;

        foreach (OpenXmlElement child in body.ChildElements)
        {
            if (child is Paragraph p)
            {
                pOrd++;
                map[$"/w:document/w:body/w:p[{pOrd}]"] = p;
            }
            else if (child is Table tbl)
            {
                tblOrd++;
                string tblPath = $"/w:document/w:body/w:tbl[{tblOrd}]";
                int rowIdx = 0;
                foreach (TableRow row in tbl.Elements<TableRow>())
                {
                    int colIdx = 0;
                    foreach (TableCell cell in row.Elements<TableCell>())
                    {
                        int cellParaOrd = 0;
                        foreach (Paragraph cp in cell.Elements<Paragraph>())
                        {
                            cellParaOrd++;
                            map[$"{tblPath}/w:tr[{rowIdx + 1}]/w:tc[{colIdx + 1}]/w:p[{cellParaOrd}]"] = cp;
                        }
                        colIdx++;
                    }
                    rowIdx++;
                }
            }
        }

        return map;
    }

    private static (string FullText, List<TextSegment> Segments, List<int> BoundaryOffsets) AnalyzeParagraph(Paragraph paragraph)
    {
        var sb = new StringBuilder();
        var segments = new List<TextSegment>();
        var boundaryOffsets = new List<int>();
        var activeBookmarks = new HashSet<string>(StringComparer.Ordinal);
        bool inComplexField = false;

        Walk(paragraph, protectedContext: null);
        return (sb.ToString(), segments, boundaryOffsets);

        void Walk(OpenXmlElement parent, string? protectedContext)
        {
            foreach (OpenXmlElement el in parent.ChildElements)
            {
                if (el is ParagraphProperties)
                {
                    continue;
                }

                if (el is BookmarkStart bmStart)
                {
                    boundaryOffsets.Add(sb.Length);
                    if (bmStart.Id?.Value is string id)
                    {
                        activeBookmarks.Add(id);
                    }
                    continue;
                }

                if (el is BookmarkEnd bmEnd)
                {
                    boundaryOffsets.Add(sb.Length);
                    if (bmEnd.Id?.Value is string id)
                    {
                        activeBookmarks.Remove(id);
                    }
                    continue;
                }

                if (el is Run run)
                {
                    if (run.Descendants<FieldChar>().FirstOrDefault() is FieldChar fldChar)
                    {
                        boundaryOffsets.Add(sb.Length);
                        if (fldChar.FieldCharType?.Value == FieldCharValues.Begin)
                        {
                            inComplexField = true;
                        }
                        else if (fldChar.FieldCharType?.Value == FieldCharValues.End)
                        {
                            inComplexField = false;
                        }
                    }

                    bool hasSpecialChildren = run.ChildElements.Any(c =>
                        c is not RunProperties && c is not Text);
                    bool isProtected =
                        protectedContext is not null ||
                        activeBookmarks.Count > 0 ||
                        inComplexField ||
                        hasSpecialChildren;

                    string? protReason = protectedContext ??
                        (activeBookmarks.Count > 0 ? "bookmark" :
                         inComplexField ? "field" :
                         hasSpecialChildren ? "non-text-run-child" : null);

                    int start = sb.Length;
                    AppendRunText(run, sb);
                    int end = sb.Length;

                    string runText = sb.ToString(start, end - start);
                    var (hasConflict, colorHex) = CheckColorConflict(run.RunProperties);

                    segments.Add(new TextSegment(
                        start,
                        end,
                        runText,
                        run,
                        isProtected,
                        protReason,
                        hasConflict,
                        colorHex));
                    continue;
                }

                string? nextContext = el.LocalName switch
                {
                    "hyperlink" => "hyperlink",
                    "fldSimple" => "fldSimple",
                    "ins" => "ins",
                    "del" => "del",
                    "moveFrom" => "moveFrom",
                    "moveTo" => "moveTo",
                    "sdt" => "sdt",
                    _ => protectedContext
                };

                if (nextContext is not null && protectedContext is null)
                {
                    boundaryOffsets.Add(sb.Length);
                }

                Walk(el, nextContext);

                if (nextContext is not null && protectedContext is null)
                {
                    boundaryOffsets.Add(sb.Length);
                }
            }
        }
    }

    private static void AppendRunText(Run run, StringBuilder sb)
    {
        foreach (OpenXmlElement child in run.ChildElements)
        {
            switch (child)
            {
                case Text t:
                    sb.Append(t.Text);
                    break;
                case DeletedText dt:
                    sb.Append(dt.Text);
                    break;
                case TabChar:
                    sb.Append('\t');
                    break;
                case Break or CarriageReturn:
                    sb.Append('\n');
                    break;
                case NoBreakHyphen:
                    sb.Append('-');
                    break;
            }
        }
    }

    private static (bool HasConflict, string? ColorHex) CheckColorConflict(RunProperties? rPr)
    {
        Color? color = rPr?.Color;
        if (color is null)
        {
            return (false, null);
        }

        string? val = color.Val?.Value;
        if (color.ThemeColor is not null)
        {
            return (true, val ?? $"theme:{color.ThemeColor.Value}");
        }

        if (!string.IsNullOrWhiteSpace(val) &&
            !string.Equals(val, "auto", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(val, "000000", StringComparison.OrdinalIgnoreCase))
        {
            return (true, val);
        }

        return (false, val);
    }

    private static bool IsMidGraphemeOrSurrogate(string text, int index)
    {
        if (index <= 0 || index >= text.Length)
        {
            return false;
        }

        if (char.IsLowSurrogate(text[index]) && char.IsHighSurrogate(text[index - 1]))
        {
            return true;
        }

        UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(text, index);
        return cat is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.EnclosingMark;
    }

    private static List<string> ValidateDoc(WordprocessingDocument doc) =>
        new OpenXmlValidator()
            .Validate(doc)
            .Select(e => $"{e.Path?.XPath ?? "/"}: {e.Description}")
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static Dictionary<string, string> ReadUncompressedEntryHashes(string filePath)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            using Stream s = entry.Open();
            string sha = Convert.ToHexStringLower(SHA256.HashData(s));
            string normalized = "/" + entry.FullName.Replace('\\', '/').TrimStart('/');
            result[normalized] = sha;
        }

        return result;
    }

    private static List<PartHashComparison> ComparePartHashes(
        Dictionary<string, string> source,
        Dictionary<string, string> output)
    {
        var allUris = source.Keys.Union(output.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(u => u, StringComparer.OrdinalIgnoreCase);

        var list = new List<PartHashComparison>();
        foreach (string uri in allUris)
        {
            source.TryGetValue(uri, out string? srcHash);
            output.TryGetValue(uri, out string? outHash);
            srcHash ??= string.Empty;
            outHash ??= string.Empty;
            list.Add(new PartHashComparison(
                uri,
                srcHash,
                outHash,
                !string.Equals(srcHash, outHash, StringComparison.Ordinal)));
        }

        return list;
    }

    private static void CopyReadOnly(string sourcePath, string destinationPath)
    {
        using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
    }

    private static string ComputeStringSha256(string input) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));

    private static void AddBlockOpBlocked(
        List<PatchItemOutcome> outcomes,
        List<BlockReason> reasons,
        List<string> errors,
        Guid patchId,
        string structuralPath,
        BlockReason reason,
        string message)
    {
        reasons.Add(reason);
        errors.Add(message);
        outcomes.Add(new PatchItemOutcome(
            patchId,
            structuralPath,
            PatchOperationStatus.Blocked,
            reason,
            message,
            TargetXmlModified: false));
    }

    private static void AddItemBlocked(
        List<PatchItemOutcome> outcomes,
        List<BlockReason> reasons,
        List<string> errors,
        ReplaceTextPatch patch,
        BlockReason reason,
        string message)
    {
        reasons.Add(reason);
        errors.Add(message);
        outcomes.Add(new PatchItemOutcome(
            patch.PatchId,
            patch.Locator.StructuralPath,
            PatchOperationStatus.Blocked,
            reason,
            message,
            TargetXmlModified: false));
    }

    private static PatchExecutionResult BuildBlocked(
        PatchPlan plan,
        string sourcePreSha,
        IReadOnlyList<PatchItemOutcome> outcomes,
        IReadOnlyList<PartHashComparison> partHashes,
        IReadOnlyList<string> baselineSdkErrors,
        IEnumerable<BlockReason> reasons,
        IEnumerable<string> errors) =>
        new(
            Succeeded: false,
            Status: "BLOCKED",
            SourceDocxPath: plan.SourceDocxPath,
            SourcePreSha256: sourcePreSha,
            SourcePostSha256: sourcePreSha,
            OutputDocxPath: null,
            OutputSha256: null,
            AnyTargetXmlModified: false,
            ItemOutcomes: outcomes,
            PartHashes: partHashes,
            BaselineSdkErrors: baselineSdkErrors,
            PostPatchSdkErrors: [],
            NewSdkErrors: [],
            BlockReasons: reasons.Distinct().ToArray(),
            Errors: errors.Distinct().ToArray());
}
