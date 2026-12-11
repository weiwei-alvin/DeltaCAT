# Evidence: Ticket 15 — Desktop Numeric & Table Review and Update

- **Date:** 2026-12-10
- **Workspace:** `D:\Workplace\01_Projects\DeltaCat\DeltaCAT` (non-git workspace)
- **Status:** Implemented and Verified (AC07, AC15, AC16, AC17, AC18, AC19)

## 1. Environment Snapshot
- **OS:** `Microsoft Windows 10.0.26300 (X64)`
- **.NET SDK:** `10.0.404`
- **Microsoft Word:** `16.0.20625.20174` (COM `Word.Application 16.0`)

## 2. Implemented Changes
1. **Domain (`src/DeltaCAT.Domain/NumericReviewModels.cs`)** — Zero external references (no WPF, OpenXml, SQLite, or Word dependencies):
   - Added `NumericReviewItemKind`, `NumericReviewDisposition`, `TableCellStructureEvidence`, `NumericTableReviewItem`, `NumericTableReviewSession`, `NumericTableQaCheckItem`, and `NumericTableQaReport`.
2. **Application (`src/DeltaCAT.Application/NumericTableReviewUseCase.cs`)**:
   - Reused `NumericIntelligenceUseCase`, `ITableInventoryReader`, `IDocxInventoryReader`, `IRevisionProjector`, `TransactionalExportUseCase`, `ApplyPatchPlanUseCase`, and `ITmSink`.
   - Enforced table header/row-label/merge-span (`gridSpan`, `vMerge`) and NIE classification evidence extraction, zero table-numeric TM pollution (`NoneNumericTableCell` never enters `ITmSink`), fail-closed gates on ambiguity/column mismatch/missing values/scale mismatch/nested & irregular tables, hash-bound manual confirmation & reopen/stale invalidation, Redline & TrackRevisions patching via `ReplaceCellTextPatch` / `ReplaceTextPatch`, and independent post-update NIE QA (`VerifyPostUpdateOutput`: Value, Unit, Calendar, Precision, Column Semantics, Merge Preservation, TrackRevisions Reject-to-Original fidelity, Zero TM Pollution).
3. **Desktop (`src/DeltaCAT.Desktop`)**:
   - `ViewModels/NumericTableReviewViewModels.cs`, `Views/NumericTableReviewView.xaml`, `Views/NumericTableReviewView.xaml.cs`: Added `5. Numeric & Table` view showing multi-layer headers, row labels, merge spans, NIE classification evidence, explicit manual confirmation checkbox, live Redline/TrackRevisions previews, independent post-update QA results, TM isolation summary, and audit trail.
   - Wired `DesktopServiceFactory.cs`, `ViewModels/WorkbenchViewModels.cs` (`MainShellViewModel`), `MainWindow.xaml`, and `App.xaml.cs` (`--view numeric` smoke mode).
4. **Tests**:
   - `tests/DeltaCAT.Tests/NumericTableReviewTests.cs` (4 tests)
   - `tests/DeltaCAT.Desktop.Tests/NumericTableReviewViewModelTests.cs` (2 tests)

## 3. Build & Automated Test Verification
- `dotnet build --no-restore -m:1`:
  - **Exit code:** `0` (`0 個錯誤`, 0 C# warnings; offline `NU1900` NuGet audit warning only)
- `dotnet test --no-build --filter "FullyQualifiedName~NumericTableReview|FullyQualifiedName~NumericIntelligence|FullyQualifiedName~TableCellPatcher" --verbosity normal`:
  - `DeltaCAT.Tests`: **11 passed**, 0 failed, 0 skipped
  - `DeltaCAT.Desktop.Tests`: **2 passed**, 0 failed, 0 skipped
- `dotnet test --no-build --filter "FullyQualifiedName!~ImageReviewAndReplace" --verbosity normal`:
  - `DeltaCAT.Tests`: **90 passed**, 0 failed, 0 skipped (86 existing + 4 T-15)
  - `DeltaCAT.Desktop.Tests`: **17 passed**, 0 failed, 0 skipped (13 existing + 2 T-15 + 2 T-16)
  - **Filtered Total:** **107 passed**, 0 failed, 0 skipped
  - *(Note: An earlier unfiltered `dotnet test --no-build` run observed 1 failure in `DeltaCAT.Tests.ImageReviewAndReplaceTests.StageConfirmAndApply_OnlyConfirmedSharedReference_LeavesSiblingAndMediaUntouched` owned by T-16.)*

## 4. Live Desktop Smoke & Visual Screenshot Inspection
- Command: `DeltaCAT.Desktop.exe --capture-screenshot ...\t15-numeric-table-review.png --view numeric --demo-fixture ...\tests\fixtures\synthetic\n01-n12 --workspace %TEMP%\deltacat-t15-smoke-... --width 1480 --height 900 --review-out ...\numeric-audit.json --redline-out ...\n02-desktop-redline.docx --tracked-out ...\n02-desktop-tracked.docx`
- **Exit code:** `0` (`lingeringDesktop=0`, `fixtureCount=38`, `allPrePostFixtureHashesIdentical=true`)
- Visual inspection of `03_Validation/evidence/T-15/t15-numeric-table-review.png`:
  - Clean `5. Numeric & Table` tab active, displaying `n02` queue (`Unchanged` `50,000` under `Fiscal Year > 2025`, `Applied` `56,000` under `Fiscal Year > 2026`), `Row Label: Operating Revenue (NT$ Thousands)`, `Merge Span: cell(gridSpan=1, vMerge=none); header(Fiscal Year:gridSpan=2)`, NIE evidence list, `TM Entries: 0 | Table-Numeric TM Pollution: 0 (Zero Pollution Verified)`, Redline/Tracked previews, `Independent NIE QA: PASS (2/2 passed, 0 failed, 0 blocked)`, and audit history with zero overlap/clipping.

## 5. Real Windows Word (`WINWORD.EXE` 16.0) Verification
Source: `03_Validation/evidence/T-15/word-check.json`
- Pre-existing PID check: `beforeWinwordPids=[28180, 29504]`, `afterWinwordPids=[28180, 29504]`, `newLingeringWinwordPids=[]` (`allOpenedWithoutRepair=true`).
- `n02-desktop-redline.docx`:
  - `openedWithoutRepair=true`
  - `tableRow3Col2Historical="50,000"` (`historicalPreserved=true`)
  - `tableRow3Col3Updated="56,000"` (`updatedCorrect=true`, `tableRow3Col3ColorBgr=255`, `isRedFf0000=true`)
  - `header2025="2025"`, `header2026="2026"`
- `n02-desktop-tracked.docx`:
  - `openedWithoutRepair=true`
  - `trackRevisionsEnabled=true`
  - `revisionCount=2`
  - Accept All (`n02-desktop-accepted.docx`): `acceptedRow3Col2="50,000"`, `acceptedRow3Col3="56,000"`, `acceptedMatchesExpected=true`
  - Reject All (`n02-desktop-rejected.docx`): `rejectedRow3Col2="50,000"`, `rejectedRow3Col3="52,000"`, `rejectedRestoredOriginal=true`

## 6. Fixture SHA-256 Invariance & Evidence Hashes
Source: `03_Validation/evidence/T-15/hashes.json`
- `allPrePostHashesIdentical=true` (all 38 synthetic `.docx` files across `n01-n12` and `s06` stayed byte-identical).
- Generated evidence artifacts:
  - `03_Validation/evidence/T-15/n02-desktop-accepted.docx`: `d3e217c3ab2ebb120ab18b8d27358a156a22ac341d82dcb685c4538297110651`
  - `03_Validation/evidence/T-15/n02-desktop-redline.docx`: `04a74603a641e81d5034e9425e4ad8ee45a9c555b65f163e53191faa39aee655`
  - `03_Validation/evidence/T-15/n02-desktop-rejected.docx`: `001f7650ad99fbb4b44b19e0f534de3ec166b94f672190bb99a92314e396aa3a`
  - `03_Validation/evidence/T-15/n02-desktop-tracked.docx`: `8d73952f09400c85e8a7932e96c13b6a633120be438d2f370950d9bcbf4b1b00`
  - `03_Validation/evidence/T-15/numeric-audit.json`: `a75ca9fc9e6c0bc51f5b1106d369a61d91f67ddad812185cab007b887364a758`
  - `03_Validation/evidence/T-15/t15-numeric-table-review.png`: `d935585c418947a709de87a0c499f322acd0531b22592fa75aec92c0294ba90f`
  - `03_Validation/evidence/T-15/word-check.json`: `3ddfb0a0bef27d821efb8015d2f66fc86c0a792aa5bd3948b55c893e5917e164`
