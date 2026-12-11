# Evidence — P0-006（Ticket 06：表格儲存格安全修補）

- **工單**：P0-006（Ticket 06: `06-table-cell-text.md`）
- **日期**：2026-12-09 (UTC: 2026-12-08T17:35Z)
- **commit**：N/A（non-git workspace）
- **OS**：Microsoft Windows 11 (`10.0.26300.0`, `X64`)
- **.NET SDK**：`10.0.404`（`C:\Program Files\dotnet\sdk\10.0.404`）
- **Word 版本**：`16.0.20625.20174`（COM `Word.Application` `16.0`）
- **OpenXML SDK**：`DocumentFormat.OpenXml 3.5.1`
- **Status**：PENDING INDEPENDENT REVIEW（builder self-run PASS）
- **Reviewer**：`verifier`（待獨立驗收）

## Source & Output SHA-256

| Artifact | Path | Pre SHA-256 | Post SHA-256 | Status |
|---|---|---|---|---|
| Source `s06/old_en.docx` | `tests/fixtures/synthetic/s06/old_en.docx` | `b207effedbcce43a8ab9a069ac264660ff4b9048407eed978e3b4ffce3edb758` | `b207effedbcce43a8ab9a069ac264660ff4b9048407eed978e3b4ffce3edb758` | Input unchanged (`True`) |
| Golden `s06/golden_en.docx` | `tests/fixtures/synthetic/s06/golden_en.docx` | `2ed9b81586c313c2ebe20c97dac04fd33ad4172fd492339b1f878bd3d650bbe1` | `2ed9b81586c313c2ebe20c97dac04fd33ad4172fd492339b1f878bd3d650bbe1` | Input unchanged (`True`) |

## 執行命令與實際結果

| Command | Exit Code | Expected | Actual | Result |
|---|---:|---|---|---|
| `dotnet build --no-restore` | 0 | 0 errors under `TreatWarningsAsErrors=true` | 0 errors | PASS |
| `dotnet test --no-build --verbosity normal` | 0 | 62/62 tests pass (0 failed, 0 skipped) | 62 passed, 0 failed, 0 skipped | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- docx tables` on `s06/old_en.docx` | 0 | 3 tables inventoried (`gridSpan`, `vMerge`, `tblHeader`, `cantSplit`, `HasNestedTables=true`, `HasIrregularGrid=true`) | `exit=0`, `table-structure.json` created | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- patch redline` on `s06/old_en.docx` (3 merged cells) | 0 | `replacedCellCount=3`, `numbering.xml`/`styles.xml` unchanged, `newErrorCount=0` | `exit=0`, `sourceInvariant=True` | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- patch track` on `s06/old_en.docx` (3 merged cells) | 0 | `replacedCellCount=3`, `ins=3`, `del=3`, `trackRevisions=true`, `newErrorCount=0` | `exit=0`, `sourceInvariant=True` | PASS |
| Blocked negative CLI runs (`nested-table`, `irregular-grid`, `structure-edit`) | 3 (all 3) | Explicit `BLOCKED` (`NestedTableUnsupported`, `IrregularTableGrid`, `TableStructureUpdateBlocked`) | All 3 exited `3` (`blocked-report.json`) | PASS |
| Windows STA `Word.Application` (`16.0`) Redline + Tracked `AcceptAllRevisions()` & `RejectAllRevisions()` | 0 | `redlineMatchesGolden=true`, `acceptMatchesGolden=true`, `rejectMatchesOld=true`, `tableCount=3`, `revisionsAfterAccept=0`, `revisionsAfterReject=0`, `newLingeringWinwordPids=[]` | All checks `true`, exact widths & cell values preserved, `newLingeringWinwordPids=[]` | PASS |

## AC 對照

| AC / Scenario | Expected | Actual | Result |
|---|---|---|---|
| AC07 (S06) | Logical cell targeting (`tableStructuralPath`, `logicalRowIndex`, `logicalColumnIndex`, `expectedCellHash`), preserving `tblGrid`, `gridSpan`, `vMerge`, `tcW`, shading, `tblHeader`/`cantSplit`, and non-target cells; nested tables, irregular grids, structural edits, and stale cell hashes blocked; Word renders cleanly | Verified via `TableCellPatcherTests` (4/4), CLI smoke runs, and real Windows `WINWORD.EXE` COM check (`word-table-check.json`) | PASS |

## 證據路徑

- [table-structure.json](table-structure.json)
- [s06-redline.docx](s06-redline.docx)
- [s06-tracked.docx](s06-tracked.docx)
- [s06-accepted.docx](s06-accepted.docx)
- [s06-rejected.docx](s06-rejected.docx)
- [blocked-report.json](blocked-report.json)
- [word-table-check.json](word-table-check.json)
- [part-hashes.json](part-hashes.json)
- [sdk-validation.json](sdk-validation.json)
- [xml-diff.txt](xml-diff.txt)
