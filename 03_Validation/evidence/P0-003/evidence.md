# Evidence — P0-003（Ticket 03：局部文字修補及紅字模式）

- **工單**：P0-003（Ticket 03: `03-local-text-redline.md`）
- **日期**：2026-12-09 (UTC: 2026-12-08T17:16Z)
- **commit**：N/A（non-git workspace）
- **OS**：Microsoft Windows 11 (`10.0.26300.0`, `X64`)
- **.NET SDK**：`10.0.404`（`C:\Program Files\dotnet\sdk\10.0.404`）
- **Word 版本**：`16.0.20625.20174`（COM `Word.Application` `16.0` / `16.0.20625`）
- **OpenXML SDK**：`DocumentFormat.OpenXml 3.5.1`
- **Status**：PENDING INDEPENDENT REVIEW（builder self-run PASS）
- **Reviewer**：`verifier`（待獨立驗收）

## Source & Output SHA-256

| Artifact | Path | Pre SHA-256 | Post SHA-256 | Invariant / Status |
|---|---|---|---|---|
| Source S03 DOCX | `tests/fixtures/synthetic/s03/old_en.docx` | `e57ade8b5963ee59a2be92df5006ea65b2bc3ce9733c382c75eea69bf44f1c2d` | `e57ade8b5963ee59a2be92df5006ea65b2bc3ce9733c382c75eea69bf44f1c2d` | Input unchanged (`True`) |
| Patched Redline DOCX | `03_Validation/evidence/P0-003/s03-redline.docx` | N/A | `0c5d3939c4d248ed23047f28d805a17fa6da66f4fdbdeeaa54ae7cf43b27d2fe` | Created via copy + surgical patch |

## Uncompressed ZIP Part Hash Comparison（AC05）

| Part URI | Source SHA-256 | Output SHA-256 | Changed |
|---|---|---|---|
| `/word/document.xml` | `b75131289ce7362d04fa5eb70f16e6fb04fb1acaff2238532bb93b4cd0e59a79` | `7ece345c6f480050ff8fcd555777883c08e1a784d78f66c4157082b8fd10b4d5` | `true` (whitelisted target) |
| `/word/header1.xml` | `d1242bed7f8b92a48975ccf3939a506bd5731bd3b384cc34241be00dba4d4d90` | `d1242bed7f8b92a48975ccf3939a506bd5731bd3b384cc34241be00dba4d4d90` | `false` |
| `/word/styles.xml` | `0b69bf0118c99383d291ab04e2a7af156ec8ea334a1372ac16f772aa3c58360c` | `0b69bf0118c99383d291ab04e2a7af156ec8ea334a1372ac16f772aa3c58360c` | `false` |
| `/word/_rels/document.xml.rels` | `1e778584636333cf4ddf15d39ec3ed2456b96f86800d70b3b8984334323ba565` | `1e778584636333cf4ddf15d39ec3ed2456b96f86800d70b3b8984334323ba565` | `false` |
| `/[Content_Types].xml` | `05c220edb903e5da02b31e071cae9464e9c7ec2540c0e992e10615aef510e12b` | `05c220edb903e5da02b31e071cae9464e9c7ec2540c0e992e10615aef510e12b` | `false` |
| `/_rels/.rels` | `dfe8ca92b00d3513ff30194bc94c45c589f059886a3fb8055a6c069d39abd478` | `dfe8ca92b00d3513ff30194bc94c45c589f059886a3fb8055a6c069d39abd478` | `false` |

## 執行命令與實際結果

| Command | Exit Code | Expected | Actual | Result |
|---|---:|---|---|---|
| `dotnet build --no-restore` | 0 | 0 errors under `TreatWarningsAsErrors=true` | 0 errors | PASS |
| `dotnet test --no-build --verbosity normal` | 0 | 50/50 tests pass (0 failed, 0 skipped) | 50 passed, 0 failed, 0 skipped | PASS |
| `dotnet run --project src/DeltaCAT.Cli --no-build -- patch redline` on `s03/old_en.docx` | 0 | `status=PASS`, `newSdkErrors=[]`, only `/word/document.xml` changed, source SHA-256 unchanged | `exit=0`, `newErrorCount=0`, 5 non-target parts unchanged, `invariant=True` | PASS |
| Windows PowerShell STA `Word.Application` COM check on `s03-redline.docx` | 0 | Opens without repair warning; `"Baseline "` bold/black, `"blue notice "` `0000FF`, `"NT$120 billion"` `FF0000`, `"2024"` `FF0000`, `"updated phrase "` `FF0000`, hyperlink count 1, 0 new lingering `WINWORD.EXE` | `openedWithoutRepair=true`, all 6 format checks matched, `hyperlinkCount=1`, `newLingeringWinwordPids=[]` | PASS |

## AC 對照

| AC / Scenario | Expected | Actual | Result |
|---|---|---|---|
| AC03 & S03 | Mid-run split, redline `FF0000` on new text only, existing blue/red/bold/space/hyperlink preserved; color conflict & protected boundary crossings (`fldSimple`, `bookmark`, `w:ins`, `w:hyperlink`) & surrogate split blocked; no-op leaves payload hashes untouched | Verified via `RedlinePatcherTests` (5/5), CLI smoke run, and Word COM check | PASS |
| AC05 | Non-target ZIP entry uncompressed payload SHA-256 bit-identical; 0 new OpenXML SDK validation errors; Word opens cleanly without repair | Verified via `part-hashes.json`, `sdk-validation.json`, and `word-check.json` | PASS |

## 證據路徑

- [s03-redline.docx](s03-redline.docx)
- [patch-report.json](patch-report.json)
- [part-hashes.json](part-hashes.json)
- [sdk-validation.json](sdk-validation.json)
- [xml-diff.txt](xml-diff.txt)
- [word-check.json](word-check.json)
