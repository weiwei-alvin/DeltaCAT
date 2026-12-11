# Evidence — P0-010（Ticket 09：數字上下文語意與路由驗證 NIE）

- **工單**：P0-010（Ticket 09: `09-numeric-context-routing.md`，依規範於 P0-009 Gate 前完成）
- **日期**：2026-12-09 (UTC: 2026-12-09T08:58Z)
- **commit**：N/A（non-git workspace）
- **OS**：Microsoft Windows 10.0.26300 (`X64`)
- **.NET SDK**：`10.0.404`（`C:\Program Files\dotnet\sdk\10.0.404`）
- **Word 版本**：`16.0.20625.20174`（`C:\Program Files\Microsoft Office\Root\Office16\WINWORD.EXE`，注：Word-specific patch 驗收於 P0-009 進行）
- **OpenXML SDK**：`DocumentFormat.OpenXml 3.5.1`
- **NIE Policy Version**：`1.0.0`（`pol-n01-n12-v1`，`approvedBy: nie-policy-board`）
- **Status**：PENDING INDEPENDENT REVIEW（builder self-run PASS）
- **Reviewer**：`verifier`（待獨立驗收）

## Fixture SHA-256（Pre/Post 不變性驗證）

- Fixture 目錄：`tests/fixtures/synthetic/n01-n12/`（共 `38` 檔：N01–N12 各 `old_zh.docx` / `new_zh.docx` / `old_en.docx` + `policy.json` + `expected-numeric.json`）
- 完整 38 檔 Pre/Post SHA-256 清單見 [manifest.json](manifest.json) 與 [hashes.json](hashes.json)；執行前後全部 `38/38` 檔 SHA-256 100% 一致（`allPrePostHashesIdentical: true`）。

## 執行命令與實際結果

| Command | Exit Code | Expected | Actual | Result |
|---|---:|---|---|---|
| `dotnet build --no-restore` | 0 | 0 errors under `TreatWarningsAsErrors=true` | 0 errors | PASS |
| `dotnet test --no-build --verbosity normal` | 0 | 75/75 tests pass (0 failed, 0 skipped) | 75 passed, 0 failed, 0 skipped | PASS |
| `dotnet run --no-build --project src/DeltaCAT.Cli -- nie analyze --suite-dir tests/fixtures/synthetic/n01-n12 --policy tests/fixtures/synthetic/n01-n12/policy.json --approve-tm-cases n06 --out 03_Validation/evidence/P0-010/actual-numeric.json --tm-log 03_Validation/evidence/P0-010/tm-fake-sink.log` | 0 | N01–N12 deterministic `decimal`/string decisions; `tm-fake-sink.log` records ONLY approved `n06` prose paragraph (`Entries=1`), 0 table numeric cells | `exit=0`, `Entries=1` (`case=n06`, `ApprovedFullParagraphOnly`, `zh="115年度合併營業收入為新台幣56億元，較去年成長。"`, `en="In 2026, consolidated operating revenue was NT$5.6 billion, growing year-over-year."`) | PASS |
| `dotnet run --no-build --project src/DeltaCAT.Cli -- nie verify --actual 03_Validation/evidence/P0-010/actual-numeric.json --expected 03_Validation/evidence/P0-010/expected-numeric.json --out 03_Validation/evidence/P0-010/qa-report.json` | 0 | Independent QA checks all `25` expected events (`Disposed=25`, `Failed=0`, `Blocked=0`) | `status=PASS`, `succeeded=True`, `totalExpectedEvents=25`, `disposedEvents=25`, `passedCount=25`, `failedCount=0`, `blockedCount=0` | PASS |
| Negative CLI runs (`unapprovedRocPolicyOnN01`, `tableNumericCellTmIsolationOnN07`, `duplicateAmbiguousBlockedN05`, `misplacedColumnBlockedN12`, `incompleteQaMissingExpectedEvents`) | `0` / `3` | Unapproved policy -> `UnapprovedPolicyRule` (`Entries=0`); `n07` table cell `--approve-tm` -> `Entries=0`; `n05` -> `DuplicateNumericConflict`; `n12` -> `ColumnMismatchBlocked`; incomplete QA verify -> `exit=3` (`FAIL`) | All 5 verified (`negative-tests.json`); `incompleteQa` exited `3`; `tmLog` `Entries=0` for `n01` unapproved & `n07` table cell | PASS |

## AC 與 N01–N12 對照

| AC / Scenario | Expected | Actual | Result |
|---|---|---|---|
| AC16 (N01–N05) | N01 跨 run (`年份：`/`115`/`年`) 合併判義 `Year: 2026`；N02 標籤/值格分離 + 多層合併表頭定位 (`財務年度 > 2026`)；N03 同表區分 `115`(Year->`2026`)、`115人`(Quantity->`115`)、`0115`(Identifier->`0115`)；N04 無標籤 `115` -> `Review`；N05 重複標題/目標 -> `Blocked` | `NumericIntelligenceTests` + `actual-numeric.json` + `qa-report.json` 全數通過 | PASS |
| AC17 (N06, N07) | N06 正文 `50億元->56億元` 精確 `decimal` 渲染 `NT$5.6 billion`，核准且 QA 通過後完整段落進 Fake TM Sink；N07 純表格數值格 `NoneNumericTableCell` 零寫入 TM | `tm-fake-sink.log` `Entries=1`（僅 `n06`），`n07` 即使傳入 `--approve-tm` 仍 `Entries=0` (`negative-tests.json`) | PASS |
| AC18 (N03, N08–N10) | 僅批准民國正年轉換；N08 歷史年度 `2024`/`2025` 不變、僅更新 `2026`；N09 `13.0%` 保留尾數零、`(1,500)` 保留括號負號、千元尺度 `56,000` 保持 `56,000`；N10 明確民國日 `2026-03-15`、`115.01.01` -> `Review`、期間 `2025-2026` | `NumericIntelligenceTests` + `qa-report.json` (`25/25 PASS`) | PASS |
| AC19 (N11, N12) | N11 嚴格區分 `0`、空白 `""`、`—`、`N/A`；N12 錯欄 (`ColumnMismatchBlocked`)、未批准規則 (`UnapprovedPolicyRule`)、來源/目標 hash 漂移 (`StaleLocator`)、漏值/錯值均被獨立 QA 檢出並阻擋 | `NumericIntelligenceTests` (`N12_And_IndependentQa_...`) + `negative-tests.json` | PASS |

## 失敗項（Negative / QA Gates Verified）

- Unapproved policy (`ApproveRocToGregorianPositiveYear=false`) on `n01`: `Blocked` (`UnapprovedPolicyRule`, `tmLog: Entries=0`).
- Incomplete QA (`nie verify` with 1/12 cases vs full `expected-numeric.json`): `exit=3` (`FAIL`, missing events detected cleanly).
- Misplaced column `2027` in `n12`: `Blocked` (`ColumnMismatchBlocked`).
- Ambiguous duplicate headers/targets in `n05`: `Blocked` (`DuplicateNumericConflict`).
- Pure table numeric cell `n07` with `--approve-tm`: `tmLog: Entries=0` (`TmRoute=NoneNumericTableCell`).

## 證據路徑

- [manifest.json](manifest.json)
- [expected-numeric.json](expected-numeric.json)
- [actual-numeric.json](actual-numeric.json)
- [negative-tests.json](negative-tests.json)
- [tm-fake-sink.log](tm-fake-sink.log)
- [qa-report.json](qa-report.json)
- [hashes.json](hashes.json)
