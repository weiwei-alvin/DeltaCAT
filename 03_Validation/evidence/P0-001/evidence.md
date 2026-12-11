# Evidence — P0-001（Ticket 01：環境及安全基線）

- **工單**：P0-001（Ticket 01: `01-local-safety-baseline.md`）
- **日期**：2026-12-09 (UTC: 2026-12-08T16:51Z)
- **commit**：N/A（non-git workspace）
- **OS**：Microsoft Windows 11 (`10.0.26300.0`, `X64`)
- **.NET SDK**：`10.0.404`（`C:\Program Files\dotnet\sdk\10.0.404`）
- **Word 版本**：`16.0.20625.20174`（`C:\Program Files\Microsoft Office\Root\Office16\WINWORD.EXE`）
- **Status**：PENDING INDEPENDENT REVIEW（builder self-run PASS）
- **Reviewer**：`verifier`（待獨立驗收）

## Fixture SHA-256（Pre-Import / Post-Import Invariant）

| Fixture | Role / Category | Size (bytes) | Pre/Post SHA-256 |
|---|---|---:|---|
| `old_zh.docx` | Valid (`old_zh`) | 1240 | `1e2668d9703fcd09c11059085f18c7c40f3625b651d95ad09e8759736c74be58` |
| `old_en.docx` | Valid (`old_en`) | 1234 | `9b3d6fb52c67b8625fdea6243ce7b0b306a239a8ddaef79b09e4d859daedf854` |
| `new_zh.docx` | Valid (`new_zh`) | 1240 | `8421a3254c56f4d937094a6433da0e331b92d19017b725e0b71cad32952695ee` |
| `comparison.docx` | Valid (`comparison`) | 1292 | `4d625bca0b5ae0ca55b4528e2f24fb927182b33ae737edc672ea41f70373ff9d` |
| `corrupt.docx` | Negative (`InvalidZip`) | 24 | `57db9299125aeb658bdeebde74c05dbe8c1a3a7582e400a11732f4c2bb082dea` |
| `not-a-docx.docx` | Negative (`NotADocx`) | 80 | `5fa33415037eea5b8ba7268fb5c35821e9f068547b39a6e938e20f3753961854` |
| `encrypted-ole.docx` | Negative (`EncryptedOle2`) | 4096 | `6b85ce2649862727d4415e34c5946e8d1c1b45e0902e35806e282ddba5b56aac` |
| `zip-slip.docx` | Negative (`ZipSlipPathTraversal`) | 1347 | `b365d526e542bd3cd5e354d3c6e6d09586342403b36c8c5c6449cd6b1385c9c2` |
| `external-rel.docx` | Negative (`UnsafeExternalRelationship`) | 1303 | `7fca67ad53574f4ec4ea3850e4d094613a0719ce202164e216d127f261486dd8` |
| `zip-bomb.docx` | Negative (`ZipBombLimitExceeded`) | 123651 | `a12cce9fe67098e57025b29b20d894f2911a50b93b7572cf43894a2ad5932e79` |
| `macro-embedded.docx` | Negative (`EmbeddedMacro`) | 1368 | `49f1229cdac0f02d08e86a212365c5581a741e91ee621fe2046f5e0060152546` |

## 執行命令與實際結果

| Command | Exit Code | Expected | Actual | Result |
|---|---:|---|---|---|
| `dotnet restore` | 0 | All 6 projects restored + `packages.lock.json` generated (note: offline NuGet audit lookup NU1900 non-fatal warning) | All 6 projects restored; 6 `packages.lock.json` created | PASS |
| `dotnet build --no-restore` | 0 | Clean compile with `net10.0`, `TreatWarningsAsErrors=true` | 0 errors | PASS |
| `dotnet test --no-build --verbosity normal` | 0 | 35/35 xUnit tests pass, 0 failed, 0 skipped | 35 passed, 0 failed, 0 skipped | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- env-check --json 03_Validation/evidence/P0-001/env-snapshot.json` | 0 | `status = Ready` with real Windows/SDK/Word versions | `status = Ready`, Windows `10.0.26300.0`, SDK `10.0.404`, Word `16.0.20625.20174` | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- project init` (valid S10: `old_zh`, `old_en`, `new_zh`, `comparison`) | 0 | `status = PASS`, offline default, SQLite + `manifest.json` created, source SHA-256 unchanged | `status = PASS`, all 4 roles registered with matching vault/source SHA-256 | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- project init` (each of 7 negative S10 fixtures) | 3 (all 7) | Blocked (`exit != 0`), source SHA-256 & mtime unchanged | All 7 exited with code `3` (`BLOCKED`), `invariant=True` | PASS |

## AC 對照

| AC / Scenario | Expected | Actual | Result |
|---|---|---|---|
| AC13 | Offline default (`allowOutboundNetwork=false`, `aiEnabled=false`), zero outbound calls without explicit consent, AI never owns document write | Verified via `OfflinePolicyTests` (4/4) and `import-manifest.json` | PASS |
| AC14 & S10 | Role registration (`old_zh`, `old_en`, `new_zh`, `comparison`, `reference`, `golden_en`), pre/post SHA-256 invariance, all 7 negative DOCX/ZIP threats blocked, `env-check` returns `BLOCKED` on missing prerequisites | Verified via `DocxSafetyInspectorTests`, `ProjectInitializationTests`, `EnvironmentCheckTests`, `CliSmokeTests`, and CLI smoke runs | PASS |

## 證據路徑

- [env-snapshot.json](env-snapshot.json)
- [import-manifest.json](import-manifest.json)
- [hashes.json](hashes.json)
- Synthetic fixtures: `tests/fixtures/synthetic/s10/`
