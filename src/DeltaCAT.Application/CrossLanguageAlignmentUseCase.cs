using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DeltaCAT.Domain;

namespace DeltaCAT.Application;

public sealed record CompareAndAlignRequest(
    string? OldZhPath,
    // Null enables comparison-only mode: ComparisonPath (tracked-revision
    // Chinese annual report) supplies old_zh via its reject projection and
    // new_zh via its accept projection.
    string? NewZhPath,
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
        bool IsExcluded,
        DocxBlockKind Kind,
        int SourceIndex,
        bool IsRoutedOut);

    public AlignmentReport CompareAndAlign(CompareAndAlignRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        Guid reportId = Guid.NewGuid();
        IReadOnlyList<string> excludes = request.ExcludeSectionPatterns ?? [];
        var globalReasons = new List<BlockReason>();
        var warnings = new List<string>();

        bool comparisonOnly = string.IsNullOrWhiteSpace(request.NewZhPath);
        string? newZhFull = comparisonOnly ? null : Path.GetFullPath(request.NewZhPath!);
        string oldEnFull = Path.GetFullPath(request.OldEnPath);
        string? oldZhFull = string.IsNullOrWhiteSpace(request.OldZhPath) ? null : Path.GetFullPath(request.OldZhPath);
        string? compFull = string.IsNullOrWhiteSpace(request.ComparisonPath) ? null : Path.GetFullPath(request.ComparisonPath);
        // In comparison-only mode the tracked file is both baselines.
        string reportNewZhPath = newZhFull ?? compFull ?? string.Empty;
        string? reportOldZhPath = oldZhFull ?? (comparisonOnly ? compFull : null);

        if (comparisonOnly && compFull is null)
        {
            globalReasons.Add(BlockReason.MissingRequiredRole);
            warnings.Add("new_zh is missing and no comparison (tracked-revision) document was supplied; nothing to align.");
            return new AlignmentReport(
                reportId, oldZhFull, oldZhFull is not null, reportNewZhPath, oldEnFull, compFull,
                excludes, HasBlockingItems: true, Items: [],
                GlobalBlockReasons: globalReasons.Distinct().ToArray(), Warnings: warnings);
        }

        if ((newZhFull is not null && !CheckInputSafety(newZhFull, globalReasons, warnings)) ||
            !CheckInputSafety(oldEnFull, globalReasons, warnings) ||
            (oldZhFull is not null && !CheckInputSafety(oldZhFull, globalReasons, warnings)) ||
            (compFull is not null && !CheckInputSafety(compFull, globalReasons, warnings)))
        {
            return new AlignmentReport(
                reportId, reportOldZhPath, reportOldZhPath is not null, reportNewZhPath, oldEnFull, compFull,
                excludes, HasBlockingItems: true, Items: [],
                GlobalBlockReasons: globalReasons.Distinct().ToArray(), Warnings: warnings);
        }

        DocxStructureInventory oldEnInv = inventoryReader.ReadInventory(oldEnFull);
        DocxStructureInventory? oldZhInv = oldZhFull is not null ? inventoryReader.ReadInventory(oldZhFull) : null;
        IReadOnlyList<DocxBlock> newZhSourceBlocks;
        IReadOnlyList<DocxBlock>? oldZhSourceBlocks = oldZhInv?.MainBodyBlocks;

        if (comparisonOnly)
        {
            RevisionProjectionResult compProj = revisionProjector.ProjectRevisions(compFull!);
            if (compProj.HasBlockingRevisions)
            {
                globalReasons.Add(BlockReason.UnsupportedRevision);
                warnings.Add("Comparison document contains blocking revisions (e.g. move/section) that cannot be auto-projected; comparison-only alignment blocked.");
                return new AlignmentReport(
                    reportId, reportOldZhPath, OldZhPresent: true, reportNewZhPath, oldEnFull, compFull,
                    excludes, HasBlockingItems: true, Items: [],
                    GlobalBlockReasons: globalReasons.Distinct().ToArray(), Warnings: warnings);
            }

            // Styles (headings) come from the comparison inventory; texts
            // come from the accept/reject projections.
            DocxStructureInventory compInv = inventoryReader.ReadInventory(compFull!);
            Dictionary<string, string?> styleByPath = compInv.MainBodyBlocks
                .GroupBy(b => b.StructuralPath, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().StyleId, StringComparer.Ordinal);

            newZhSourceBlocks = ProjectedToBlocks(compProj, latest: true, styleByPath);
            if (oldZhSourceBlocks is null)
            {
                oldZhSourceBlocks = ProjectedToBlocks(compProj, latest: false, styleByPath);
            }
            else if (!string.Equals(NormalizeBlocks(compProj.Blocks.Select(b => b.OriginalText)),
                                    NormalizeBlocks(oldZhSourceBlocks.Select(b => b.Text)), StringComparison.Ordinal))
            {
                globalReasons.Add(BlockReason.ContradictoryComparison);
                warnings.Add("Comparison document reject projection contradicts supplied old_zh; auto-emission blocked.");
                return new AlignmentReport(
                    reportId, reportOldZhPath, OldZhPresent: true, reportNewZhPath, oldEnFull, compFull,
                    excludes, HasBlockingItems: true, Items: [],
                    GlobalBlockReasons: globalReasons.Distinct().ToArray(), Warnings: warnings);
            }

            warnings.Add("Comparison-only mode: old_zh derived from reject projection, new_zh from accept projection of the tracked comparison document.");
        }
        else
        {
            DocxStructureInventory newZhInv = inventoryReader.ReadInventory(newZhFull!);
            newZhSourceBlocks = newZhInv.MainBodyBlocks;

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
                        reportId, oldZhFull, oldZhInv is not null, reportNewZhPath, oldEnFull, compFull,
                        excludes, HasBlockingItems: true, Items: [],
                        GlobalBlockReasons: globalReasons.Distinct().ToArray(), Warnings: warnings);
                }
            }
        }

        List<IndexedBlock> newZhBlocks = IndexBlocks(newZhSourceBlocks, excludes);
        List<IndexedBlock> oldEnBlocks = IndexBlocks(oldEnInv.MainBodyBlocks, excludes);
        List<IndexedBlock> oldZhBlocks = oldZhSourceBlocks is not null
            ? IndexBlocks(oldZhSourceBlocks, excludes)
            : [];

        int routedNew = newZhBlocks.Count(b => b.IsRoutedOut);
        int routedOld = oldZhBlocks.Count(b => b.IsRoutedOut);
        int routedEn = oldEnBlocks.Count(b => b.IsRoutedOut);
        if (routedNew + routedOld + routedEn > 0)
        {
            warnings.Add(
                $"Routed out of body alignment (empty or table-cell blocks, handled by table/numeric review): old_zh={routedOld}, new_zh={routedNew}, old_en={routedEn}.");
        }

        var items = new List<AlignmentCandidate>();

        // Record excluded section blocks explicitly (AC06).
        EmitExcludedItems(oldZhBlocks, newZhBlocks, oldEnBlocks, items);

        if (oldZhSourceBlocks is null)
        {
            globalReasons.Add(BlockReason.MissingOldZhRequiresConfirmation);
            warnings.Add("old_zh is missing; all alignment candidates require explicit manual confirmation (AC12/S09).");
            BuildMissingOldZhCandidates(newZhBlocks, oldEnBlocks, items);

            return new AlignmentReport(
                reportId, null, OldZhPresent: false, reportNewZhPath, oldEnFull, compFull,
                excludes, HasBlockingItems: true, Items: items,
                GlobalBlockReasons: globalReasons.Distinct().ToArray(), Warnings: warnings);
        }

        BuildThreeWayCandidates(oldZhBlocks, newZhBlocks, oldEnBlocks, request.AutoReadyConfidenceThreshold, items);

        bool hasBlocking = items.Any(i => i.Status is AlignmentStatus.Blocked or AlignmentStatus.NeedsReview);
        return new AlignmentReport(
            reportId, reportOldZhPath, OldZhPresent: true, reportNewZhPath, oldEnFull, compFull,
            excludes, HasBlockingItems: hasBlocking, Items: items,
            GlobalBlockReasons: globalReasons.Distinct().ToArray(), Warnings: warnings);
    }

    private static IReadOnlyList<DocxBlock> ProjectedToBlocks(
        RevisionProjectionResult projection,
        bool latest,
        Dictionary<string, string?> styleByPath)
    {
        var blocks = new List<DocxBlock>(projection.Blocks.Count);
        for (int i = 0; i < projection.Blocks.Count; i++)
        {
            ProjectedBlock b = projection.Blocks[i];
            string text = latest ? b.LatestText : b.OriginalText;
            string textHash = ComputeStringSha256(text);
            blocks.Add(new DocxBlock(
                Id: $"{b.StructuralPath}#{textHash[..8]}",
                PartUri: "/word/document.xml",
                StructuralPath: b.StructuralPath,
                Kind: b.Kind,
                Text: text,
                TextHash: textHash,
                ContextHash: string.Empty,
                StyleId: styleByPath.GetValueOrDefault(b.StructuralPath),
                Ordinal: i + 1,
                RunSpans: []));
        }
        return blocks;
    }

    private static string ComputeStringSha256(string input) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();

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

        for (int sourceIndex = 0; sourceIndex < blocks.Count; sourceIndex++)
        {
            DocxBlock b = blocks[sourceIndex];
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
            // Empty blocks carry no translatable text and table cells are
            // aligned by the table/numeric review path, not body alignment.
            bool isRoutedOut = string.IsNullOrWhiteSpace(b.Text) || b.Kind == DocxBlockKind.TableCell;
            list.Add(new IndexedBlock(r, isExcluded, b.Kind, sourceIndex, isRoutedOut));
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
        var activeNew = newZhBlocks.Where(b => !b.IsExcluded && !b.IsRoutedOut).ToList();
        var activeEn = oldEnBlocks.Where(b => !b.IsExcluded && !b.IsRoutedOut).ToList();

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
        // Body alignment only: excluded sections, empty blocks and table
        // cells (routed to table/numeric review) never enter this stage.
        var oldZhIx = oldZhAll.Where(b => !b.IsExcluded && !b.IsRoutedOut).ToList();
        var newZhIx = newZhAll.Where(b => !b.IsExcluded && !b.IsRoutedOut).ToList();
        var oldZh = oldZhIx.Select(b => b.Ref).ToList();
        var newZh = newZhIx.Select(b => b.Ref).ToList();
        var oldEnActive = oldEnAll.Where(b => !b.IsExcluded && !b.IsRoutedOut).Select(b => b.Ref).ToList();

        var oldDupHashes = CountHashes(oldZh);
        var newDupHashes = CountHashes(newZh);
        var enDupHashes = CountHashes(oldEnActive);

        // old_en counterpart by anchor alignment (numbers, latin terms,
        // heading level, length ratio) with monotonic sequence matching,
        // not parallel position: inserted/removed sections in either
        // language must not shift every later counterpart.
        Dictionary<int, EnAnchor> enAnchors = BuildEnAnchorMap(oldZh, oldEnActive);
        EnAnchor? AnchorForOld(int oldIdx) => enAnchors.GetValueOrDefault(oldIdx);
        DiffBlockRef? EnForOld(int oldIdx) => AnchorForOld(oldIdx)?.Ref;

        // Context signature: heading plus neighbouring active block hashes.
        string ContextSignature(List<DiffBlockRef> list, int idx) =>
            $"{list[idx].HeadingPath}|{(idx > 0 ? list[idx - 1].TextHash : "<START>")}|{(idx + 1 < list.Count ? list[idx + 1].TextHash : "<END>")}";

        var matchedOld = new HashSet<int>();
        var matchedNew = new HashSet<int>();
        var exactPairs = new List<(int OldIdx, int NewIdx)>();

        // Duplicate paragraphs (S01/AC12): a duplicate is only resolvable
        // when heading + neighbour context identifies exactly one old and
        // one new occurrence. Anything still ambiguous stays Blocked.
        var duplicateHashes = oldDupHashes.Where(kv => kv.Value > 1).Select(kv => kv.Key)
            .Union(newDupHashes.Where(kv => kv.Value > 1).Select(kv => kv.Key), StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (string hash in duplicateHashes)
        {
            var oldIdxs = Enumerable.Range(0, oldZh.Count)
                .Where(i => string.Equals(oldZh[i].TextHash, hash, StringComparison.OrdinalIgnoreCase)).ToList();
            var newIdxs = Enumerable.Range(0, newZh.Count)
                .Where(j => string.Equals(newZh[j].TextHash, hash, StringComparison.OrdinalIgnoreCase)).ToList();

            var oldByContext = oldIdxs.GroupBy(i => ContextSignature(oldZh, i), StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            var newByContext = newIdxs.GroupBy(j => ContextSignature(newZh, j), StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

            foreach (var (context, olds) in oldByContext)
            {
                if (olds.Count == 1 &&
                    newByContext.TryGetValue(context, out var news) && news.Count == 1)
                {
                    exactPairs.Add((olds[0], news[0]));
                    matchedOld.Add(olds[0]);
                    matchedNew.Add(news[0]);
                }
            }

            foreach (int i in oldIdxs.Where(i => !matchedOld.Contains(i)))
            {
                matchedOld.Add(i);
            }
            foreach (int j in newIdxs.Where(j => !matchedNew.Contains(j)))
            {
                matchedNew.Add(j);
                DiffBlockRef? enMatch = oldIdxs.Count > 0 ? EnForOld(oldIdxs[0]) : null;
                items.Add(new AlignmentCandidate(
                    Guid.NewGuid(),
                    DiffKind.Blocked,
                    AlignmentStatus.Blocked,
                    0.0,
                    "DuplicateGuard",
                    oldIdxs.Take(1).Select(i => oldZh[i]).ToArray(),
                    [newZh[j]],
                    enMatch is not null ? [enMatch] : [],
                    BlockReason.DuplicateParagraphBlocked,
                    "Duplicate paragraph text with ambiguous context; auto-alignment blocked (S01/AC12).",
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

        for (int i = 0; i < oldZh.Count; i++)
        {
            if (matchedOld.Contains(i)) continue;
            if (newByHash.TryGetValue(oldZh[i].TextHash, out int j) && !matchedNew.Contains(j))
            {
                exactPairs.Add((i, j));
                matchedOld.Add(i);
                matchedNew.Add(j);
            }
        }
        exactPairs.Sort((a, b) => a.OldIdx.CompareTo(b.OldIdx));

        // Classify exact matches as Unchanged vs Moved. Position shift is
        // measured against the median drift of all exact pairs, because
        // inserted sections/tables shift every later ordinal in real
        // annual reports without anything actually moving.
        var lisOldIndices = ComputeLisOfNewIndices(exactPairs);
        int medianShift = 0;
        if (exactPairs.Count > 0)
        {
            var shifts = exactPairs.Select(pr => pr.NewIdx - pr.OldIdx).OrderBy(v => v).ToList();
            medianShift = shifts[shifts.Count / 2];
        }
        foreach (var (oldIdx, newIdx) in exactPairs)
        {
            DiffBlockRef oz = oldZh[oldIdx];
            DiffBlockRef nz = newZh[newIdx];
            DiffBlockRef? oe = EnForOld(oldIdx);

            bool outOfOrder = !lisOldIndices.Contains(oldIdx);
            int moveThreshold = Math.Max(2, oldZh.Count / 10);
            bool ordinalShifted = Math.Abs((newIdx - oldIdx) - medianShift) >= moveThreshold;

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
                    DiffBlockRef? oe = EnForOld(oi);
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
                    if (EnForOld(oi1) is DiffBlockRef oe1) oeList.Add(oe1);
                    if (EnForOld(oi2) is DiffBlockRef oe2) oeList.Add(oe2);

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
                double bigram = BigramDice(oldZh[oi].Text, newZh[nj].Text);
                // LCS is quadratic; only skip it for very long paragraphs.
                double textSim = oldZh[oi].Text.Length > 1500 || newZh[nj].Text.Length > 1500
                    ? bigram
                    : Math.Max(bigram, LcsSimilarity(oldZh[oi].Text, newZh[nj].Text));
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
                EnAnchor? anchor = AnchorForOld(oi);
                DiffBlockRef? oe = anchor?.Ref;
                double enConfidence = anchor?.Confidence ?? 0.0;
                double combinedConfidence = oe is not null
                    ? Math.Round(0.6 * bestScore + 0.4 * enConfidence, 3)
                    : Math.Round(bestScore, 3);
                bool enUnique = oe is not null && enDupHashes.GetValueOrDefault(oe.TextHash) == 1;

                if (oe is not null && !enUnique)
                {
                    items.Add(new AlignmentCandidate(
                        Guid.NewGuid(),
                        DiffKind.Blocked,
                        AlignmentStatus.Blocked,
                        combinedConfidence,
                        "AnchorAlignedOldEn",
                        [oz],
                        [nz],
                        [oe],
                        BlockReason.DuplicateParagraphBlocked,
                        "Target old_en paragraph is duplicated/ambiguous; auto-patch blocked.",
                        CanAutoEmitPatch: false,
                        ProposedPatchLocator: null));
                }
                else if (oe is not null &&
                         ((bestScore >= autoReadyThreshold && enConfidence >= 0.45) ||
                          (bestScore >= 0.62 && enConfidence >= 0.72)))
                {
                    items.Add(new AlignmentCandidate(
                        Guid.NewGuid(),
                        DiffKind.Modified,
                        AlignmentStatus.AutoReady,
                        combinedConfidence,
                        "AnchorAlignedModified",
                        [oz],
                        [nz],
                        [oe],
                        BlockReason.None,
                        $"Unique 1:1 modification; old_en located by anchor alignment (anchor confidence {enConfidence:0.00}).",
                        CanAutoEmitPatch: true,
                        ProposedPatchLocator: new BlockLocator("/word/document.xml", oe.StructuralPath, oe.TextHash, oe.ContextHash)));
                }
                else
                {
                    items.Add(new AlignmentCandidate(
                        Guid.NewGuid(),
                        DiffKind.Modified,
                        AlignmentStatus.NeedsReview,
                        combinedConfidence,
                        "LowConfidence1To1",
                        [oz],
                        [nz],
                        oe is not null ? [oe] : [],
                        BlockReason.LowConfidenceRequiresReview,
                        $"Alignment confidence below auto-ready threshold (zh similarity {bestScore:0.00}, old_en anchor confidence {enConfidence:0.00}); manual review required.",
                        CanAutoEmitPatch: false,
                        ProposedPatchLocator: null));
                }
            }
        }

        // Remaining unmatched -> Deleted (oldZh) and Added (newZh).
        foreach (int oi in leftOld.Where(i => !consumedOld.Contains(i)))
        {
            DiffBlockRef? oe = EnForOld(oi);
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

        // Coverage guarantee: every active old_en body paragraph must
        // appear in some item. Anchor gaps otherwise drop paragraphs
        // silently, and a changed-but-uncovered paragraph is a missed
        // edit nobody sees. Surface them for manual checking instead.
        var coveredEnPaths = new HashSet<string>(
            items.SelectMany(i => i.OldEnBlocks).Select(b => b.StructuralPath),
            StringComparer.Ordinal);
        foreach (DiffBlockRef en in oldEnActive)
        {
            if (coveredEnPaths.Contains(en.StructuralPath))
            {
                continue;
            }

            items.Add(new AlignmentCandidate(
                Guid.NewGuid(),
                DiffKind.Blocked,
                AlignmentStatus.NeedsReview,
                0.30,
                "UncoveredOldEn",
                [],
                [],
                [en],
                BlockReason.RequiresManualConfirmation,
                "old_en paragraph has no aligned Chinese counterpart; check manually whether it needs updating.",
                CanAutoEmitPatch: false,
                ProposedPatchLocator: null));
        }
    }


    private sealed record EnAnchor(DiffBlockRef Ref, double Confidence, double Score);

    private sealed record AnchorFeatures(
        HashSet<string> Numbers,
        HashSet<string> LatinTokens,
        bool IsHeading,
        int HeadingLevel,
        int Length,
        int SentenceEnds);

    private static readonly HashSet<string> LatinStopwords = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "with", "from", "that", "this", "are", "was", "were",
        "has", "have", "its", "per", "year", "company", "nt", "million", "billion",
    };

    private static AnchorFeatures ExtractAnchorFeatures(DiffBlockRef block)
    {
        var numbers = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(block.Text, @"\d[\d,]*(?:\.\d+)?%?"))
        {
            string raw = match.Value.TrimEnd('%').Replace(",", string.Empty);
            if (!double.TryParse(raw, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out double value))
            {
                continue;
            }
            numbers.Add(CanonicalNumber(value));
            // ROC year (113) vs AD year (2024) in the English version.
            if (value is >= 80 and <= 130 && value == Math.Floor(value))
            {
                numbers.Add(CanonicalNumber(value + 1911));
            }
            // Chinese 億 vs English billion scaling (50億元 = NT$5.0 billion).
            if (value >= 10)
            {
                numbers.Add(CanonicalNumber(value / 10.0));
            }
        }

        var latin = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(block.Text, @"[A-Za-z][A-Za-z0-9&.-]{1,}"))
        {
            string token = match.Value.Trim('.', '-').ToLowerInvariant();
            if (token.Length >= 2 && !LatinStopwords.Contains(token))
            {
                latin.Add(token);
            }
        }

        bool isHeading = !string.IsNullOrWhiteSpace(block.StyleId) &&
                         block.StyleId.StartsWith("Heading", StringComparison.OrdinalIgnoreCase);
        int level = 0;
        if (isHeading && block.StyleId!.Length > 7 && char.IsDigit(block.StyleId[7]))
        {
            level = block.StyleId[7] - '0';
        }

        int sentenceEnds = block.Text.Count(c => c is '。' or '.' or '；' or ';');
        return new AnchorFeatures(numbers, latin, isHeading, level, block.Text.Length, sentenceEnds);
    }

    private static string CanonicalNumber(double value) =>
        value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    private static double AnchorScore(AnchorFeatures zh, AnchorFeatures en, double positionDelta)
    {
        double score = 0.0;

        if (zh.IsHeading && en.IsHeading)
        {
            score += 0.9 + (zh.HeadingLevel == en.HeadingLevel ? 0.3 : 0.0);
        }
        else if (zh.IsHeading != en.IsHeading)
        {
            score -= 1.2;
        }

        int sharedNumbers = zh.Numbers.Count(en.Numbers.Contains);
        if (sharedNumbers > 0)
        {
            score += 0.55 * Math.Min(sharedNumbers, 3);
            int union = zh.Numbers.Count + en.Numbers.Count - sharedNumbers;
            if (union > 0)
            {
                score += 0.4 * sharedNumbers / union;
            }
        }
        else if (zh.Numbers.Count > 0 && en.Numbers.Count > 0)
        {
            score -= 0.7;
        }

        int sharedLatin = zh.LatinTokens.Count(en.LatinTokens.Contains);
        if (sharedLatin > 0)
        {
            score += 0.5 * Math.Min(sharedLatin, 2);
        }
        else if (zh.LatinTokens.Count > 0 && en.LatinTokens.Count > 0)
        {
            score -= 0.3;
        }

        if (!zh.IsHeading && zh.Length > 0 && en.Length > 0)
        {
            double ratio = (double)en.Length / zh.Length;
            double logDelta = Math.Log(ratio / 2.4);
            score += 0.5 * Math.Exp(-(logDelta * logDelta) / (2 * 0.55 * 0.55)) - 0.1;
        }

        score -= 0.08 * Math.Min(Math.Abs(zh.SentenceEnds - en.SentenceEnds), 4);
        score -= 0.15 * Math.Abs(positionDelta);
        return score;
    }

    // Monotonic (order-preserving) banded alignment of old_zh body blocks
    // to old_en body blocks. Gaps absorb sections present in only one
    // language; weak or ambiguous matches keep low confidence so callers
    // fail closed to NeedsReview instead of blindly patching.
    private static Dictionary<int, EnAnchor> BuildEnAnchorMap(
        List<DiffBlockRef> oldZh,
        List<DiffBlockRef> oldEn)
    {
        var result = new Dictionary<int, EnAnchor>();
        int n = oldZh.Count;
        int m = oldEn.Count;
        if (n == 0 || m == 0)
        {
            return result;
        }

        AnchorFeatures[] zhFeatures = oldZh.Select(ExtractAnchorFeatures).ToArray();
        AnchorFeatures[] enFeatures = oldEn.Select(ExtractAnchorFeatures).ToArray();
        double ScoreAt(int i, int j) => AnchorScore(
            zhFeatures[i], enFeatures[j],
            (n > 1 ? (double)i / (n - 1) : 0) - (m > 1 ? (double)j / (m - 1) : 0));

        // Band must cover the full count difference or the DP endpoint
        // (n, m) is unreachable and the anchor map silently comes back
        // empty (real annual reports: ~1080 zh body blocks vs ~628 en).
        int band = Math.Abs(n - m) + 80;
        int width = 2 * band + 1;
        const double gapPenalty = -0.6;
        const double negInf = -1e18;
        var dp = new double[n + 1, width];
        var back = new byte[n + 1, width]; // 1=match 2=skipZh 3=skipEn
        for (int i = 0; i <= n; i++)
        {
            for (int k = 0; k < width; k++)
            {
                dp[i, k] = negInf;
            }
        }
        int Col(int i, int j) => j - i + band;
        bool InBand(int i, int j) => j >= 0 && j <= m && Math.Abs(j - i) <= band;

        dp[0, Col(0, 0)] = 0;
        for (int i = 0; i <= n; i++)
        {
            for (int j = Math.Max(0, i - band); j <= Math.Min(m, i + band); j++)
            {
                double current = dp[i, Col(i, j)];
                if (current <= negInf / 2)
                {
                    continue;
                }
                if (i < n && j < m && InBand(i + 1, j + 1))
                {
                    double s = ScoreAt(i, j);
                    if (s > -0.35 && current + s > dp[i + 1, Col(i + 1, j + 1)])
                    {
                        dp[i + 1, Col(i + 1, j + 1)] = current + s;
                        back[i + 1, Col(i + 1, j + 1)] = 1;
                    }
                }
                if (i < n && InBand(i + 1, j) && current + gapPenalty > dp[i + 1, Col(i + 1, j)])
                {
                    dp[i + 1, Col(i + 1, j)] = current + gapPenalty;
                    back[i + 1, Col(i + 1, j)] = 2;
                }
                if (j < m && InBand(i, j + 1) && current + gapPenalty > dp[i, Col(i, j + 1)])
                {
                    dp[i, Col(i, j + 1)] = current + gapPenalty;
                    back[i, Col(i, j + 1)] = 3;
                }
            }
        }

        if (!InBand(n, m) || dp[n, Col(n, m)] <= negInf / 2)
        {
            return result;
        }

        int ci = n;
        int cj = m;
        while (ci > 0 || cj > 0)
        {
            byte step = back[ci, Col(ci, cj)];
            if (step == 1 && ci > 0 && cj > 0)
            {
                int i = ci - 1;
                int j = cj - 1;
                double s = ScoreAt(i, j);
                double bestAlternative = double.NegativeInfinity;
                for (int jj = Math.Max(0, j - 15); jj <= Math.Min(m - 1, j + 15); jj++)
                {
                    if (jj != j)
                    {
                        bestAlternative = Math.Max(bestAlternative, ScoreAt(i, jj));
                    }
                }
                double margin = double.IsNegativeInfinity(bestAlternative)
                    ? 1.0
                    : Math.Min(s - bestAlternative, 1.0);
                double confidence = Math.Clamp(0.35 + 0.28 * s + 0.25 * margin, 0.05, 0.98);
                result[i] = new EnAnchor(oldEn[j], Math.Round(confidence, 3), Math.Round(s, 3));
                ci--;
                cj--;
            }
            else if (step == 2 && ci > 0)
            {
                ci--;
            }
            else if (step == 3 && cj > 0)
            {
                cj--;
            }
            else
            {
                break; // unreachable state; fail closed with partial map
            }
        }

        return result;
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
