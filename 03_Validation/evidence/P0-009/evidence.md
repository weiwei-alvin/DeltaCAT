# Evidence — P0-009（Ticket 10：交易式輸出與 Windows Word 驗收 Gate）

- **工單**：P0-009（Ticket 10: `10-transactional-word-gate.md`，P0 總閘門）
- **日期**：2026-12-09 (UTC: 2026-12-09T09:05Z)
- **commit**：N/A（non-git workspace）
- **OS**：Microsoft Windows 10.0.26300 (`X64`)
- **.NET SDK**：`10.0.404`（`C:\Program Files\dotnet\sdk\10.0.404`）
- **Word 版本**：`16.0.20625.20174`（COM `Word.Application` `16.0`）
- **OpenXML SDK**：`DocumentFormat.OpenXml 3.5.1`
- **Status**：PENDING INDEPENDENT REVIEW（builder self-run PASS）
- **Reviewer**：`verifier`（待獨立驗收）

## Fixture & Output SHA-256

| Artifact | Path | Pre SHA-256 | Post SHA-256 | Status |
|---|---|---|---|---|
| Input `p0-009/old_zh.docx` | `tests/fixtures/synthetic/p0-009/old_zh.docx` | `727dcfaa53d3240d6555925b6827dab76ada0086ae133919c8f4eddd7d689ff7` | `727dcfaa53d3240d6555925b6827dab76ada0086ae133919c8f4eddd7d689ff7` | Input unchanged |
| Input `p0-009/new_zh.docx` | `tests/fixtures/synthetic/p0-009/new_zh.docx` | `f2d98402cccbffa1179d7fc143b8d46b2962329864bd7a3b6fa8a1ba517675cc` | `f2d98402cccbffa1179d7fc143b8d46b2962329864bd7a3b6fa8a1ba517675cc` | Input unchanged |
| Input `p0-009/old_en.docx` | `tests/fixtures/synthetic/p0-009/old_en.docx` | `53a03080c14d022998bb89426b57793a0d04cfb1276cf662ccf59ea413cde236` | `53a03080c14d022998bb89426b57793a0d04cfb1276cf662ccf59ea413cde236` | Input unchanged |
| Published `numeric-patch-redline.docx` | `03_Validation/evidence/P0-009/numeric-patch-redline.docx` | N/A | `8858fdd08990590fcd65b7e806db15bfd3e382e033c642a9d435bc342addcf91` | Staged & published (`newError=0`) |
| Published `numeric-patch-tracked.docx` | `03_Validation/evidence/P0-009/numeric-patch-tracked.docx` | N/A | `0359f80301f197fbb0531f2761019e86108ffadf4883ee3a0fc3bfadd12ce4f3` | Staged & published (`newError=0`) |
| Word Accepted `numeric-patch-accepted.docx` | `03_Validation/evidence/P0-009/numeric-patch-accepted.docx` | N/A | `0da4e8bd3c18305201c7ba92c457b402b89b3baf9d0c5185ef062aa69737aa56` | Word `AcceptAllRevisions()` verified |
| Word Rejected `numeric-patch-rejected.docx` | `03_Validation/evidence/P0-009/numeric-patch-rejected.docx` | N/A | `0b3c0e1b3e70fe2403db30c43ebfacf1d47a5413e9f7831d31603f70a84eed4b` | Word `RejectAllRevisions()` verified |

## 執行命令與實際結果

| Command | Exit Code | Expected | Actual | Result |
|---|---:|---|---|---|
| `dotnet build --no-restore` | 0 | 0 errors under `TreatWarningsAsErrors=true` | 0 errors | PASS |
| `dotnet test --no-build --verbosity normal` | 0 | 80/80 tests pass (0 failed, 0 skipped) | 80 passed, 0 failed, 0 skipped | PASS |
| `dotnet run --no-build --project src/DeltaCAT.Cli -- export publish` (`Redline` on `p0-009/old_en.docx`, gated by `P0-010/qa-report.json`, allow-part `/word/document.xml`) | 0 | `status=PUBLISHED`, `stagingCleanedUp=true`, `validationNewErrorCount=0`, non-target parts unchanged | `exit=0`, `status=PUBLISHED`, `validationNewErrorCount=0`, `export-redline-report.json` | PASS |
| `dotnet run --no-build --project src/DeltaCAT.Cli -- export publish` (`TrackRevisions` on `p0-009/old_en.docx`, gated by `P0-010/qa-report.json`, allow-part `/word/document.xml`, `/word/settings.xml`, `/word/_rels/document.xml.rels`, `/[Content_Types].xml`) | 0 | `status=PUBLISHED`, `stagingCleanedUp=true`, `validationNewErrorCount=0`, `numbering.xml`/`styles.xml`/`_rels/.rels` unchanged | `exit=0`, `status=PUBLISHED`, `validationNewErrorCount=0`, `export-tracked-report.json` | PASS |
| Fault injection CLI runs (`expectedHashMismatch`, `injectedSourceDrift`, `injectedMidFlightValidationFailure`, `unresolvedNieQaFailure`, plus xUnit `FileShare.None` destination lock) | 3 (all) | All fault-injection runs refuse publish (`BLOCKED`), preserve existing destination & source SHA-256, and clean up staging dir | All exited `3` (`SourceHashDrift`, `ExportFaultInjected`, `NumericQaFailed`, `DestinationFileLocked`), `destinationUnchanged=True`, `SRC_UNCHANGED=True` (`fault-tests.json`) | PASS |
| Real Windows Word COM STA check (`Word.Application` `16.0`) across all 9 P0 outputs (`P0-003`..`P0-007` + `P0-009`) | 0 | `allOpenedWithoutRepair=true`, `newLingeringWinwordPids=[]`, `numeric-patch-tracked.docx` (`revisionCount=12`) accepts to `Year: 2026` / `NT$5.6 billion` / `13.0%` / `(1,500)` / `13,456` and rejects to `Year: 2025` / `NT$5.0 billion` / `12.5%` / `(1,200)` / `12,345` | `docs=9`, `allOpenedWithoutRepair=True`, `newLingering=0`, all 7 accepted & 5 rejected assertions `true` (`word-gate-check.json`) | PASS |

## AC 對照

| AC | Expected | Actual | Result |
|---|---|---|---|
| AC05 | Non-target ZIP part payload hashes unchanged; zero new SDK errors (`validationNewErrorCount=0`); Word opens cleanly without repair prompt | Verified in `export-redline-report.json`, `export-tracked-report.json`, and `word-gate-check.json` (`allOpenedWithoutRepair=true`) | PASS |
| AC14 | Hash drift, locked destination (`FileShare.None`), or mid-flight failure refuses publish, cleans staging temp, and preserves source & existing destination SHA-256 | Verified in `TransactionalExportGateTests` + CLI `fault-tests.json` (`f1..f4 exit=3`, `destinationUnchanged=True`) | PASS |
| AC15 | All numeric/structural findings disposed (`mapped`/`excluded`/`blocked`/`unchanged`); unresolved QA blockers refuse formal delivery | Verified via `qa-gate-report.json` (`25/25 PASS`) and `UnresolvedQaBlockers` / `NumericQaFailed` gate checks (`exit=3`) | PASS |
| AC16–AC19 | N01–N12 & numeric `Redline` + `TrackRevisions` patches open and Accept/Reject accurately in real Windows Word | Verified in `word-gate-check.json` + `qa-gate-report.json` | PASS |

## 證據路徑

- [p0-gate-report.md](p0-gate-report.md)
- [word-gate-check.json](word-gate-check.json)
- [export-redline-report.json](export-redline-report.json)
- [export-tracked-report.json](export-tracked-report.json)
- [fault-tests.json](fault-tests.json)
- [qa-gate-report.json](qa-gate-report.json)
- [hashes.json](hashes.json)
- [numeric-patch-redline.docx](numeric-patch-redline.docx)
- [numeric-patch-tracked.docx](numeric-patch-tracked.docx)
- [numeric-patch-accepted.docx](numeric-patch-accepted.docx)
- [numeric-patch-rejected.docx](numeric-patch-rejected.docx)
