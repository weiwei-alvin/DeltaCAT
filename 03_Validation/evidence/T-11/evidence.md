# Evidence — T-11（Ticket 11：Desktop 專案建立與文件匯入）

- **工單**：Ticket 11（`11-desktop-project-setup.md` / `ADR-007`）
- **日期**：2026-12-09 (UTC: 2026-12-09T09:15Z)
- **commit**：N/A（non-git workspace）
- **OS**：Microsoft Windows 10.0.26300 (`X64`)
- **.NET SDK**：`10.0.404`（`C:\Program Files\dotnet\sdk\10.0.404`）
- **Word 版本**：`16.0.20625.20174`（EnvironmentProbe 實測顯示於 Desktop 標頭）
- **UI Framework**：C# / WPF（`net10.0-windows`，MVVM，`UseWPF=true`）
- **Status**：PENDING INDEPENDENT REVIEW（builder self-run PASS）
- **Reviewer**：`verifier`（待獨立驗收）

## Fixture & Screenshot SHA-256（Pre/Post 不變性驗證）

| Artifact | Path | Pre SHA-256 | Post SHA-256 | Unchanged / Size |
|---|---|---|---|---|
| `s09/old_zh.docx` | `tests/fixtures/synthetic/s09/old_zh.docx` | `a3cfbeae6a85e2237c3af15ebc127b56cb02bf3ffb7ed70ae7a062fe74b80c91` | `a3cfbeae6a85e2237c3af15ebc127b56cb02bf3ffb7ed70ae7a062fe74b80c91` | `True` (1,252 B) |
| `s09/new_zh.docx` | `tests/fixtures/synthetic/s09/new_zh.docx` | `e13fbbe81ebafc33a3818364446ff855b790bb1f2735ba3e88318c99c08a866d` | `e13fbbe81ebafc33a3818364446ff855b790bb1f2735ba3e88318c99c08a866d` | `True` (1,252 B) |
| `s09/old_en.docx` | `tests/fixtures/synthetic/s09/old_en.docx` | `c8b218b94aeee80c9de9a2b9d3e4b259454aae2a8918dfdb52428357db9afe9e` | `c8b218b94aeee80c9de9a2b9d3e4b259454aae2a8918dfdb52428357db9afe9e` | `True` (1,226 B) |
| `s09/comparison-matching.docx` | `tests/fixtures/synthetic/s09/comparison-matching.docx` | `23bb3e655b97671f4da87b2c0c2120ce9336a082ac6fdfe5fb0f740291ec8b54` | `23bb3e655b97671f4da87b2c0c2120ce9336a082ac6fdfe5fb0f740291ec8b54` | `True` (1,352 B) |
| `s09/comparison-contradictory.docx` | `tests/fixtures/synthetic/s09/comparison-contradictory.docx` | `105cbbc2d7aafffdeb261658f534755b5cf54b109a28bafbffec110147f5447e` | `105cbbc2d7aafffdeb261658f534755b5cf54b109a28bafbffec110147f5447e` | `True` (1,330 B) |
| `t11-desktop-import.png` | `03_Validation/evidence/T-11/t11-desktop-import.png` | N/A | `50515448af853706057207792eeb9ba5387b46d25ebdf22e6ed8a1e6d7686841` | `197,661 B` |
| `t11-desktop-blocked.png` | `03_Validation/evidence/T-11/t11-desktop-blocked.png` | N/A | `3056ae560cd447ce5302249695a5954944f2d65fe1d23c3703b409e30a8e5877` | `194,595 B` |

## 執行命令與實際結果

| Command | Exit Code | Expected | Actual | Result |
|---|---:|---|---|---|
| `dotnet restore DeltaCAT.sln` | 0 | All 8 projects restored with `packages.lock.json` | 8/8 restored offline cleanly | PASS |
| `dotnet build --no-restore` | 0 | 0 errors under `TreatWarningsAsErrors=true` across CLI & Desktop WPF (`net10.0-windows`) | 0 errors | PASS |
| `dotnet test --no-build --verbosity normal` | 0 | `DeltaCAT.Tests` 80/80 + `DeltaCAT.Desktop.Tests` 6/6 pass (0 failed, 0 skipped), incl. `Domain`/`Application` zero-WPF boundary & STA WPF render | `DeltaCAT.Tests: 80 passed`, `DeltaCAT.Desktop.Tests: 6 passed` (0 failed, 0 skipped) | PASS |
| `DeltaCAT.Desktop.exe --capture-screenshot ...\t11-desktop-import.png --demo-fixture ...\s09 --scenario valid --preflight-out ...\preflight-valid.json` | 0 | Clean rendered WPF `MainWindow` PNG (`IMPORTED` badge, 4 role preflight cards with SHA-256 & revisions, manifest/DB banner), 0 lingering processes | `exit=0`, `lingering=0`, `197,661 B` valid PNG, `preflight-valid.json` (`batchInitialized=true`) | PASS |
| `DeltaCAT.Desktop.exe --capture-screenshot ...\t11-desktop-blocked.png --demo-fixture ...\s09 --scenario blocked --preflight-out ...\preflight-blocked.json` | 0 | Clean rendered WPF `MainWindow` PNG showing visible red `BLOCKED (ContradictoryComparison)` banner, `batchInitialized=false`, 0 lingering processes | `exit=0`, `lingering=0`, `194,595 B` valid PNG, `preflight-blocked.json` (`isBlocked=true`) | PASS |

## T-11 驗收條件對照

- **現代、清晰且可鍵盤操作之桌面介面（MVVM + `ADR-007`）**：採用 `#F7F8FA` / `#FFFFFF` / `#E2E8F0` 輕量編輯風格與語意化狀態徽章（`OFFLINE LOCAL-FIRST`、`IMPORTED`、`BLOCKED`、`Ready`、`Review`），支援 `Tab` 導覽、`AutomationProperties.Name`、`F5`（前置檢查）及 `Ctrl+Enter`（建立批次）；已透過 `read_file` 目視檢查兩張實機渲染 PNG 確認無裁切或錯位。
- **匯入預檢資訊完整**：重用既有 `CreateProjectAndRegisterSourcesUseCase`（新增 `ValidateBatchOnly` 避免邏輯重複）與 `InspectDocxUseCase`，呈現各角色檔名、位元組數、SHA-256、修訂狀態（`Clean` / `Tracked revisions present`）與不支援 OOXML 邊界（`Header`、`Footer`、`TextBox`、`FloatingObject`、`Field`）；省略 `old_zh` 時顯示 `LoweredAlignmentConfidence` 警告。
- **來源檔唯讀與 Fail-Closed 阻擋**：損壞 DOCX（`InvalidZip`）、來源矛盾（`ContradictoryComparison`）或缺少必填角色明確阻擋建立批次並顯示紅色阻擋橫幅；全部輸入檔案 SHA-256 100% 不變（`allPrePostHashesIdentical=true`）。
- **架構邊界維持**：`DesktopArchitectureBoundaryTests` 驗證 `DeltaCAT.Domain` 與 `DeltaCAT.Application` 零參考 WPF、OpenXml、SQLite 或 Word COM。

## 證據路徑

- [t11-desktop-import.png](t11-desktop-import.png)
- [t11-desktop-blocked.png](t11-desktop-blocked.png)
- [preflight-valid.json](preflight-valid.json)
- [preflight-blocked.json](preflight-blocked.json)
- [hashes.json](hashes.json)
