# Evidence — P0-004（Ticket 04：Word 原生文字追蹤修訂）

- **工單**：P0-004（Ticket 04: `04-word-native-revisions.md`）
- **日期**：2026-12-09 (UTC: 2026-12-08T17:22Z)
- **commit**：N/A（non-git workspace）
- **OS**：Microsoft Windows 11 (`10.0.26300.0`, `X64`)
- **.NET SDK**：`10.0.404`（`C:\Program Files\dotnet\sdk\10.0.404`）
- **Word 版本**：`16.0.20625.20174`（COM `Word.Application` `16.0` / `16.0.20625`）
- **OpenXML SDK**：`DocumentFormat.OpenXml 3.5.1`
- **Status**：PENDING INDEPENDENT REVIEW（builder self-run PASS）
- **Reviewer**：`verifier`（待獨立驗收）

## Source & Output SHA-256

| Artifact | Path | Pre SHA-256 | Post SHA-256 | Invariant / Status |
|---|---|---|---|---|
| Source `s04-track/old_en.docx` | `tests/fixtures/synthetic/s04-track/old_en.docx` | `8114cb897fed3c710aa60307172505d9c53ff7bc95c4c88fd733ae4c7ac7cb01` | `8114cb897fed3c710aa60307172505d9c53ff7bc95c4c88fd733ae4c7ac7cb01` | Input unchanged (`True`) |
| Golden `s04-track/golden_en.docx` | `tests/fixtures/synthetic/s04-track/golden_en.docx` | `78b653ee48509ee285c113937e7f70e6d9b66fb743a6c6da73b604231eb36f18` | `78b653ee48509ee285c113937e7f70e6d9b66fb743a6c6da73b604231eb36f18` | Input unchanged (`True`) |
| Negative `s10/preexisting-revisions.docx` | `tests/fixtures/synthetic/s10/preexisting-revisions.docx` | `cb41b71d9d7b0df4da5ede5001bf008b455634c900fbe6efe194a5232172692a` | `cb41b71d9d7b0df4da5ede5001bf008b455634c900fbe6efe194a5232172692a` | Input unchanged (`True`) |
| Tracked output `s04-tracked.docx` | `03_Validation/evidence/P0-004/s04-tracked.docx` | N/A | `928395e20cc87762a4e5ad4a92bf4a850b06a16e2287ff2b15fee31ea87841c5` | Created (`ins=4`, `del=4`, `trackRevisions=true`) |

## Uncompressed ZIP Part Hash Comparison

| Part URI | Source SHA-256 | Output SHA-256 | Changed |
|---|---|---|---|
| `/word/document.xml` | `a9c0f6a84635aa597f0f7bfa71cecb8c3a94ae818ee18e8717043380dfcff434` | `1246853faa2798360b7f2a08500e40f248c61b7306605cf4f8cc16c51017f603` | `true` (`w:ins`/`w:del` emitted) |
| `/word/settings.xml` | *(absent in source)* | `ab67dfe55e82c1e0da0b7d3677fcd14308c795622a7bc6e234afb7d3b105f3c9` | `true` (`w:trackRevisions` enabled) |
| `/word/_rels/document.xml.rels` | `1e778584636333cf4ddf15d39ec3ed2456b96f86800d70b3b8984334323ba565` | `c2a777422c51b39ab0cef70be23cb5aa204b65477d6c01c6a7b6d20430bd89fa` | `true` (settings relationship added) |
| `/[Content_Types].xml` | `05c220edb903e5da02b31e071cae9464e9c7ec2540c0e992e10615aef510e12b` | `cad2aedbdfc12aec6a162ee91c29f2729910cd9444f7f777b47cdbdfeb2387da` | `true` (settings content type added) |
| `/word/header1.xml` | `55e2f6775999c0f5f3c06fda1ef3b29ad6af91d6193661dd64cbad814a84253e` | `55e2f6775999c0f5f3c06fda1ef3b29ad6af91d6193661dd64cbad814a84253e` | `false` |
| `/word/styles.xml` | `0b69bf0118c99383d291ab04e2a7af156ec8ea334a1372ac16f772aa3c58360c` | `0b69bf0118c99383d291ab04e2a7af156ec8ea334a1372ac16f772aa3c58360c` | `false` |
| `/_rels/.rels` | `dfe8ca92b00d3513ff30194bc94c45c589f059886a3fb8055a6c069d39abd478` | `dfe8ca92b00d3513ff30194bc94c45c589f059886a3fb8055a6c069d39abd478` | `false` |

## 執行命令與實際結果

| Command | Exit Code | Expected | Actual | Result |
|---|---:|---|---|---|
| `dotnet build --no-restore` | 0 | 0 errors under `TreatWarningsAsErrors=true` | 0 errors | PASS |
| `dotnet test --no-build --verbosity normal` | 0 | 55/55 tests pass (0 failed, 0 skipped) | 55 passed, 0 failed, 0 skipped | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- patch track` on `s04-track/old_en.docx` | 0 | `ins=4`, `del=4`, `trackRevisionsSettingEnabled=true`, `newSdkErrors=[]`, non-target parts unchanged | `exit=0`, `ins=4`, `del=4`, `trackRevisionsSettingEnabled=true`, `newErrorCount=0`, `oldInvariant=True` | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- patch track` on `s10/preexisting-revisions.docx` (default `Block`) | 3 | `BLOCKED` (`PreExistingRevisionsRequireBaseline`), source unchanged | `exit=3`, `blockReasons=["PreExistingRevisionsRequireBaseline"]`, `preexistingInvariant=True` | PASS |
| Windows STA `Word.Application` (`16.0.20625`) `AcceptAllRevisions()` & `RejectAllRevisions()` on `s04-tracked.docx` | 0 | `trackRevisionsEnabled=true`, `revisionsCount=8 -> 0`, `acceptMatchesGolden=true`, `rejectMatchesOld=true`, `newLingeringWinwordPids=[]` | All checks `true`, `s04-accepted.docx` & `s04-rejected.docx` saved cleanly, `newLingeringWinwordPids=[]` | PASS |

## AC 對照

| AC / Scenario | Expected | Actual | Result |
|---|---|---|---|
| AC04 & S04/S10 | `w:trackRevisions` enabled in `word/settings.xml`, real `w:ins`/`w:del` (`w:delText`) with unique IDs, author, UTC date; Word `AcceptAllRevisions()` matches `golden_en.docx` and `RejectAllRevisions()` matches `old_en.docx`; pre-existing revisions blocked by default and never silently accepted | Verified via `TrackedRevisionPatcherTests` (4/4), CLI smoke runs, and real Windows `WINWORD.EXE` COM verification (`word-revisions-check.json`) | PASS |

## 證據路徑

- [s04-tracked.docx](s04-tracked.docx)
- [s04-accepted.docx](s04-accepted.docx)
- [s04-rejected.docx](s04-rejected.docx)
- [word-revisions-check.json](word-revisions-check.json)
- [patch-report.json](patch-report.json)
- [part-hashes.json](part-hashes.json)
- [sdk-validation.json](sdk-validation.json)
- [xml-diff.txt](xml-diff.txt)
