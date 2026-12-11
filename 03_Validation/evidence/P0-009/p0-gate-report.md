# DeltaCAT P0 Acceptance Gate Report (`P0-009`)

- **Gate Date**: 2026-12-09 (UTC: 2026-12-09T09:05Z)
- **Workspace**: `D:\Workplace\01_Projects\DeltaCat\DeltaCAT` (non-git)
- **Host Environment**:
  - OS: Microsoft Windows 10.0.26300 (`X64`)
  - .NET SDK: `10.0.404` (`C:\Program Files\dotnet\sdk\10.0.404`)
  - Microsoft Word: `16.0.20625.20174` (`C:\Program Files\Microsoft Office\Root\Office16\WINWORD.EXE`, COM `16.0`)
  - OpenXML SDK: `DocumentFormat.OpenXml 3.5.1`
  - SQLite: `Microsoft.Data.Sqlite 9.0.21`
- **Automated Suite Summary**: `dotnet test --no-build --verbosity normal` -> **80 passed, 0 failed, 0 skipped** (exit `0`)
- **Build Gate**: `dotnet build --no-restore` -> **0 errors** under `TreatWarningsAsErrors=true` (exit `0`)
- **P0 Gate Recommendation**: **PASS (Verified by `@verifier` #36; approved to proceed to Desktop Phase)**

## 1. End-to-End AC Coverage Matrix (`AC01`–`AC19`)

| AC | Scope / Requirement | P0 Ticket | Verification Result | Primary Evidence |
|---|---|---|---|---|
| AC01 | Multi-role 4-doc/3-doc import, SHA-256 invariance, contradictory comparison detection | P0-001, P0-002 | PASS | `P0-001/import-manifest.json`, `P0-002/evidence.md` |
| AC02 | Diff classification (`Unchanged`, `Modified`, `Added`, `Deleted`, `Moved`, `Split` 1:N, `Merged` N:1); `Unchanged` preserves `old_en` | P0-008 | PASS | `P0-008/candidates.json`, `P0-008/alignment-comparison.json` |
| AC03 | Local text redline patch (`FF0000`), non-target run colors preserved, explicit conflict policy | P0-003 | PASS | `P0-003/evidence.md`, `P0-003/word-check.json` |
| AC04 | Native Word Tracked Revisions (`w:ins`/`w:del`, `trackRevisions`), Accept/Reject projections & real Word Accept/Reject | P0-002, P0-004 | PASS | `P0-004/evidence.md`, `P0-004/word-revisions-check.json` |
| AC05 | Non-target ZIP part hashes unchanged, 0 new OpenXML SDK errors, Word opens without repair prompts | P0-003..P0-007, P0-009 | PASS | `P0-009/export-redline-report.json`, `P0-009/word-gate-check.json` |
| AC06 | Excluded sections marked `Excluded`, 0 patches emitted, English text & XML unchanged | P0-008 | PASS | `P0-008/excluded-section-diff.json` |
| AC07 | Table cell patch preserves grid/span/`vMerge` & non-target cells; nested/irregular/structure edits blocked | P0-006 | PASS | `P0-006/evidence.md`, `P0-006/word-table-check.json` |
| AC08 | Single-reference copy-on-write image replacement; shared/floating/tracked/external/corrupt handled safely | P0-007 | PASS | `P0-007/evidence.md`, `P0-007/word-image-check.json` |
| AC09 | Terminology export (CSV/XLSX) & glossary workflow | P1 Backlog | OUT OF P0 SCOPE | Deferred beyond P0 (not claimed) |
| AC10 | Paragraph insert/delete preserves numbering & section breaks; duplicate/bookmark/section-break blocked | P0-005 | PASS | `P0-005/evidence.md`, `P0-005/word-check.json` |
| AC11 | Incremental batch re-use & billable snapshot recovery | P1 Backlog | OUT OF P0 SCOPE | Deferred beyond P0 (not claimed) |
| AC12 | Fail-closed blocking on duplicates, low confidence, missing `old_zh`, contradictory comparison; manual confirm re-runnable | P0-008 | PASS | `P0-008/negative-mismatch.json`, `P0-008/alignment-comparison.json` |
| AC13 | Offline by default, zero outbound calls, explicit consent gate, AI never writes DOCX | P0-001 | PASS | `P0-001/evidence.md`, `OfflinePolicyTests` |
| AC14 | Fault injection (hash drift, locked destination, mid-flight failure), staging rollback, source invariance | P0-001, P0-009 | PASS | `P0-009/fault-tests.json`, `P0-009/hashes.json` |
| AC15 | All numeric/structural events explicitly disposed; unresolved QA blockers refuse formal delivery | P0-009, P0-010 | PASS | `P0-009/qa-gate-report.json`, `P0-010/qa-report.json` |
| AC16 | Split runs, multi-layer merged table headers, count vs ID disambiguation (`115` vs `115人` vs `0115`), ambiguous -> REVIEW/BLOCKED | P0-010 | PASS | `P0-010/actual-numeric.json`, `P0-010/negative-tests.json` |
| AC17 | Prose `50億元->56億元` (`NT$5.6 billion`) + verified full-paragraph TM sink vs pure table numeric zero-TM isolation | P0-010 | PASS | `P0-010/tm-fake-sink.log`, `P0-010/negative-tests.json` |
| AC18 | Approved ROC positive year, historical `2024`/`2025` invariance, `13.0%` precision, `(1,500)` negative, `千元` scale, explicit vs ambiguous dates | P0-010 | PASS | `P0-010/qa-report.json`, `P0-009/word-gate-check.json` |
| AC19 | Independent QA catches column mismatch, unapproved rule, hash drift, missing/mismatched values (`0` vs `""` vs `—` vs `N/A`) | P0-010 | PASS | `P0-010/qa-report.json` (`25/25 PASS`), `P0-010/negative-tests.json` |

## 2. Windows Word (`WINWORD.EXE` `16.0`) Gate Matrix & Layout Observations

All `9` supported P0 output documents opened cleanly via STA COM `Word.Application` (`OpenNoRepairDialog=$true`, `allOpenedWithoutRepair=true`, `beforeWinwordPids=[37452]`, `afterWinwordPids=[37452]`, `newLingeringWinwordPids=[]`):

| Gate Doc ID | Pages | Tables | Shapes | TrackRevisions | Revisions | Outcome |
|---|---:|---:|---:|---|---:|---|
| `P0-003-s03-redline` | 1 | 0 | 0 | `false` | 1 | Opened cleanly; redline text & surrogate emoji preserved |
| `P0-004-s04-tracked` | 1 | 0 | 0 | `true` | 8 | Opened cleanly; TrackRevisions enabled |
| `P0-005-s05-redline` | 2 | 0 | 0 | `false` | 0 | Page break / section structure preserved |
| `P0-005-s05-tracked` | 2 | 0 | 0 | `true` | 3 | Numbered insert/delete revisions tracked across 2 pages |
| `P0-006-s06-redline` | 1 | 3 | 0 | `false` | 0 | Merged/nested/irregular tables intact across 1 page |
| `P0-006-s06-tracked` | 1 | 3 | 0 | `true` | 6 | Table cell tracked revisions intact |
| `P0-007-s07-replaced` | 1 | 0 | 5 | `false` | 1 | 4 inline + 1 floating image rendered without repair |
| `P0-009-numeric-redline` | 1 | 1 | 0 | `false` | 0 | `Year: 2026`, `NT$5.6 billion`, `13.0%`, `(1,500)`, `13,456` updated; `2025` cols `(1,100)`, `11,000` preserved |
| `P0-009-numeric-tracked` | 1 | 1 | 0 | `true` | 12 | `AcceptAllRevisions()` -> all 7 numeric assertions `true`; `RejectAllRevisions()` -> all 5 baseline assertions `true` |

## 3. Fault Injection & Gate Controls Summary (`P0-009/fault-tests.json`)

- **Expected Source Hash Mismatch** (`exit=3`, `SourceHashDrift`): refused before staging; destination & source unchanged.
- **Injected Mid-Stage Source Drift** (`exit=3`, `SourceHashDrift`): staging cleaned (`stagingCleanedUp=true`); existing destination & source unchanged.
- **Injected Mid-Flight Validation Failure** (`exit=3`, `ExportFaultInjected`): staging cleaned; existing destination & source unchanged.
- **Unresolved NIE QA Failure** (`exit=3`, `NumericQaFailed`): refused formal delivery; existing destination & source unchanged.
- **Destination Exclusively Locked (`FileShare.None`)** (`TransactionalExportGateTests`): blocked (`DestinationFileLocked`), staging cleaned, prior destination byte-identical.
- **Whitelist Part Check**: verified `ProtectedBoundaryCrossed` blocks unexpected mutations when part URI is outside `--allow-part`.

## 4. Sign-Off Checklist

- [x] Synthetic suite (`80/80` tests pass, `0` skipped, `0` failed)
- [x] NIE full manifest QA (`25/25` expected events disposed & `PASS`, fake TM sink isolated)
- [x] Transactional Stage -> Validate -> Publish + fault injection verified
- [x] Real Windows Word (`WINWORD.EXE`) opened all `9` supported P0 artifacts with zero repair dialogs and `newLingeringWinwordPids=[]`
- [x] Independent `@verifier` acceptance & coordinator P0 closure
