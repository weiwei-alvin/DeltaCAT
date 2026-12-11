# Evidence: Ticket 14 — Review & Apply Text Change in Desktop Workbench

- **Date:** 2026-12-09
- **Workspace:** `D:\Workplace\01_Projects\DeltaCat\DeltaCAT` (non-git workspace)
- **Status:** Implemented and Verified (AC03, AC04, AC10)

## 1. Environment Snapshot
- **OS:** `Microsoft Windows 10.0.26300 (X64)`
- **.NET SDK:** `10.0.404`
- **Microsoft Word:** `16.0.20625.20174` (COM `Word.Application 16.0`)

## 2. Implemented Changes
1. **Domain (`src/DeltaCAT.Domain/ReviewApplyModels.cs`)** — Zero external references (no Word, WPF, OpenXml, or SQLite dependencies):
   - Added `ReviewDisposition` (`Pending`, `NeedsManualInput`, `Approved`, `StaleInvalidated`, `Reopened`, `Applied`, `Blocked`), `PatchLifecycleStatus`, `ReviewOperationKind`, `ApprovalFingerprint`, `PatchPreview`, and `TextReviewItem`.
2. **Application (`src/DeltaCAT.Application/TextReviewAndApplyUseCase.cs`, `src/DeltaCAT.Application/TransactionalExportUseCase.cs`)**:
   - Added `IReviewRepository` and `TextReviewAndApplyUseCase` (`CreateReviewItem`, `BuildPreview`, `ApproveItem`, `ValidateFreshness`, `ReopenItem`, `ApplyApprovedDrafts`) enforcing low-confidence manual gate, SHA-256 source/segment hash-bound approval, stale invalidation, reopen/void patch lifecycle, and Redline (`FF0000`) / TrackRevisions (`w:ins` / `w:del`) apply.
   - Updated `TransactionalExportUseCase` `TrackRevisions` projection check so `UnsupportedBoundaryKind.ParagraphMarkRevision` is permitted only when `stagedPlan.Mode == OutputMode.TrackRevisions && (stagedPlan.InsertBlocks.Count > 0 || stagedPlan.DeleteBlocks.Count > 0)`.
3. **Infrastructure (`src/DeltaCAT.Infrastructure/LocalProjectRepository.cs`)**:
   - Extended SQLite schema (v3) with `TextReviewItems` table (`PRAGMA foreign_keys = ON;`, `ON DELETE CASCADE`) and implemented `IReviewRepository` (`SaveReviewState`, `GetReviewItems`, `GetAuditEvents(Guid)`).
4. **Desktop (`src/DeltaCAT.Desktop`)**:
   - `Services/DesktopServiceFactory.cs`, `ViewModels/ReviewAndApplyViewModels.cs`, `ViewModels/WorkbenchViewModels.cs`, `Views/ReviewAndApplyView.xaml`, `Views/ReviewAndApplyView.xaml.cs`, `MainWindow.xaml`, `App.xaml.cs`:
   - Added `4. Review & Apply` tab with low-confidence manual gate, hash-bound approval, Redline (`FF0000`) and TrackRevisions (`w:ins`/`w:del`) previews, reopen/void patch, stale simulation, Redline & Tracked DOCX apply, SQLite audit log viewer, and `--view review --demo-fixture ... --review-out ... --redline-out ... --tracked-out ...` smoke mode.
5. **Tests**:
   - `tests/DeltaCAT.Tests/TextReviewAndApplyTests.cs`
   - `tests/DeltaCAT.Desktop.Tests/ReviewAndApplyViewModelTests.cs`

## 3. Build & Automated Test Verification
- `dotnet build --no-restore -m:1`:
  - **Exit code:** `0` (`0 個錯誤`)
- `dotnet test --no-build --verbosity normal`:
  - `DeltaCAT.Tests`: **86 passed**, 0 failed, 0 skipped
  - `DeltaCAT.Desktop.Tests`: **13 passed**, 0 failed, 0 skipped
  - **Total:** **99 passed**, 0 failed, 0 skipped

## 4. Live Desktop Smoke & Visual Screenshot Inspection
- Command: `DeltaCAT.Desktop.exe --capture-screenshot ...\t14-review-apply.png --view review --demo-fixture ...\tests\fixtures\synthetic\s05 --width 1480 --height 900 --review-out ...\review-audit.json --redline-out ...\s05-desktop-redline.docx --tracked-out ...\s05-desktop-tracked.docx`
- **Exit code:** `0` (`lingeringDesktop=0`)
- Visual inspection of `03_Validation/evidence/T-14/t14-review-apply.png`:
  - Clean `4. Review & Apply` UI showing `InsertBlock` / `DeleteBlock` / `Modify` (`Applied`) and low-confidence `Modify` (`Reopened`), Redline (`FF0000`) and Tracked (`w:ins`/`w:del`) previews, SQLite audit history, zero overlap/clipping.

## 5. Real Windows Word (`WINWORD.EXE` 16.0) Verification
Source: `03_Validation/evidence/T-14/word-check.json`
- Pre-existing PID check: `beforeWinwordPids=[37452]`, `afterWinwordPids=[37452]`, `newLingeringWinwordPids=[]` (`allOpened=True`).
- `s05-desktop-redline.docx`:
  - `openedWithoutRepair=true`
  - `hasInserted=true`
  - `deletedRemoved=true`
  - `adjacentPreserved=true`
  - `modifiedFinal=true`
- `s05-desktop-tracked.docx`:
  - `openedWithoutRepair=true`
  - `trackRevisionsEnabled=true`
  - `revisionCount=4`
  - Accept All (`s05-desktop-accepted.docx`): `acceptedHasInserted=true`, `acceptedDeletedRemoved=true`, `acceptedAdjacentPreserved=true`, `acceptedModifiedFinal=true`
  - Reject All (`s05-desktop-rejected.docx`): `rejectedInsertedRemoved=true`, `rejectedOriginalRestored=true`, `rejectedFinalRestored=true`

## 6. Fixture SHA-256 Invariance & Evidence Hashes
Source: `03_Validation/evidence/T-14/hashes.json`
- `allPrePostHashesIdentical=true`:
  - `tests/fixtures/synthetic/s05/golden_en.docx`: `11442e39326bfa4e038e34a464e7fcf6f2ec6ea98e416b8f1a5fd5dea3eac8ea`
  - `tests/fixtures/synthetic/s05/old_en.docx`: `8edbaed09e31bc981c7a8ebe49edd80e29c97af8ccd73d61ba352286ccf7a426`
- Generated evidence artifacts:
  - `03_Validation/evidence/T-14/review-audit.json`: `2e4ca45b3ec1e0d450752c8e155614d57f184df7bf78e46518ac73501c34a9c1`
  - `03_Validation/evidence/T-14/s05-desktop-accepted.docx`: `24968a44b2fe48f16ea70893db87cf16179e5d448c7e8abd7cdefa50f88b7dec`
  - `03_Validation/evidence/T-14/s05-desktop-redline.docx`: `f4df6675fabeed6318f422d5c597cdfc71daf418015618e29a961c40e7335f96`
  - `03_Validation/evidence/T-14/s05-desktop-rejected.docx`: `5a42cbbdafe832c3af13e445d6488f71a1153ddb8312d98aa666a2002e8e2ca4`
  - `03_Validation/evidence/T-14/s05-desktop-tracked.docx`: `d45690f3f0d8e160ca34e339cd2437e190ca9e5af109084d690e2ca43a79b7fb`
  - `03_Validation/evidence/T-14/t14-review-apply.png`: `9b49f4d985f91f4ae8fef17bf2c1950f5669c811fd954c5097d703a6b133adcd`
  - `03_Validation/evidence/T-14/word-check.json`: `992bb2c431e41a230bd2b4a4ee04fa316f7e8c664c3291ae67d6ce14b5642898`
