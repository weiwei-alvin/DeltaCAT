# Evidence — P0-002（Ticket 02：OOXML 結構盤點與比較檔雙投影）

- **工單**：P0-002（Ticket 02: `02-docx-inventory-projections.md`）
- **日期**：2026-12-09 (UTC: 2026-12-08T17:09Z)
- **commit**：N/A（non-git workspace）
- **OS**：Microsoft Windows 11 (`10.0.26300.0`, `X64`)
- **.NET SDK**：`10.0.404`（`C:\Program Files\dotnet\sdk\10.0.404`）
- **Word 版本**：`16.0.20625.20174`（`C:\Program Files\Microsoft Office\Root\Office16\WINWORD.EXE`）
- **OpenXML SDK**：`DocumentFormat.OpenXml 3.5.1`（`DeltaCAT.Infrastructure` only；`DeltaCAT.Domain` zero refs）
- **Status**：PENDING INDEPENDENT REVIEW（builder self-run PASS）
- **Reviewer**：`verifier`（待獨立驗收）

## Fixture SHA-256（Pre/Post Inspection Invariant）

| Fixture | Scenario | Size (bytes) | Pre/Post SHA-256 |
|---|---|---:|---|
| `s04/comparison-simple.docx` | S04 simple `w:ins`/`w:del` | 1463 | `0c7935967dd3a3362b080675806edacf1e04c89a6aef3916262202d0133ede35` |
| `s04/comparison-complex.docx` | S04 `w:moveFrom` + `w:rPrChange`/`w:pPrChange` | 1401 | `cee7ab367ff0a462ab49298f7ca4ab4d40ec9446d3ef615123a54a7b33108788` |
| `s08/stories-and-protected.docx` | S08 header/footer/footnotes/endnotes/comments/textbox/fields/floating/sdt/protection | 3505 | `c2483c00a2105ad0ae48b64fd98336927a42f234b0aa731d3baca6add2acd136` |
| `s09/old_zh.docx` | S09 baseline ZH | 1252 | `a3cfbeae6a85e2237c3af15ebc127b56cb02bf3ffb7ed70ae7a062fe74b80c91` |
| `s09/old_en.docx` | S09 baseline EN | 1226 | `c8b218b94aeee80c9de9a2b9d3e4b259454aae2a8918dfdb52428357db9afe9e` |
| `s09/new_zh.docx` | S09 updated ZH | 1252 | `e13fbbe81ebafc33a3818364446ff855b790bb1f2735ba3e88318c99c08a866d` |
| `s09/comparison-matching.docx` | S09 matching comparison | 1352 | `23bb3e655b97671f4da87b2c0c2120ce9336a082ac6fdfe5fb0f740291ec8b54` |
| `s09/comparison-contradictory.docx` | S09 contradictory comparison | 1330 | `105cbbc2d7aafffdeb261658f534755b5cf54b109a28bafbffec110147f5447e` |

## 執行命令與實際結果

| Command | Exit Code | Expected | Actual | Result |
|---|---:|---|---|---|
| `dotnet restore` | 0 | Clean offline/lock-file restore with `DocumentFormat.OpenXml 3.5.1` | All 6 projects restored + lock files verified | PASS |
| `dotnet build --no-restore` | 0 | 0 errors under `TreatWarningsAsErrors=true` | 0 errors | PASS |
| `dotnet test --no-build --verbosity normal` | 0 | All 44 xUnit tests pass (0 failed, 0 skipped) | 44 passed, 0 failed, 0 skipped | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- docx inspect --input tests/fixtures/synthetic/s04/comparison-simple.docx --out 03_Validation/evidence/P0-002/s04-simple` | 0 | `hasBlockingRevisions=false`, `Revenue 100 million.` / `Revenue 120 million.`, `2024` / `2025`, SHA-256 invariant | Exact dual projections + `invariant=true` | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- docx inspect --input tests/fixtures/synthetic/s04/comparison-complex.docx --out 03_Validation/evidence/P0-002/s04-complex` | 0 | `hasBlockingRevisions=true`, `MoveRevision` + `FormattingRevision` explicitly blocked | 4 unsupported revisions flagged (`MoveRevision`, `FormattingRevision`), SHA-256 invariant | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- docx inspect --input tests/fixtures/synthetic/s08/stories-and-protected.docx --out 03_Validation/evidence/P0-002/s08` | 0 | 7 OPC parts hashed + all 10 non-main/protected boundaries reported | `partCount=7`, `unsupportedBoundaryCount=10`, SHA-256 invariant | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- project init --validate-batch` (3-doc S09 without `old_zh`) | 0 | `PASS` with `loweredAlignmentConfidence=true` and warning | `exit=0`, `loweredAlignmentConfidence=true`, warning emitted | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- project init --validate-batch` (S09 missing `comparison`) | 3 | `BLOCKED` with `MissingRequiredRole` | `exit=3`, `blockReasons=["MissingRequiredRole"]` | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- project init --validate-batch` (S09 contradictory comparison) | 3 | `BLOCKED` with `ContradictoryComparison` | `exit=3`, `blockReasons=["ContradictoryComparison"]`, inputs invariant | PASS |

## AC 對照

| AC / Scenario | Expected | Actual | Result |
|---|---|---|---|
| AC01 & S09 | 3-doc (`old_zh` optional) succeeds with lowered-confidence warning; missing required role or contradictory comparison blocked | Verified via `MultiRoleBatchImportTests` (4/4) and CLI smoke runs | PASS |
| AC05 & S04/S08 | All OPC parts + uncompressed SHA-256 enumerated; headers/footers/footnotes/endnotes/comments/textbox/fields/floating/sdt/protection explicitly surfaced; dual projections on simple `w:ins`/`w:del`; move/formatting revisions blocked; 0 input mutation | Verified via `DocxInventoryAndProjectionsTests` (4/4), `CliSmokeTests`, and `s08`/`s04-simple`/`s04-complex` outputs | PASS |

## 證據路徑

- [inventory.json](inventory.json) (`s08/stories-and-protected.docx` full structure inventory)
- [projection.json](projection.json) (`s04/comparison-simple.docx` dual projection)
- [hashes.json](hashes.json) (all S04/S08/S09 pre/post SHA-256 invariance check)
- [s04-simple/projection.json](s04-simple/projection.json), [s04-complex/projection.json](s04-complex/projection.json), [s08/inventory.json](s08/inventory.json)
