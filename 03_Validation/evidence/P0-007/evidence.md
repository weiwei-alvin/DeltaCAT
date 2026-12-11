# Evidence — P0-007（Ticket 07：單一圖片與關聯安全替換）

- **工單**：P0-007（Ticket 07: `07-image-safe-replacement.md`）
- **日期**：2026-12-09 (UTC: 2026-12-09T08:41Z)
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
| Source `s07/old_en.docx` | `tests/fixtures/synthetic/s07/old_en.docx` | `045f9300719f54903525dc8a42fe9fa53fceb70478a8af1f353094e5efb1ce7f` | `045f9300719f54903525dc8a42fe9fa53fceb70478a8af1f353094e5efb1ce7f` | Input unchanged (`True`) |
| Replacement PNG `s07/replacement-blue.png` | `tests/fixtures/synthetic/s07/replacement-blue.png` | `46fae46b3fc10acbfae7ce4855b266557afdcdb3899450f71b6b3073e6f71920` | `46fae46b3fc10acbfae7ce4855b266557afdcdb3899450f71b6b3073e6f71920` | Input unchanged (`True`) |
| Original shared `word/media/image1.png` | inside `s07-replaced.docx` | `d28164035ce93ee7a7834207e024840f16b052d6288656ed22f551b244e7f42b` | `d28164035ce93ee7a7834207e024840f16b052d6288656ed22f551b244e7f42b` | Preserved (`changed=false`) |
| Replaced `s07-replaced.docx` | `03_Validation/evidence/P0-007/s07-replaced.docx` | N/A | `2e112073aa8107bb1691a5c1c46889b0eb5978b4aa3fe518cb80b8f2d7ba590c` | Copy-on-write `/media/image3.png` (`Rcb3b937923cb4481`) |

## 執行命令與實際結果

| Command | Exit Code | Expected | Actual | Result |
|---|---:|---|---|---|
| `dotnet build --no-restore` | 0 | 0 errors under `TreatWarningsAsErrors=true` | 0 errors | PASS |
| `dotnet test --no-build --verbosity normal` | 0 | 66/66 tests pass (0 failed, 0 skipped) | 66 passed, 0 failed, 0 skipped | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- docx images` on `s07/old_en.docx` | 0 | 5 drawings, 2 media parts, `image1.png` refCount=2 | `exit=0`, `image-relationships.json` | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- patch image` on `s07/old_en.docx` (replace `Logo1`) | 0 | Copy-on-write new media part + `rId`; `Logo2` keeps `rId1`/`image1.png`; `image1.png`, `image2.png`, `styles.xml` unchanged; `newErrorCount=0` | `exit=0`, `oldInvariant=True`, `blueInvariant=True`, `newErrorCount=0` | PASS |
| Blocked negative CLI runs (`floating-anchor`, `tracked-revision-image`, `stale-media-hash`, `invalid-image-bytes`) | 3 (all 4) | Explicit `BLOCKED` (`FloatingImageUnsupported`, `TrackedImageUnsupported`, `ImageHashMismatch`, `InvalidImageFormat`) | All 4 exited `3` (`blocked-report.json`) | PASS |
| Windows STA `Word.Application` (`16.0`) open check on `s07-replaced.docx` | 0 | `openedWithoutRepair=true`, `inlineCount=4`, `floatingCount=1`, `logo1ExtentPreserved=true` (`72pt x 72pt`, `cropLeft=0.15`), `newLingeringWinwordPids=[]` | All checks `true`, `newLingeringWinwordPids=[]` | PASS |

## AC 對照

| AC / Scenario | Expected | Actual | Result |
|---|---|---|---|
| AC08 (S07) | Copy-on-write single-reference image replacement creates new media part + `rId` and leaves shared `Logo2` (`image1.png`), `image2.png`, `styles.xml`, extent (`914400x914400`), and `srcRect` crop intact; floating (`wp:anchor`), tracked (`w:ins`), external `@r:link`, corrupt image, and stale media SHA-256 blocked; Word renders cleanly | Verified via `ImageReplacementTests` (4/4), CLI smoke runs, and real Windows `WINWORD.EXE` COM verification (`word-image-check.json`) | PASS |

## 證據路徑

- [image-relationships.json](image-relationships.json)
- [image-relationships-after.json](image-relationships-after.json)
- [s07-replaced.docx](s07-replaced.docx)
- [patch-report.json](patch-report.json)
- [blocked-report.json](blocked-report.json)
- [word-image-check.json](word-image-check.json)
- [part-hashes.json](part-hashes.json)
- [sdk-validation.json](sdk-validation.json)
- [xml-diff.txt](xml-diff.txt)
