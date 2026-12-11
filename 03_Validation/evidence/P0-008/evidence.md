# Evidence — P0-008（Ticket 08：跨語對齊與人工確認）

- **工單**：P0-008（Ticket 08: `08-cross-language-alignment.md`）
- **日期**：2026-12-09 (UTC: 2026-12-09T08:50Z)
- **commit**：N/A（non-git workspace）
- **OS**：Microsoft Windows 10.0.26300 (`X64`)
- **.NET SDK**：`10.0.404`（`C:\Program Files\dotnet\sdk\10.0.404`）
- **Word 版本**：`16.0.20625.20174`（`C:\Program Files\Microsoft Office\Root\Office16\WINWORD.EXE`）
- **OpenXML SDK**：`DocumentFormat.OpenXml 3.5.1`
- **Status**：PENDING INDEPENDENT REVIEW（builder self-run PASS）
- **Reviewer**：`verifier`（待獨立驗收）

## Fixture SHA-256（Pre/Post 不變性驗證）

| Fixture | Path | Pre SHA-256 | Post SHA-256 | Unchanged |
|---|---|---|---|---|
| `old_zh.docx` | `tests/fixtures/synthetic/s08-align/old_zh.docx` | `ba30c9514537a469c40430b97460c9e1ff6eee429b3a5dab049a0cfe2c237c56` | `ba30c9514537a469c40430b97460c9e1ff6eee429b3a5dab049a0cfe2c237c56` | `True` |
| `new_zh.docx` | `tests/fixtures/synthetic/s08-align/new_zh.docx` | `260071e9301320a25908cf4f60851d280e6f3dadbf3e3da100e202658b6bcfb3` | `260071e9301320a25908cf4f60851d280e6f3dadbf3e3da100e202658b6bcfb3` | `True` |
| `old_en.docx` | `tests/fixtures/synthetic/s08-align/old_en.docx` | `857cb7ae0a1c5cfbe1ffd0dd91882941d09749f4980d1dfae2e8e29cba6fbb89` | `857cb7ae0a1c5cfbe1ffd0dd91882941d09749f4980d1dfae2e8e29cba6fbb89` | `True` |
| `comparison-contradictory.docx` | `tests/fixtures/synthetic/s08-align/comparison-contradictory.docx` | `a1899d633ad9664470f9751afb06edde179897facc3b7ebdf2140bd1776be7d3` | `a1899d633ad9664470f9751afb06edde179897facc3b7ebdf2140bd1776be7d3` | `True` |

## 執行命令與實際結果

| Command | Exit Code | Expected | Actual | Result |
|---|---:|---|---|---|
| `dotnet build --no-restore` | 0 | 0 errors under `TreatWarningsAsErrors=true` | 0 errors | PASS |
| `dotnet test --no-build --verbosity normal` | 0 | 71/71 tests pass (0 failed, 0 skipped) | 71 passed, 0 failed, 0 skipped | PASS |
| `dotnet run --no-build --project src/DeltaCAT.Cli -- align compare --old-zh ... --new-zh ... --old-en ... --exclude "壹、致股東會報告書" --exclude "I. Letter to Shareholders" --out .../candidates.json` | 0 | 12 candidates (`Excluded`:2, `Unchanged`:2, `Modified/AutoReady`:1, `Blocked/DuplicateParagraphBlocked`:2, `Moved`:1, `Split`:1, `Merged`:1, `Added`:1, `Deleted`:1) | All 12 classified cleanly; only `Modified` emits `ProposedPatchLocator` (`candidates.json`) | PASS |
| `dotnet run --no-build --project src/DeltaCAT.Cli -- align compare --new-zh ... --old-en ... --exclude ...` (missing `old_zh`) | 0 | Fail-closed: `MissingOldZhRequiresConfirmation`, `autoEmitCount=0` | `globalBlockReasons=[MissingOldZhRequiresConfirmation]`, `autoEmitCount=0` (`alignment-comparison.json`) | PASS |
| `dotnet run --no-build --project src/DeltaCAT.Cli -- align confirm --report .../candidates.json --confirmations ...` (`Split` 1:N + `Merged` N:1) | 0 | `succeeded=true`, `confirmedCount=2`, unique verified `BlockLocator`s | `succeeded=true`, `confirmedCount=2` (`alignment-comparison.json`) | PASS |
| `dotnet run --no-build --project src/DeltaCAT.Cli -- align compare ... --comparison .../comparison-contradictory.docx` | 3 | Blocked with `ContradictoryComparison` | `exit=3`, `ContradictoryComparison` (`negative-mismatch.json`) | PASS |
| `dotnet run --no-build --project src/DeltaCAT.Cli -- align confirm` with stale `expectedOldEnHashes` | 3 | Blocked with `StaleLocator` | `exit=3`, `StaleLocator` (`negative-mismatch.json`) | PASS |
| `dotnet run --no-build --project src/DeltaCAT.Cli -- align confirm` targeting `Excluded` item | 3 | Blocked with `ProtectedBoundaryCrossed` | `exit=3`, `ProtectedBoundaryCrossed` (`negative-mismatch.json`) | PASS |
| `dotnet run --no-build --project src/DeltaCAT.Cli -- patch redline` (applying only approved `Modified` `/w:document/w:body/w:p[5]`) + `docx inspect` | 0 | Excluded section `I. Letter to Shareholders` (`p[1]`, `p[2]`) text & hashes 100% unchanged; `/w:document/w:body/w:p[5]` updated | `excludedSectionIdentical=true` (`excludedBeforeCount=2`, `excludedAfterCount=2`), target updated (`excluded-section-diff.json`) | PASS |

## AC 對照

| AC / Scenario | Expected | Actual | Result |
|---|---|---|---|
| AC02 (S01, S02, S05) | `Unchanged` preserves `old_en` (0 patch); `Modified` (`113->114` while preserving historical `112`) aligned structurally; `Moved`, `Split` (1:N), `Merged` (N:1), `Added`, `Deleted` classified and gated (`NeedsReview`, `CanAutoEmitPatch=false`) until manual confirmation upgrades to verified `BlockLocator`s | Verified in `CrossLanguageAlignmentTests`, `CliSmokeTests`, and CLI runs (`candidates.json`, `alignment-comparison.json`) | PASS |
| AC06 (S09) | Excluded sections (`壹、致股東會報告書` / `I. Letter to Shareholders`) emit 0 patches, reject manual patch confirmation, and remain byte/hash-identical in English output | `Excluded` emitted 0 locators; confirmation returned `exit=3` (`ProtectedBoundaryCrossed`); post-patch `p[1]`/`p[2]` hashes identical (`excluded-section-diff.json`) | PASS |
| AC12 (S01, S09) | Fail-closed blocking for duplicate paragraphs (`DuplicateParagraphBlocked`), low-confidence candidates (`LowConfidenceRequiresReview`), missing `old_zh` (`MissingOldZhRequiresConfirmation`), contradictory comparison (`ContradictoryComparison`), and stale hashes (`StaleLocator`) | Verified in unit tests and negative CLI runs (`negative-mismatch.json`) | PASS |

## 證據路徑

- [candidates.json](candidates.json)
- [alignment-comparison.json](alignment-comparison.json)
- [negative-mismatch.json](negative-mismatch.json)
- [excluded-section-diff.json](excluded-section-diff.json)
- [hashes.json](hashes.json)
