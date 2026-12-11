using DeltaCAT.Domain;

namespace DeltaCAT.Application;

public sealed record CompareAndAlignRequest(
    string? OldZhPath,
    string NewZhPath,
    string OldEnPath,
    string? ComparisonPath = null,
    IReadOnlyList<string>? ExcludeSectionPatterns = null,
    double AutoReadyConfidenceThreshold = 0.85);

public sealed class CrossLanguageAlignmentUseCase(
    IFileHasher hasher,
    IDocxSafetyInspector safetyInspector,
    IDocxInventoryReader inventoryReader,
    IRevisionProjector revisionProjector)
{
    private sealed record IndexedBlock(
        DiffBlockRef Ref,
        bool IsExcluded);

    public AlignmentReport CompareAndAlign(CompareAndAlignRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        Guid reportId = Guid.NewGuid();
        IReadOnlyList<string> excludes = request.ExcludeSectionPatterns ?? [];
        var globalReasons = new List<BlockReason>();
        var warnings = new List<string>();

        string newZhFull = Path.GetFullPath(request.NewZhPath);
        string oldEnFull = Path.GetFullPath(request.OldEnPath);
        string? oldZhFull = string.IsNullOrWhiteSpace(request.OldZhPath) ? null : Path.GetFullPath(request.OldZhPath);
        string? compFull = string.IsNullOrWhiteSpace(request.ComparisonPath) ? null : Path.GetFullPath(request.ComparisonPath);

        if (!CheckInputSafety(newZhFull, globalReasons, warnings) ||
            !CheckInputSafety(oldEnFull, globalReasons, warnings) ||
            (oldZhFull is not null && !CheckInputSafety(oldZhFull, globalReasons, warnings)) ||
            (compFull is not null && !CheckInputSafety(compFull, globalReasons, warnings)))
        {
            return new AlignmentReport(
                reportId, oldZhFull, oldZhFull is not null, newZhFull, oldEnFull, compFull,
                excludes, HasBlockingItems: true, Items: [],
                GlobalBlockReasons: globalReasons.Distinct().ToArray(), Warnings: warnings);
        }

        DocxStructureInventory newZhInv = inventoryReader.ReadInventory(newZhFull);
        DocxStructureInventory oldEnInv = inventoryReader.ReadInventory(oldEnFull);
        DocxStructureInventory? oldZhInv = oldZhFull is not null ? inventoryReader.ReadInventory(oldZhFull) : null;

        if (compFull is not null)
        {
            RevisionProjectionResult compProj = revisionProjector.ProjectRevisions(compFull);
            if (compProj.HasBlockingRevisions ||
                !string.Equals(NormalizeBlocks(compProj.Blocks.Select(b => b.LatestText)),
                               NormalizeBlocks(newZhInv.MainBodyBlocks.Select(b => b.Text)), StringComparison.Ordinal) ||
                (oldZhInv is not null &&
                 !string.Equals(NormalizeBlocks(compProj.Blocks.Select(b => b.OriginalText)),
                                NormalizeBlocks(oldZhInv.MainBodyBlocks.Select(b => b.Text)), StringComparison.Ordinal)))
            {
                globalReasons.Add(BlockReason.ContradictoryComparison);
                warnings.Add("Comparison document contradicts source new_zh/old_zh content; auto-emission blocked.");
                return new AlignmentReport(
                    reportId, oldZhFull, oldZhInv is not null, newZhFull, oldEnFull, compFull,
                    excludes, HasBlockingItems: true, Items: [],
                    GlobalBlockReasons: globalReasons.Distinct().ToArray(), Warnings: warnings);
            }
        }

        List<IndexedBlock> newZhBlocks = IndexBlocks(newZhInv.MainBodyBlocks, excludes);
        List<IndexedBlock> oldEnBlocks = IndexBlocks(oldEnInv.MainBodyBlocks, excludes);

        var items = new List<AlignmentCandidate>();

        // Record excluded section blocks explicitly (AC06).
        EmitExcludedItems(oldZhInv is not null ? IndexBlocks(oldZhInv.MainBodyBlocks, excludes) : [], newZhBlocks, oldEnBlocks, items);

        if (oldZhInv is null)
        {
            globalReasons.Add(BlockReason.MissingOldZhRequiresConfirmation);
            warnings.Add("old_zh is missing; all alignment candidates require explicit manual confirmation (AC12/S09).");
            BuildMissingOldZhCandidates(newZhBlocks, oldEnBlocks, items);

            return new AlignmentReport(
                reportId, null, OldZhPresent: false, newZhFull, oldEnFull, compFull,
                excludes, HasBlockingItems: true, Items: items,
                GlobalBlockReasons: globalReasons.Distinct().ToArray(), Warnings: warnings);
        }

        List<IndexedBlock> oldZhBlocks = IndexBlocks(oldZhInv.MainBodyBlocks, excludes);
        BuildThreeWayCandidates(oldZhBlocks, newZhBlocks, oldEnBlocks, request.AutoReadyConfidenceThreshold, items);

        bool hasBlocking = items.Any(i => i.Status is AlignmentStatus.Blocked or AlignmentStatus.NeedsReview);
        return new AlignmentReport(
            reportId, oldZhFull, OldZhPresent: true, newZhFull, oldEnFull, compFull,
            excludes, HasBlockingItems: hasBlocking, Items: items,
            GlobalBlockReasons: globalReasons.Distinct().ToArray(), Warnings: warnings);
    }

    public ConfirmedAlignmentResult ConfirmAlignments(
        AlignmentReport report,
        ManualConfirmationRequest confirmation)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(confirmation);

        if (confirmation.ReportId != report.ReportId)
        {
            return new ConfirmedAlignmentResult(false, "BLOCKED", [], [BlockReason.StaleLocator],
                ["Confirmation ReportId does not match AlignmentReport."]);
        }

        if (!File.Exists(report.OldEnPath))
        {
            return new ConfirmedAlignmentResult(false, "BLOCKED", [], [BlockReason.FileNotFound],
                [$"old_en DOCX not found: {report.OldEnPath}"]);
        }

        DocxStructureInventory enInv = inventoryReader.ReadInventory(report.OldEnPath);
        Dictionary<string, DocxBlock> enByPath = enInv.MainBodyBlocks
            .ToDictionary(b => b.StructuralPath, StringComparer.Ordinal);
        Dictionary<Guid, AlignmentCandidate> byDiffId = report.Items
            .ToDictionary(i => i.DiffId);

        var confirmed = new List<ConfirmedAlignmentItem>();
        var reasons = new List<BlockReason>();
        var errors = new List<string>();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        foreach (ManualConfirmationEntry entry in confirmation.Confirmations)
        {
            if (string.IsNullOrWhiteSpace(entry.ConfirmedBy))
            {
                reasons.Add(BlockReason.RequiresManualConfirmation);
                errors.Add($"ConfirmedBy is required for DiffId '{entry.DiffId}'.");
                continue;
            }

            if (!byDiffId.TryGetValue(entry.DiffId, out AlignmentCandidate? candidate))
            {
                reasons.Add(BlockReason.StaleLocator);
                errors.Add($"DiffId '{entry.DiffId}' not found in report.");
                continue;
            }

            if (candidate.Kind == DiffKind.Excluded || candidate.Status == AlignmentStatus.Excluded)
            {
                reasons.Add(BlockReason.ProtectedBoundaryCrossed);
                errors.Add($"DiffId '{entry.DiffId}' belongs to an excluded section and cannot be confirmed for patching (AC06).");
                continue;
            }

            if (entry.ConfirmedOldEnPaths.Count == 0)
            {
                reasons.Add(BlockReason.AmbiguousLocator);
                errors.Add($"Confirmation for DiffId '{entry.DiffId}' must specify at least one target old_en path.");
                continue;
            }

            var locators = new List<BlockLocator>();
            bool entryFailed = false;

            foreach (string enPath in entry.ConfirmedOldEnPaths)
            {
                if (!enByPath.TryGetValue(enPath, out DocxBlock? enBlock))
                {
                    reasons.Add(BlockReason.StaleLocator);
                    errors.Add($"Confirmed old_en path '{enPath}' does not exist.");
                    entryFailed = true;
                    break;
                }

                if (!entry.ExpectedOldEnHashes.TryGetValue(enPath, out string? expectedHash) ||
                    !string.Equals(expectedHash, enBlock.TextHash, StringComparison.OrdinalIgnoreCase))
                {
                    reasons.Add(BlockReason.StaleLocator);
                    errors.Add($"Confirmed old_en hash mismatch at '{enPath}'.");
                    entryFailed = true;
                    break;
                }

                locators.Add(new BlockLocator("/word/document.xml", enBlock.StructuralPath, enBlock.TextHash, enBlock.ContextHash));
            }

            if (!entryFailed)
            {
                confirmed.Add(new ConfirmedAlignmentItem(
                    candidate.DiffId,
                    candidate.Kind,
                    entry.ConfirmedBy.Trim(),
                    now,
                    entry.ConfirmedNewZhPaths,
                    locators));
            }
        }

        if (reasons.Count > 0)
        {
            return new ConfirmedAlignmentResult(false, "BLOCKED", [], reasons.Distinct().ToArray(), errors.Distinct().ToArray());
        }

        return new ConfirmedAlignmentResult(true, "PASS", confirmed, [], []);
    }

    private bool CheckInputSafety(string path, List<BlockReason> globalReasons, List<string> warnings)
    {
        FileIntegritySnapshot pre = File.Exists(path) ? hasher.CaptureSnapshot(path) : new(string.Empty, 0, DateTime.MinValue);
        SafetyValidationResult res = safetyInspector.Inspect(path);
        if (!res.IsSafe)
        {
            globalReasons.AddRange(res.BlockReasons);
            warnings.AddRange(res.Details);
            return false;
        }
        FileIntegritySnapshot post = hasher.CaptureSnapshot(path);
        if (!string.Equals(pre.Sha256, post.Sha256, StringComparison.Ordinal))
        {
            globalReasons.Add(BlockReason.SourceHashDrift);
            warnings.Add($"Hash drift detected during inspection of '{path}'.");
            return false;
        }
        return true;
    }

    private static List<IndexedBlock> IndexBlocks(IReadOnlyList<DocxBlock> blocks, IReadOnlyList<string> excludes)
    {
        var list = new List<IndexedBlock>(blocks.Count);
        var headingStack = new List<string>();

        foreach (DocxBlock b in blocks)
        {
            bool isHeading = !string.IsNullOrWhiteSpace(b.StyleId) &&
                             b.StyleId.StartsWith("Heading", StringComparison.OrdinalIgnoreCase);

            if (isHeading)
            {
                headingStack.Clear();
                headingStack.Add(b.Text.Trim());
            }

            string headingPath = headingStack.Count > 0 ? string.Join(" > ", headingStack) : string.Empty;
            bool isExcluded = excludes.Any(pat =>
                !string.IsNullOrWhiteSpace(pat) &&
                (headingPath.Contains(pat.Trim(), StringComparison.OrdinalIgnoreCase) ||
                 (isHeading && b.Text.Contains(pat.Trim(), StringComparison.OrdinalIgnoreCase))));

            var r = new DiffBlockRef(b.StructuralPath, b.Ordinal, b.StyleId, headingPath, b.Text, b.TextHash, b.ContextHash);
            list.Add(new IndexedBlock(r, isExcluded));
        }

        return list;
    }

    private static void EmitExcludedItems(
        List<IndexedBlock> oldZh,
        List<IndexedBlock> newZh,
        List<IndexedBlock> oldEn,
        List<AlignmentCandidate> items)
    {
        var exclNew = newZh.Where(b => b.IsExcluded).ToList();
        var exclOld = oldZh.Where(b => b.IsExcluded).ToList();
        var exclEn = oldEn.Where(b => b.IsExcluded).ToList();

        int max = Math.Max(exclNew.Count, Math.Max(exclOld.Count, exclEn.Count));
        for (int i = 0; i < max; i++)
        {
            items.Add(new AlignmentCandidate(
                DiffId: Guid.NewGuid(),
                Kind: DiffKind.Excluded,
                Status: AlignmentStatus.Excluded,
                Confidence: 1.0,
                AlignmentMethod: "SectionExclusionRule",
                OldZhBlocks: i < exclOld.Count ? [exclOld[i].Ref] : [],
                NewZhBlocks: i < exclNew.Count ? [exclNew[i].Ref] : [],
                OldEnBlocks: i < exclEn.Count ? [exclEn[i].Ref] : [],
                BlockReason: BlockReason.None,
                Reason: "Block belongs to an excluded section (AC06); zero patches permitted.",
                CanAutoEmitPatch: false,
                ProposedPatchLocator: null));
        }
    }

    private static void BuildMissingOldZhCandidates(
        List<IndexedBlock> newZhBlocks,
        List<IndexedBlock> oldEnBlocks,
        List<AlignmentCandidate> items)
    {
        var activeNew = newZhBlocks.Where(b => !b.IsExcluded).ToList();
        var activeEn = oldEnBlocks.Where(b => !b.IsExcluded).ToList();

        for (int i = 0; i < activeNew.Count; i++)
        {
            DiffBlockRef nz = activeNew[i].Ref;
            DiffBlockRef? en = i < activeEn.Count ? activeEn[i].Ref : null;
            items.Add(new AlignmentCandidate(
                DiffId: Guid.NewGuid(),
                Kind: DiffKind.Blocked,
                Status: AlignmentStatus.NeedsReview,
                Confidence: 0.40,
                AlignmentMethod: "OrdinalFallbackWithoutOldZh",
                OldZhBlocks: [],
                NewZhBlocks: [nz],
                OldEnBlocks: en is not null ? [en] : [],
                BlockReason: BlockReason.MissingOldZhRequiresConfirmation,
                Reason: "old_zh baseline is missing; manual confirmation required before patching (S09/AC12).",
                CanAutoEmitPatch: false,
                ProposedPatchLocator: null));
        }
    }

    private static void BuildThreeWayCandidates(
        List<IndexedBlock> oldZhAll,
        List<IndexedBlock> newZhAll,
        List<IndexedBlock> oldEnAll,
        double autoReadyThreshold,
        List<AlignmentCandidate> items)
    {
        var oldZh = oldZhAll.Where(b => !b.IsExcluded).Select(b => b.Ref).ToList();
        var newZh = newZhAll.Where(b => !b.IsExcluded).Select(b => b.Ref).ToList();
        var oldEn = oldEnAll.Where(b => !b.IsExcluded).Select(b => b.Ref).ToList();

        var oldDupHashes = CountHashes(oldZh);
        var newDupHashes = CountHashes(newZh);
        var enDupHashes = CountHashes(oldEn);

        // Emit Blocked candidates for duplicate paragraphs first (S01/AC12).
        var matchedOld = new HashSet<int>();
        var matchedNew = new HashSet<int>();

        for (int i = 0; i < oldZh.Count; i++)
        {
            if (oldDupHashes.GetValueOrDefault(oldZh[i].TextHash) > 1)
            {
                matchedOld.Add(i);
            }
        }
        for (int j = 0; j < newZh.Count; j++)
        {
            if (newDupHashes.GetValueOrDefault(newZh[j].TextHash) > 1)
            {
                matchedNew.Add(j);
                DiffBlockRef? enMatch = j < oldEn.Count ? oldEn[j] : null;
                items.Add(new AlignmentCandidate(
                    Guid.NewGuid(),
                    DiffKind.Blocked,
                    AlignmentStatus.Blocked,
                    0.0,
                    "DuplicateGuard",
                    oldZh.Where(o => o.TextHash == newZh[j].TextHash).Take(1).ToArray(),
                    [newZh[j]],
                    enMatch is not null ? [enMatch] : [],
                    BlockReason.DuplicateParagraphBlocked,
                    "Duplicate paragraph text detected; auto-alignment blocked (S01/AC12).",
                    CanAutoEmitPatch: false,
                    ProposedPatchLocator: null));
            }
        }

        // Exact unique matches between old_zh and new_zh.
        var newByHash = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int j = 0; j < newZh.Count; j++)
        {
            if (!matchedNew.Contains(j))
            {
                newByHash[newZh[j].TextHash] = j;
            }
        }

        var exactPairs = new List<(int OldIdx, int NewIdx)>();
        for (int i = 0; i < oldZh.Count; i++)
        {
            if (matchedOld.Contains(i)) continue;
            if (newByHash.TryGetValue(oldZh[i].TextHash, out int j))
            {
                exactPairs.Add((i, j));
                matchedOld.Add(i);
                matchedNew.Add(j);
            }
        }

        // Classify exact matches as Unchanged vs Moved.
        var lisOldIndices = ComputeLisOfNewIndices(exactPairs);
        foreach (var (oldIdx, newIdx) in exactPairs)
        {
            DiffBlockRef oz = oldZh[oldIdx];
            DiffBlockRef nz = newZh[newIdx];
            DiffBlockRef? oe = oldIdx < oldEn.Count ? oldEn[oldIdx] : null;

            bool outOfOrder = !lisOldIndices.Contains(oldIdx);
            bool ordinalShifted = Math.Abs(oz.Ordinal - nz.Ordinal) >= 2 &&
                                  !string.Equals(oz.ContextHash, nz.ContextHash, StringComparison.Ordinal);

            if (outOfOrder || ordinalShifted)
            {
                items.Add(new AlignmentCandidate(
                    Guid.NewGuid(),
                    DiffKind.Moved,
                    AlignmentStatus.NeedsReview,
                    0.75,
                    "ExactTextPositionShift",
                    [oz],
                    [nz],
                    oe is not null ? [oe] : [],
                    BlockReason.RequiresManualConfirmation,
                    $"Paragraph moved from ordinal {oz.Ordinal} to {nz.Ordinal}; manual confirmation required.",
                    CanAutoEmitPatch: false,
                    ProposedPatchLocator: null));
            }
            else
            {
                items.Add(new AlignmentCandidate(
                    Guid.NewGuid(),
                    DiffKind.Unchanged,
                    AlignmentStatus.AutoReady,
                    1.0,
                    "ExactHashAndContext",
                    [oz],
                    [nz],
                    oe is not null ? [oe] : [],
                    BlockReason.None,
                    "Unchanged paragraph; existing English translation preserved (0 patch).",
                    CanAutoEmitPatch: false,
                    ProposedPatchLocator: null));
            }
        }

        // Remaining unmatched unique indices in oldZh and newZh.
        List<int> remOld = Enumerable.Range(0, oldZh.Count).Where(i => !matchedOld.Contains(i)).ToList();
        List<int> remNew = Enumerable.Range(0, newZh.Count).Where(j => !matchedNew.Contains(j)).ToList();

        // Detect 1:N Split and N:1 Merge before 1:1 Modified.
        var consumedOld = new HashSet<int>();
        var consumedNew = new HashSet<int>();

        // 1:N Split: one unmatched oldZh block strongly covered by 2+ consecutive unmatched newZh blocks.
        foreach (int oi in remOld)
        {
            if (consumedOld.Contains(oi)) continue;
            for (int k = 0; k + 1 < remNew.Count; k++)
            {
                int nj1 = remNew[k];
                int nj2 = remNew[k + 1];
                if (consumedNew.Contains(nj1) || consumedNew.Contains(nj2) || nj2 != nj1 + 1) continue;

                string combined = newZh[nj1].Text + newZh[nj2].Text;
                double simCombined = CombinedTextSimilarity(oldZh[oi].Text, combined);
                double part1 = CharContainment(newZh[nj1].Text, oldZh[oi].Text);
                double part2 = CharContainment(newZh[nj2].Text, oldZh[oi].Text);

                if (simCombined >= 0.55 && part1 >= 0.45 && part2 >= 0.45)
                {
                    consumedOld.Add(oi);
                    consumedNew.Add(nj1);
                    consumedNew.Add(nj2);
                    DiffBlockRef? oe = oi < oldEn.Count ? oldEn[oi] : null;
                    items.Add(new AlignmentCandidate(
                        Guid.NewGuid(),
                        DiffKind.Split,
                        AlignmentStatus.NeedsReview,
                        Math.Round(simCombined, 3),
                        "Split1ToN",
                        [oldZh[oi]],
                        [newZh[nj1], newZh[nj2]],
                        oe is not null ? [oe] : [],
                        BlockReason.RequiresManualConfirmation,
                        "1:N split detected; manual alignment confirmation required before patching.",
                        CanAutoEmitPatch: false,
                        ProposedPatchLocator: null));
                    break;
                }
            }
        }

        // N:1 Merge: 2+ consecutive unmatched oldZh blocks strongly covered by one unmatched newZh block.
        foreach (int nj in remNew)
        {
            if (consumedNew.Contains(nj)) continue;
            for (int k = 0; k + 1 < remOld.Count; k++)
            {
                int oi1 = remOld[k];
                int oi2 = remOld[k + 1];
                if (consumedOld.Contains(oi1) || consumedOld.Contains(oi2) || oi2 != oi1 + 1) continue;

                string combined = oldZh[oi1].Text + oldZh[oi2].Text;
                double simCombined = CombinedTextSimilarity(combined, newZh[nj].Text);
                double contNew = CharContainment(newZh[nj].Text, combined);

                if (simCombined >= 0.45 || contNew >= 0.50)
                {
                    consumedOld.Add(oi1);
                    consumedOld.Add(oi2);
                    consumedNew.Add(nj);
                    var oeList = new List<DiffBlockRef>();
                    if (oi1 < oldEn.Count) oeList.Add(oldEn[oi1]);
                    if (oi2 < oldEn.Count) oeList.Add(oldEn[oi2]);

                    items.Add(new AlignmentCandidate(
                        Guid.NewGuid(),
                        DiffKind.Merged,
                        AlignmentStatus.NeedsReview,
                        Math.Round(Math.Max(simCombined, contNew), 3),
                        "MergedNTo1",
                        [oldZh[oi1], oldZh[oi2]],
                        [newZh[nj]],
                        oeList,
                        BlockReason.RequiresManualConfirmation,
                        "N:1 merge detected; manual alignment confirmation required before patching.",
                        CanAutoEmitPatch: false,
                        ProposedPatchLocator: null));
                    break;
                }
            }
        }

        // Remaining 1:1 Modified alignment by structural ordinal + bigram similarity.
        var leftOld = remOld.Where(i => !consumedOld.Contains(i)).ToList();
        var leftNew = remNew.Where(j => !consumedNew.Contains(j)).ToList();

        foreach (int oi in leftOld)
        {
            int bestNew = -1;
            double bestScore = 0;
            foreach (int nj in leftNew)
            {
                if (consumedNew.Contains(nj)) continue;
                double textSim = Math.Max(BigramDice(oldZh[oi].Text, newZh[nj].Text), LcsSimilarity(oldZh[oi].Text, newZh[nj].Text));
                bool sameHeading = string.Equals(oldZh[oi].HeadingPath, newZh[nj].HeadingPath, StringComparison.Ordinal);
                bool exactOrdinal = oldZh[oi].Ordinal == newZh[nj].Ordinal;
                bool closeOrdinal = Math.Abs(oldZh[oi].Ordinal - newZh[nj].Ordinal) <= 1;
                double ordinalBonus = exactOrdinal ? 0.20 : (closeOrdinal ? 0.10 : 0.0);
                double score = textSim * 0.60 + (sameHeading ? 0.20 : 0.0) + ordinalBonus;
                if (textSim >= 0.35 && score > bestScore)
                {
                    bestScore = score;
                    bestNew = nj;
                }
            }

            if (bestNew >= 0)
            {
                consumedOld.Add(oi);
                consumedNew.Add(bestNew);

                DiffBlockRef oz = oldZh[oi];
                DiffBlockRef nz = newZh[bestNew];
                DiffBlockRef? oe = oi < oldEn.Count ? oldEn[oi] : null;
                bool enUnique = oe is not null && enDupHashes.GetValueOrDefault(oe.TextHash) == 1;

                if (oe is not null && !enUnique)
                {
                    items.Add(new AlignmentCandidate(
                        Guid.NewGuid(),
                        DiffKind.Blocked,
                        AlignmentStatus.Blocked,
                        Math.Round(bestScore, 3),
                        "StructuralOrdinalAnchor",
                        [oz],
                        [nz],
                        [oe],
                        BlockReason.DuplicateParagraphBlocked,
                        "Target old_en paragraph is duplicated/ambiguous; auto-patch blocked.",
                        CanAutoEmitPatch: false,
                        ProposedPatchLocator: null));
                }
                else if (oe is not null && bestScore >= autoReadyThreshold)
                {
                    items.Add(new AlignmentCandidate(
                        Guid.NewGuid(),
                        DiffKind.Modified,
                        AlignmentStatus.AutoReady,
                        Math.Round(bestScore, 3),
                        "StructuralOrdinalAndBigram",
                        [oz],
                        [nz],
                        [oe],
                        BlockReason.None,
                        "High-confidence unique 1:1 modification aligned to old_en.",
                        CanAutoEmitPatch: true,
                        ProposedPatchLocator: new BlockLocator("/word/document.xml", oe.StructuralPath, oe.TextHash, oe.ContextHash)));
                }
                else
                {
                    items.Add(new AlignmentCandidate(
                        Guid.NewGuid(),
                        DiffKind.Modified,
                        AlignmentStatus.NeedsReview,
                        Math.Round(bestScore, 3),
                        "LowConfidence1To1",
                        [oz],
                        [nz],
                        oe is not null ? [oe] : [],
                        BlockReason.LowConfidenceRequiresReview,
                        "Alignment confidence below auto-ready threshold; manual review required.",
                        CanAutoEmitPatch: false,
                        ProposedPatchLocator: null));
                }
            }
        }

        // Remaining unmatched -> Deleted (oldZh) and Added (newZh).
        foreach (int oi in leftOld.Where(i => !consumedOld.Contains(i)))
        {
            DiffBlockRef? oe = oi < oldEn.Count ? oldEn[oi] : null;
            items.Add(new AlignmentCandidate(
                Guid.NewGuid(),
                DiffKind.Deleted,
                AlignmentStatus.NeedsReview,
                0.70,
                "UnmatchedOldZh",
                [oldZh[oi]],
                [],
                oe is not null ? [oe] : [],
                BlockReason.RequiresManualConfirmation,
                "Paragraph removed in new_zh; manual confirmation required before deleting old_en.",
                CanAutoEmitPatch: false,
                ProposedPatchLocator: null));
        }

        foreach (int nj in leftNew.Where(j => !consumedNew.Contains(j)))
        {
            items.Add(new AlignmentCandidate(
                Guid.NewGuid(),
                DiffKind.Added,
                AlignmentStatus.NeedsReview,
                0.70,
                "UnmatchedNewZh",
                [],
                [newZh[nj]],
                [],
                BlockReason.RequiresManualConfirmation,
                "New paragraph added in new_zh; manual anchor selection required for insertion.",
                CanAutoEmitPatch: false,
                ProposedPatchLocator: null));
        }
    }

    private static Dictionary<string, int> CountHashes(List<DiffBlockRef> list)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (DiffBlockRef b in list)
        {
            map[b.TextHash] = map.GetValueOrDefault(b.TextHash) + 1;
        }
        return map;
    }

    private static HashSet<int> ComputeLisOfNewIndices(List<(int OldIdx, int NewIdx)> pairs)
    {
        if (pairs.Count == 0) return [];
        int n = pairs.Count;
        int[] dp = new int[n];
        int[] prev = new int[n];
        Array.Fill(dp, 1);
        Array.Fill(prev, -1);

        int bestEnd = 0;
        for (int i = 1; i < n; i++)
        {
            for (int j = 0; j < i; j++)
            {
                if (pairs[j].NewIdx < pairs[i].NewIdx && dp[j] + 1 > dp[i])
                {
                    dp[i] = dp[j] + 1;
                    prev[i] = j;
                }
            }
            if (dp[i] > dp[bestEnd]) bestEnd = i;
        }

        var lisOldIndices = new HashSet<int>();
        for (int cur = bestEnd; cur >= 0; cur = prev[cur])
        {
            lisOldIndices.Add(pairs[cur].OldIdx);
        }
        return lisOldIndices;
    }

    private static double CombinedTextSimilarity(string a, string b) =>
        Math.Max(BigramDice(a, b), CharContainment(a, b));

    private static double LcsSimilarity(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return 0.0;
        int n = a.Length;
        int m = b.Length;
        int[] prev = new int[m + 1];
        int[] curr = new int[m + 1];
        for (int i = 1; i <= n; i++)
        {
            for (int j = 1; j <= m; j++)
            {
                curr[j] = a[i - 1] == b[j - 1]
                    ? prev[j - 1] + 1
                    : Math.Max(prev[j], curr[j - 1]);
            }
            (prev, curr) = (curr, prev);
            Array.Clear(curr);
        }
        return (2.0 * prev[m]) / (n + m);
    }

    private static double BigramDice(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return 0.0;
        if (a.Length < 2 || b.Length < 2) return a == b ? 1.0 : 0.0;

        var setA = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i + 1 < a.Length; i++) setA.Add(a.Substring(i, 2));

        var setB = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i + 1 < b.Length; i++) setB.Add(b.Substring(i, 2));

        int intersect = setA.Count(x => setB.Contains(x));
        return (2.0 * intersect) / (setA.Count + setB.Count);
    }

    private static double CharContainment(string part, string whole)
    {
        if (string.IsNullOrEmpty(part) || string.IsNullOrEmpty(whole)) return 0.0;
        var partChars = part.Where(c => !char.IsWhiteSpace(c) && !char.IsPunctuation(c)).ToHashSet();
        if (partChars.Count == 0) return 0.0;
        var wholeChars = whole.ToHashSet();
        int matched = partChars.Count(c => wholeChars.Contains(c));
        return (double)matched / partChars.Count;
    }

    private static string NormalizeBlocks(IEnumerable<string> texts) =>
        string.Join("\n", texts.Select(t => t.Trim()).Where(t => t.Length > 0));
}
