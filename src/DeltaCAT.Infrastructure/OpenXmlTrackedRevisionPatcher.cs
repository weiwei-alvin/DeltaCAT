using DeltaCAT.Application;
using DeltaCAT.Domain;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DeltaCAT.Infrastructure;

public sealed class OpenXmlTrackedRevisionPatcher(
    IDocxSafetyInspector safetyInspector,
    IFileHasher hasher) : IDocxPatcher
{
    public PatchExecutionResult ApplyPatches(PatchPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (plan.Mode != OutputMode.TrackRevisions)
        {
            return BuildBlocked(plan, string.Empty, [], [], [], [BlockReason.IoError], [$"Unsupported output mode '{plan.Mode}' for tracked revision patcher."]);
        }

        string sourceFull = Path.GetFullPath(plan.SourceDocxPath);
        string outputFull = Path.GetFullPath(plan.OutputDocxPath);
        string sourcePreSha = hasher.ComputeSha256(sourceFull);

        Dictionary<string, string> sourcePartHashes = OpenXmlPatchHelper.ReadUncompressedEntryHashes(sourceFull);
        List<string> baselineSdkErrors;
        using (var srcStream = new FileStream(sourceFull, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (WordprocessingDocument srcDoc = WordprocessingDocument.Open(srcStream, isEditable: false))
        {
            baselineSdkErrors = OpenXmlPatchHelper.ValidateDoc(srcDoc);
        }

        string? outDir = Path.GetDirectoryName(outputFull);
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
        }

        string stagingPath = Path.Combine(
            outDir ?? Path.GetTempPath(),
            $".deltacat-track-{Guid.NewGuid():N}.docx");

        try
        {
            OpenXmlPatchHelper.CopyReadOnly(sourceFull, stagingPath);

            var outcomes = new List<PatchItemOutcome>(
                plan.Patches.Count + plan.InsertBlocks.Count + plan.DeleteBlocks.Count + plan.ReplaceCellPatches.Count + plan.ReplaceImagePatches.Count);
            var blockReasons = new List<BlockReason>();
            var errors = new List<string>();
            bool anyModified = false;
            bool settingsCreated = false;
            bool trackSettingEnabled = false;
            int emittedInsertions = 0;
            int emittedDeletions = 0;
            int insertedBlocks = 0;
            int deletedBlocks = 0;
            int replacedCells = 0;
            int replacedImages = 0;
            var createdMediaUris = new List<string>();
            var deletedTexts = new List<string>();

            using (var stagingStream = new FileStream(stagingPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (WordprocessingDocument doc = WordprocessingDocument.Open(stagingStream, isEditable: true, new OpenSettings { AutoSave = false }))
            {
                MainDocumentPart? mainPart = doc.MainDocumentPart;
                Body? body = mainPart?.Document?.Body;
                if (mainPart is null || body is null)
                {
                    return BuildBlocked(plan, sourcePreSha, outcomes, [], baselineSdkErrors, [BlockReason.NotADocx], ["Main document body is missing."]);
                }

                // 1. Check pre-existing revisions across body (never silently accept!).
                var (hasUnsupportedComplex, hasSimpleRevisions, maxExistingId) = InspectExistingRevisions(body);
                if (hasUnsupportedComplex)
                {
                    return BuildBlocked(
                        plan,
                        sourcePreSha,
                        outcomes,
                        [],
                        baselineSdkErrors,
                        [BlockReason.UnsupportedRevision],
                        ["Source DOCX contains unsupported complex revisions (move/formatting/paragraph-mark); blocked."]);
                }

                if (hasSimpleRevisions)
                {
                    bool allowed = plan.PreExistingPolicy == PreExistingRevisionPolicy.KeepAndLayer ||
                                   (plan.PreExistingPolicy == PreExistingRevisionPolicy.RequireBaseline && plan.BaselineRevisionAcknowledged);
                    if (!allowed)
                    {
                        return BuildBlocked(
                            plan,
                            sourcePreSha,
                            outcomes,
                            [],
                            baselineSdkErrors,
                            [BlockReason.PreExistingRevisionsRequireBaseline],
                            ["Source DOCX already contains tracked revisions; explicit baseline acknowledgement or KeepAndLayer policy is required."]);
                    }
                }

                Dictionary<string, Paragraph> paragraphMap = OpenXmlPatchHelper.MapBodyParagraphs(body);
                Dictionary<string, int> bodyHashCounts = OpenXmlPatchHelper.CountBodyParagraphTextHashes(body);
                List<ReplaceTextPatch> cellTextPatches = OpenXmlPatchHelper.ConvertCellPatchesToTextPatches(
                    body, plan, outcomes, blockReasons, errors);
                HashSet<Guid> cellPatchIds = cellTextPatches.Select(c => c.PatchId).ToHashSet();
                List<ReplaceTextPatch> allTextPatches = plan.Patches.Concat(cellTextPatches).ToList();

                var validated = new List<(ReplaceTextPatch Patch, Paragraph Paragraph, bool IsNoOp)>();
                var validatedInserts = new List<(InsertBlockPatch Patch, Paragraph Anchor)>();
                var validatedDeletes = new List<(DeleteBlockPatch Patch, Paragraph Target, string FullText)>();
                var deleteTargets = new HashSet<Paragraph>();

                // Check overlapping patches on same structural path.
                foreach (var group in allTextPatches.GroupBy(p => p.Locator.StructuralPath, StringComparer.Ordinal))
                {
                    var ordered = group.OrderBy(p => p.StartUtf16).ThenBy(p => p.EndUtf16).ToList();
                    for (int i = 1; i < ordered.Count; i++)
                    {
                        bool overlaps = ordered[i].StartUtf16 < ordered[i - 1].EndUtf16 ||
                                        (ordered[i].StartUtf16 == ordered[i - 1].StartUtf16 &&
                                         ordered[i].EndUtf16 == ordered[i - 1].EndUtf16);
                        if (overlaps)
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
                            $"Only '/word/document.xml' is patchable in P0-004 (requested '{patch.Locator.PartUri}').");
                        continue;
                    }

                    if (!paragraphMap.TryGetValue(patch.Locator.StructuralPath, out Paragraph? paragraph))
                    {
                        AddItemBlocked(outcomes, blockReasons, errors, patch, BlockReason.StaleLocator,
                            $"Target block '{patch.Locator.StructuralPath}' not found.");
                        continue;
                    }

                    var (fullText, segments, boundaryOffsets) = OpenXmlPatchHelper.AnalyzeParagraph(paragraph);
                    string actualTextHash = OpenXmlPatchHelper.ComputeStringSha256(fullText);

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

                    if (OpenXmlPatchHelper.IsMidGraphemeOrSurrogate(fullText, patch.StartUtf16) ||
                        OpenXmlPatchHelper.IsMidGraphemeOrSurrogate(fullText, patch.EndUtf16))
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
                            "No-op diff: replacement equals original text; no tracked revision emitted.",
                            TargetXmlModified: false));
                        validated.Add((patch, paragraph, IsNoOp: true));
                        continue;
                    }

                    if (boundaryOffsets.Any(b => b > patch.StartUtf16 && b < patch.EndUtf16))
                    {
                        AddItemBlocked(outcomes, blockReasons, errors, patch, BlockReason.ProtectedBoundaryCrossed,
                            $"Patch [{patch.StartUtf16}, {patch.EndUtf16}) crosses a protected XML boundary (bookmark/field).");
                        continue;
                    }

                    bool isZeroWidthInsert = patch.StartUtf16 == patch.EndUtf16;
                    List<PatchTextSegment> targetSegs = isZeroWidthInsert
                        ? segments.Where(s => s.Start <= patch.StartUtf16 && patch.StartUtf16 <= s.End && s.Run is not null).Take(1).ToList()
                        : segments.Where(s => s.End > patch.StartUtf16 && s.Start < patch.EndUtf16).ToList();

                    if (targetSegs.Count == 0)
                    {
                        AddItemBlocked(outcomes, blockReasons, errors, patch, BlockReason.ProtectedBoundaryCrossed,
                            "Target offset does not map to a patchable run.");
                        continue;
                    }

                    PatchTextSegment? prot = targetSegs.FirstOrDefault(s => s.IsProtected || s.Run is null);
                    if (prot is not null)
                    {
                        AddItemBlocked(outcomes, blockReasons, errors, patch, BlockReason.ProtectedBoundaryCrossed,
                            $"Patch touches protected boundary '{prot.ProtectionReason}'.");
                        continue;
                    }

                    if (targetSegs.Any(s => s.Run!.Parent != targetSegs[0].Run!.Parent))
                    {
                        AddItemBlocked(outcomes, blockReasons, errors, patch, BlockReason.ProtectedBoundaryCrossed,
                            "Patch spans across incompatible parent containers.");
                        continue;
                    }

                    validated.Add((patch, paragraph, IsNoOp: false));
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

                    if (OpenXmlPatchHelper.HasSectionBreak(res.Paragraph) ||
                        res.Paragraph.NextSibling() is SectionProperties)
                    {
                        AddBlockOpBlocked(outcomes, blockReasons, errors, delPatch.PatchId, delPatch.TargetLocator.StructuralPath, BlockReason.SectionBreakProtected,
                            $"Cannot delete paragraph carrying or terminating section properties (w:sectPr) at '{delPatch.TargetLocator.StructuralPath}'.");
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
                    mainPart, body, plan, outcomes, blockReasons, errors);

                if (blockReasons.Count > 0)
                {
                    return BuildBlocked(plan, sourcePreSha, outcomes, [], baselineSdkErrors, blockReasons, errors);
                }

                var toApply = validated
                    .Where(v => !v.IsNoOp)
                    .OrderByDescending(v => v.Patch.StartUtf16)
                    .ThenByDescending(v => v.Patch.EndUtf16)
                    .ToList();

                if (toApply.Count > 0 || validatedInserts.Count > 0 || validatedDeletes.Count > 0 || validatedImages.Count > 0)
                {
                    int nextRevId = Math.Max(1, maxExistingId + 1);
                    string author = string.IsNullOrWhiteSpace(plan.RevisionAuthor) ? "DeltaCAT" : plan.RevisionAuthor.Trim();
                    DateTime revDateUtc = (plan.RevisionTimestampUtc ?? DateTimeOffset.UtcNow).UtcDateTime;

                    foreach (var (patch, paragraph, _) in toApply)
                    {
                        var (_, currentSegments, _) = OpenXmlPatchHelper.AnalyzeParagraph(paragraph);
                        var (insCount, delCount) = ApplyTrackedPatch(
                            patch,
                            currentSegments,
                            author,
                            revDateUtc,
                            ref nextRevId);
                        emittedInsertions += insCount;
                        emittedDeletions += delCount;
                        if (cellPatchIds.Contains(patch.PatchId))
                        {
                            replacedCells++;
                        }

                        outcomes.Add(new PatchItemOutcome(
                            patch.PatchId,
                            patch.Locator.StructuralPath,
                            PatchOperationStatus.Applied,
                            BlockReason.None,
                            $"Emitted tracked revision(s): ins={insCount}, del={delCount}.",
                            TargetXmlModified: true));
                    }

                    foreach (var (insPatch, anchor) in validatedInserts)
                    {
                        bool isAfterTerminalParagraph =
                            insPatch.Position == InsertPosition.After &&
                            anchor.NextSibling() is SectionProperties;

                        Paragraph newP = OpenXmlPatchHelper.BuildTrackedInsertedParagraph(
                            anchor,
                            insPatch,
                            author,
                            revDateUtc,
                            ref nextRevId,
                            markPrecedingParagraphBreakInstead: isAfterTerminalParagraph);

                        if (insPatch.Position == InsertPosition.Before)
                        {
                            body.InsertBefore(newP, anchor);
                        }
                        else
                        {
                            body.InsertAfter(newP, anchor);
                        }

                        emittedInsertions++;
                        insertedBlocks++;
                        outcomes.Add(new PatchItemOutcome(
                            insPatch.PatchId,
                            insPatch.AnchorLocator.StructuralPath,
                            PatchOperationStatus.Applied,
                            BlockReason.None,
                            $"Inserted tracked paragraph ({insPatch.Position}).",
                            TargetXmlModified: true));
                    }

                    foreach (var (delPatch, target, fullText) in validatedDeletes)
                    {
                        OpenXmlPatchHelper.MarkParagraphDeletedTracked(
                            target,
                            author,
                            revDateUtc,
                            ref nextRevId);

                        emittedDeletions++;
                        deletedBlocks++;
                        deletedTexts.Add(fullText);
                        outcomes.Add(new PatchItemOutcome(
                            delPatch.PatchId,
                            delPatch.TargetLocator.StructuralPath,
                            PatchOperationStatus.Applied,
                            BlockReason.None,
                            "Marked paragraph deleted with w:pPr/w:rPr/w:del and w:del/w:r/w:delText.",
                            TargetXmlModified: true));
                    }

                    if (validatedImages.Count > 0)
                    {
                        createdMediaUris.AddRange(OpenXmlPatchHelper.ApplyValidatedImagePatches(
                            mainPart, validatedImages, outcomes));
                        replacedImages = validatedImages.Count;
                    }

                    if ((toApply.Count > 0 || validatedInserts.Count > 0 || validatedDeletes.Count > 0) &&
                        emittedInsertions + emittedDeletions == 0)
                    {
                        return BuildBlocked(
                            plan,
                            sourcePreSha,
                            outcomes,
                            [],
                            baselineSdkErrors,
                            [BlockReason.TrackRevisionsMissingChanges],
                            ["TrackRevisions mode requires actual w:ins/w:del elements for non-no-op text/block changes."]);
                    }

                    if (toApply.Count > 0 || validatedInserts.Count > 0 || validatedDeletes.Count > 0)
                    {
                        settingsCreated = EnsureTrackRevisionsSettingEnabled(mainPart);
                        trackSettingEnabled = true;
                    }
                    mainPart.Document!.Save();
                    anyModified = true;
                }
            }

            SafetyValidationResult safetyAfter = safetyInspector.Inspect(stagingPath);
            if (!safetyAfter.IsSafe)
            {
                return BuildBlocked(plan, sourcePreSha, outcomes, [], baselineSdkErrors, safetyAfter.BlockReasons, safetyAfter.Details);
            }

            List<string> postSdkErrors;
            using (var verifyStream = new FileStream(stagingPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (WordprocessingDocument verifyDoc = WordprocessingDocument.Open(verifyStream, isEditable: false))
            {
                postSdkErrors = OpenXmlPatchHelper.ValidateDoc(verifyDoc);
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
                    [$"Tracked patch introduced {newSdkErrors.Count} new OpenXML SDK validation error(s): {string.Join("; ", newSdkErrors)}"]);
            }

            Dictionary<string, string> outputPartHashes = OpenXmlPatchHelper.ReadUncompressedEntryHashes(stagingPath);
            List<PartHashComparison> comparisons = OpenXmlPatchHelper.ComparePartHashes(sourcePartHashes, outputPartHashes);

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

                if (anyModified && comp.Changed && !IsAllowedTrackedTargetPart(comp.PartUri, settingsCreated, createdMediaUris))
                {
                    return BuildBlocked(
                        plan,
                        sourcePreSha,
                        outcomes,
                        comparisons,
                        baselineSdkErrors,
                        [BlockReason.SourceHashDrift],
                        [$"Non-target part '{comp.PartUri}' payload hash changed during tracked patching."]);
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
                EmittedInsertionCount: emittedInsertions,
                EmittedDeletionCount: emittedDeletions,
                TrackRevisionsSettingEnabled: trackSettingEnabled,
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

    private static bool IsAllowedTrackedTargetPart(string partUri, bool settingsCreated, IReadOnlyList<string> createdMediaUris)
    {
        if (string.Equals(partUri, "/word/document.xml", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(partUri, "/word/settings.xml", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (createdMediaUris.Contains(partUri, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        if ((settingsCreated || createdMediaUris.Count > 0) &&
            (string.Equals(partUri, "/word/_rels/document.xml.rels", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(partUri, "/[Content_Types].xml", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    private static bool EnsureTrackRevisionsSettingEnabled(MainDocumentPart mainPart)
    {
        bool created = false;
        DocumentSettingsPart? settingsPart = mainPart.DocumentSettingsPart;
        if (settingsPart is null)
        {
            settingsPart = mainPart.AddNewPart<DocumentSettingsPart>();
            settingsPart.Settings = new Settings();
            created = true;
        }

        settingsPart.Settings ??= new Settings();
        if (settingsPart.Settings.GetFirstChild<TrackRevisions>() is null)
        {
            // CT_Settings is a strict sequence: trackRevisions follows
            // revisionView and precedes doNotTrackMoves. Prepending it
            // before w:zoom etc. fails SDK validation on real documents.
            var trackRevisions = new TrackRevisions();
            OpenXmlElement? before = settingsPart.Settings.ChildElements.FirstOrDefault(e =>
                e.LocalName is "doNotTrackMoves" or "doNotTrackFormatting" or "documentProtection"
                    or "autoFormatOverride" or "styleLockTheme" or "styleLockQFSet" or "defaultTabStop"
                    or "autoHyphenation" or "consecutiveHyphenLimit" or "hyphenationZone"
                    or "doNotHyphenateCaps" or "showEnvelope" or "summaryLength" or "clickAndTypeStyle"
                    or "defaultTableStyle" or "evenAndOddHeaders" or "bookFoldRevPrinting"
                    or "bookFoldPrinting" or "bookFoldPrintingSheets" or "drawingGridHorizontalSpacing"
                    or "drawingGridVerticalSpacing" or "displayHorizontalDrawingGridEvery"
                    or "displayVerticalDrawingGridEvery" or "doNotUseMarginsForDrawingGridOrigin"
                    or "drawingGridHorizontalOrigin" or "drawingGridVerticalOrigin"
                    or "doNotShadeFormData" or "noPunctuationKerning" or "characterSpacingControl"
                    or "printTwoOnOne" or "strictFirstAndLastChars" or "noLineBreaksAfter"
                    or "noLineBreaksBefore" or "savePreviewPicture" or "doNotValidateAgainstSchema"
                    or "saveInvalidXml" or "ignoreMixedContent" or "alwaysShowPlaceholderText"
                    or "doNotDemarcateInvalidXml" or "saveXmlDataOnly" or "useXSLTWhenSaving"
                    or "showXmlTags" or "alwaysMergeEmptyNamespace" or "updateFields" or "hdrShapeDefaults"
                    or "footnotePr" or "endnotePr" or "compat" or "docVars" or "rsids" or "mathPr"
                    or "attachedSchema" or "themeFontLang" or "clrSchemeMapping" or "doNotIncludeSubdocsInStats"
                    or "doNotAutoCompressPictures" or "forceUpgrade" or "captions" or "readModeInkLockDown"
                    or "smartTagType" or "sl" or "schemaLibrary" or "shapeDefaults" or "decimalSymbol"
                    or "listSeparator");
            if (before is not null)
            {
                settingsPart.Settings.InsertBefore(trackRevisions, before);
            }
            else
            {
                settingsPart.Settings.AppendChild(trackRevisions);
            }
        }

        settingsPart.Settings.Save();
        return created;
    }

    private static (bool HasUnsupportedComplex, bool HasSimpleRevisions, int MaxExistingId) InspectExistingRevisions(Body body)
    {
        bool hasUnsupported = false;
        bool hasSimple = false;
        int maxId = 0;

        foreach (OpenXmlElement el in body.Descendants())
        {
            switch (el.LocalName)
            {
                case "ins":
                case "del":
                    if (el.Parent is ParagraphMarkRunProperties)
                    {
                        hasUnsupported = true;
                    }
                    else
                    {
                        hasSimple = true;
                    }
                    if (int.TryParse(el.GetAttribute("id", el.NamespaceUri).Value, out int idVal) ||
                        TryGetRevisionId(el, out idVal))
                    {
                        maxId = Math.Max(maxId, idVal);
                    }
                    break;

                case "moveFrom":
                case "moveTo":
                case "moveFromRangeStart":
                case "moveToRangeStart":
                case "rPrChange":
                case "pPrChange":
                case "tblPrChange":
                case "trPrChange":
                case "tcPrChange":
                case "tblGridChange":
                    hasUnsupported = true;
                    break;

                case "sectPrChange":
                    // Page-setup only (ADR-008/ADR-009): preserved untouched
                    // in the output, never silently accepted, and not a
                    // reason to block patching old_en. Its revision id is
                    // still reserved so emitted revisions cannot reuse it.
                    if (TryGetRevisionId(el, out int sectId))
                    {
                        maxId = Math.Max(maxId, sectId);
                    }
                    break;
            }
        }

        return (hasUnsupported, hasSimple, maxId);
    }

    private static bool TryGetRevisionId(OpenXmlElement el, out int id)
    {
        foreach (OpenXmlAttribute attr in el.GetAttributes())
        {
            if (string.Equals(attr.LocalName, "id", StringComparison.Ordinal) &&
                int.TryParse(attr.Value, out id))
            {
                return true;
            }
        }
        id = 0;
        return false;
    }

    private static (int InsertedCount, int DeletedCount) ApplyTrackedPatch(
        ReplaceTextPatch patch,
        List<PatchTextSegment> segments,
        string author,
        DateTime revDateUtc,
        ref int nextRevId)
    {
        if (patch.StartUtf16 == patch.EndUtf16)
        {
            // Zero-width pure insertion.
            PatchTextSegment seg = segments.First(s => s.Start <= patch.StartUtf16 && patch.StartUtf16 <= s.End && s.Run is not null);
            Run targetRun = seg.Run!;
            OpenXmlElement parent = targetRun.Parent!;

            var insNode = BuildInsertedRun(nextRevId++, author, revDateUtc, targetRun, patch.ReplacementText);

            if (patch.StartUtf16 == seg.Start)
            {
                parent.InsertBefore(insNode, targetRun);
            }
            else if (patch.StartUtf16 == seg.End)
            {
                parent.InsertAfter(insNode, targetRun);
            }
            else
            {
                int splitOffset = patch.StartUtf16 - seg.Start;
                Run prefix = CloneRunWithText(targetRun, seg.Text[..splitOffset]);
                Run suffix = CloneRunWithText(targetRun, seg.Text[splitOffset..]);
                parent.InsertBefore(prefix, targetRun);
                parent.InsertBefore(insNode, targetRun);
                parent.InsertBefore(suffix, targetRun);
                targetRun.Remove();
            }

            return (1, 0);
        }

        List<PatchTextSegment> overlapping = segments
            .Where(s => s.End > patch.StartUtf16 && s.Start < patch.EndUtf16)
            .ToList();

        PatchTextSegment firstSeg = overlapping[0];
        PatchTextSegment lastSeg = overlapping[^1];
        Run firstRun = firstSeg.Run!;
        Run lastRun = lastSeg.Run!;
        OpenXmlElement container = firstRun.Parent!;

        int prefixLen = patch.StartUtf16 - firstSeg.Start;
        int suffixStartInLast = patch.EndUtf16 - lastSeg.Start;

        var nodesToInsert = new List<OpenXmlElement>();

        if (prefixLen > 0)
        {
            nodesToInsert.Add(CloneRunWithText(firstRun, firstSeg.Text[..prefixLen]));
        }

        var delRun = new DeletedRun
        {
            Id = (nextRevId++).ToString(),
            Author = author,
            Date = revDateUtc
        };

        foreach (PatchTextSegment seg in overlapping)
        {
            int segSliceStart = Math.Max(0, patch.StartUtf16 - seg.Start);
            int segSliceEnd = Math.Min(seg.Text.Length, patch.EndUtf16 - seg.Start);
            string deletedChunk = seg.Text[segSliceStart..segSliceEnd];
            if (deletedChunk.Length > 0)
            {
                delRun.AppendChild(CloneRunWithDeletedText(seg.Run!, deletedChunk));
            }
        }
        nodesToInsert.Add(delRun);

        int insCount = 0;
        if (patch.ReplacementText.Length > 0)
        {
            nodesToInsert.Add(BuildInsertedRun(nextRevId++, author, revDateUtc, firstRun, patch.ReplacementText));
            insCount = 1;
        }

        if (suffixStartInLast < lastSeg.Text.Length)
        {
            nodesToInsert.Add(CloneRunWithText(lastRun, lastSeg.Text[suffixStartInLast..]));
        }

        foreach (OpenXmlElement node in nodesToInsert)
        {
            container.InsertBefore(node, firstRun);
        }

        foreach (Run oldRun in overlapping.Select(s => s.Run!).Distinct())
        {
            oldRun.Remove();
        }

        return (insCount, 1);
    }

    private static InsertedRun BuildInsertedRun(
        int revId,
        string author,
        DateTime revDateUtc,
        Run templateRun,
        string replacementText)
    {
        var ins = new InsertedRun
        {
            Id = revId.ToString(),
            Author = author,
            Date = revDateUtc
        };
        ins.AppendChild(CloneRunWithText(templateRun, replacementText));
        return ins;
    }

    private static Run CloneRunWithText(Run templateRun, string text)
    {
        var newRun = new Run();
        if (templateRun.RunProperties is not null && templateRun.RunProperties.HasChildren)
        {
            newRun.AppendChild((RunProperties)templateRun.RunProperties.CloneNode(true));
        }

        var t = new Text(text);
        if (OpenXmlPatchHelper.NeedsPreserveSpace(text))
        {
            t.Space = SpaceProcessingModeValues.Preserve;
        }
        newRun.AppendChild(t);
        return newRun;
    }

    private static Run CloneRunWithDeletedText(Run templateRun, string text)
    {
        var newRun = new Run();
        if (templateRun.RunProperties is not null && templateRun.RunProperties.HasChildren)
        {
            newRun.AppendChild((RunProperties)templateRun.RunProperties.CloneNode(true));
        }

        var dt = new DeletedText(text);
        if (OpenXmlPatchHelper.NeedsPreserveSpace(text))
        {
            dt.Space = SpaceProcessingModeValues.Preserve;
        }
        newRun.AppendChild(dt);
        return newRun;
    }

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
