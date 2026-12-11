# Evidence — P0-005（Ticket 05：段落新增與刪除）

- **工單**：P0-005（Ticket 05: `05-paragraph-insert-delete.md`）
- **日期**：2026-12-09 (UTC: 2026-12-08T17:30Z)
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
| Source `s05/old_en.docx` | `tests/fixtures/synthetic/s05/old_en.docx` | `8edbaed09e31bc981c7a8ebe49edd80e29c97af8ccd73d61ba352286ccf7a426` | `8edbaed09e31bc981c7a8ebe49edd80e29c97af8ccd73d61ba352286ccf7a426` | Input unchanged (`True`) |
| Golden `s05/golden_en.docx` | `tests/fixtures/synthetic/s05/golden_en.docx` | `11442e39326bfa4e038e34a464e7fcf6f2ec6ea98e416b8f1a5fd5dea3eac8ea` | `11442e39326bfa4e038e34a464e7fcf6f2ec6ea98e416b8f1a5fd5dea3eac8ea` | Input unchanged (`True`) |
| Redline `s05-redline.docx` | `03_Validation/evidence/P0-005/s05-redline.docx` | N/A | *(generated)* | `inserted=2`, `deleted=1` (physically removed) |
| Tracked `s05-tracked.docx` | `03_Validation/evidence/P0-005/s05-tracked.docx` | N/A | *(generated)* | `inserted=2`, `deleted=1`, `trackRevisions=true` |

## 執行命令與實際結果

| Command | Exit Code | Expected | Actual | Result |
|---|---:|---|---|---|
| `dotnet build --no-restore` | 0 | 0 errors under `TreatWarningsAsErrors=true` | 0 errors | PASS |
| `dotnet test --no-build --verbosity normal` | 0 | 58/58 tests pass (0 failed, 0 skipped) | 58 passed, 0 failed, 0 skipped | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- patch redline` (S05 insert 2 + delete 1) | 0 | `insertedBlockCount=2`, `deletedBlockCount=1`, `word/numbering.xml` & `word/styles.xml` unchanged, `newErrorCount=0` | `exit=0`, `sourceInvariant=True` | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- patch track` (S05 insert 2 + delete 1) | 0 | `insertedBlockCount=2`, `deletedBlockCount=1`, `trackRevisions=true`, `word/numbering.xml` & `word/styles.xml` unchanged | `exit=0`, `sourceInvariant=True` | PASS |
| Blocked negative CLI runs (`section-break-delete`, `duplicate-ambiguous`, `protected-bookmark-delete`) | 3 (all 3) | Explicit `BLOCKED` (`SectionBreakProtected`, `AmbiguousLocator`, `ProtectedBoundaryCrossed`) | All 3 exited `3` (`blocked-report.json`) | PASS |
| Windows STA `Word.Application` (`16.0`) Redline + Tracked `AcceptAllRevisions()` & `RejectAllRevisions()` | 0 | `redlineMatchesGolden=true`, `acceptMatchesGolden=true`, `rejectMatchesOld=true`, `revisionsAfterAccept=0`, `revisionsAfterReject=0`, `sections=2`, `newLingeringWinwordPids=[]` | All checks `true`; `s05-accepted.docx` & `s05-rejected.docx` saved; `newLingeringWinwordPids=[]` | PASS |

## AC 對照

| AC / Scenario | Expected | Actual | Result |
|---|---|---|---|
| AC04 & AC10 (S05) | Unique anchor insert inherits `ListParagraph` + `numId=1`; redline delete removes paragraph physically; tracked delete emits `w:pPr/w:rPr/w:del` + `w:del/w:delText` and terminal insert marks preceding paragraph mark so Word `AcceptAllRevisions()` and `RejectAllRevisions()` match golden/old with 0 remaining revisions, 0 blank lines, preserved numbering & section count; section-break/duplicate/protected blocked | Verified via `ParagraphInsertDeleteTests` (3/3), CLI smoke runs (`blocked-report.json`), and real Windows `WINWORD.EXE` COM verification (`word-check.json`, `block-comparison.json`) | PASS |

## 證據路徑

- [s05-redline.docx](s05-redline.docx)
- [s05-tracked.docx](s05-tracked.docx)
- [s05-accepted.docx](s05-accepted.docx)
- [s05-rejected.docx](s05-rejected.docx)
- [block-comparison.json](block-comparison.json)
- [blocked-report.json](blocked-report.json)
- [word-check.json](word-check.json)
- [part-hashes.json](part-hashes.json)
- [sdk-validation.json](sdk-validation.json)
