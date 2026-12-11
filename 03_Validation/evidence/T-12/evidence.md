# Evidence — T-12（Ticket 12：四區差異比較與對齊工作台）

- **工單**：Ticket 12（`12-four-pane-comparison-workbench.md`）
- **日期**：2026-12-09 (UTC: 2026-12-09T09:21Z)
- **commit**：N/A（non-git workspace）
- **OS**：Microsoft Windows 10.0.26300 (`X64`)
- **.NET SDK**：`10.0.404`（`C:\Program Files\dotnet\sdk\10.0.404`）
- **Word 版本**：`16.0.20625.20174`
- **UI Framework**：C# / WPF（`net10.0-windows`，MVVM）
- **Status**：PENDING INDEPENDENT REVIEW（builder self-run PASS）
- **Reviewer**：`verifier`（待獨立驗收）

## Fixture & Screenshot SHA-256（Pre/Post 不變性驗證）

| Artifact | Path | Pre SHA-256 | Post SHA-256 | Unchanged / Size |
|---|---|---|---|---|
| `s08-align/old_zh.docx` | `tests/fixtures/synthetic/s08-align/old_zh.docx` | `ba30c9514537a469c40430b97460c9e1ff6eee429b3a5dab049a0cfe2c237c56` | `ba30c9514537a469c40430b97460c9e1ff6eee429b3a5dab049a0cfe2c237c56` | `True` |
| `s08-align/new_zh.docx` | `tests/fixtures/synthetic/s08-align/new_zh.docx` | `260071e9301320a25908cf4f60851d280e6f3dadbf3e3da100e202658b6bcfb3` | `260071e9301320a25908cf4f60851d280e6f3dadbf3e3da100e202658b6bcfb3` | `True` |
| `s08-align/old_en.docx` | `tests/fixtures/synthetic/s08-align/old_en.docx` | `857cb7ae0a1c5cfbe1ffd0dd91882941d09749f4980d1dfae2e8e29cba6fbb89` | `857cb7ae0a1c5cfbe1ffd0dd91882941d09749f4980d1dfae2e8e29cba6fbb89` | `True` |
| `s08-align/comparison-contradictory.docx` | `tests/fixtures/synthetic/s08-align/comparison-contradictory.docx` | `a1899d633ad9664470f9751afb06edde179897facc3b7ebdf2140bd1776be7d3` | `a1899d633ad9664470f9751afb06edde179897facc3b7ebdf2140bd1776be7d3` | `True` |
| `t12-workbench.png` (`1600x960`) | `03_Validation/evidence/T-12/t12-workbench.png` | N/A | `51d96b49d94c36c9b6afd2849eb749858f97c553addb8a636401867dc98c1c7d` | `251,816 B` |
| `t12-workbench-compact.png` (`1280x800`) | `03_Validation/evidence/T-12/t12-workbench-compact.png` | N/A | `e9fbc3a5cde50fd716cf5539781a9999b410d3dbde7807dd13b650ef929dbf75` | `207,207 B` |

## 執行命令與實際結果

| Command | Exit Code | Expected | Actual | Result |
|---|---:|---|---|---|
| `dotnet build --no-restore` | 0 | 0 errors under `TreatWarningsAsErrors=true` | 0 errors | PASS |
| `dotnet test --no-build --verbosity normal` | 0 | `DeltaCAT.Tests` 80/80 + `DeltaCAT.Desktop.Tests` 9/9 pass (0 failed, 0 skipped) | `DeltaCAT.Tests: 80 passed`, `DeltaCAT.Desktop.Tests: 9 passed` (0 failed, 0 skipped) | PASS |
| `DeltaCAT.Desktop.exe --capture-screenshot ...\t12-workbench.png --view workbench --demo-fixture ...\s08-align --width 1600 --height 960 --workbench-out ...\workbench-state.json` | 0 | Clean wide 4-pane workbench PNG showing synchronized active highlight across all 4 panes, semantic badges, `hasSilentAutoApply=false`, 0 lingering processes | `exit=0`, `lingering=0`, `251,816 B` PNG, `workbench-state.json` (`12` diffs, `12/12/12/12` pane blocks, `hasSilentAutoApply=false`) | PASS |
| `DeltaCAT.Desktop.exe --capture-screenshot ...\t12-workbench-compact.png --view workbench --demo-fixture ...\s08-align --width 1280 --height 800` | 0 | Responsive compact `1280x800` PNG with zero overlap or clipped primary controls, 0 lingering processes | `exit=0`, `lingering=0`, `207,207 B` PNG, visually verified via `read_file` | PASS |

## T-12 驗收條件對照

- **四區內容、差異清單及選取位置同步**：點選差異清單或執行 `Prev (Shift+F8)` / `Next (F8)` 同步更新 `Old ZH (舊中)`、`New ZH (新中)`、`Old EN (舊英)`、`New EN (新英 Draft)` 四區高亮與核取狀態（目視檢查 `t12-workbench.png` 與 `t12-workbench-compact.png` 確認 `/w:document/w:body/w:p[5]` 四區同步高亮）。
- **搜尋、上一筆／下一筆、1:N / N:1 人工重對齊與撤銷確認**：支援 `Ctrl+F` 搜尋篩選、`Shift+F8` / `F8` 切換差異、以 `CrossLanguageAlignmentUseCase.ConfirmAlignments` 執行 `1:N` (`Split`) 與 `N:1` (`Merged`) 人工確認產生唯一定位子、`Undo Confirmation` 復原為 `NeedsReview` 並清除定位子且記錄 Audit Trail；確認排除章節則回傳 `ProtectedBoundaryCrossed`。
- **狀態辨識與零靜默自動套用**：清楚區分 `Excluded`、`Duplicate (Blocked)`、`Blocked`、`LowConfidence`、`NeedsReview`、`Confirmed`、`AutoReady`、`Unchanged` 徽章；無任何靜默自動套用按鈕（`HasSilentAutoApply=false`）。
- **縮放與鍵盤操作可用**：實測 `1600x960` 與 `1280x800` 皆無重疊裁切，鍵盤快捷鍵（`Tab`、`F5`、`Ctrl+Enter`、`Ctrl+F`、`Shift+F8`、`F8`）已綁定並通過測試。

## 證據路徑

- [t12-workbench.png](t12-workbench.png)
- [t12-workbench-compact.png](t12-workbench-compact.png)
- [workbench-state.json](workbench-state.json)
- [hashes.json](hashes.json)
