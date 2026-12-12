# Decision Log
| ADR | Status | Decision / rationale |
|---|---|---|
| ADR-001 | Accepted (P0 Verified) | Windows local-first，符合譯者環境與 Word 驗收需求（已在 Windows 11 + WINWORD.EXE 16.0.20625 實測通過） |
| ADR-002 | Accepted (P0 Verified) | 複製舊英文母版局部修改，避免重建版面（已於 P0-003..P0-007/009 驗證非目標部件雜湊不變） |
| ADR-003 | Accepted (P0 Verified) | P0 CLI，WPF 延後；先驗證核心文件能力（P0 Gate 全數通過，交由 ADR-007 啟動桌面端） |
| ADR-004 | Accepted (P0 Verified) | 未確認差異及不支援操作 fail closed（已於 P0-001..P0-010 全負測驗證） |
| ADR-005 | Proposed | AI 僅建議，預設關閉，客戶同意後才傳送片段（P0-001 已驗證離線預設，桌面互動待 T-13） |
採用前紀錄替代方案、證據、缺點及回滾。不得將 proposed 視為已驗證。

## ADR-006（Accepted — P0-010 Verified）
獨立 NIE，先判義再做數字修補，依位置和語意分流 TM；已在 P0-010（N01–N12）與 P0-009（Word 驗收）實測通過。

## ADR-007（Accepted — Desktop UI Framework: C# / WPF on .NET 10）
- **Decision**: 採用 **C# / WPF（`net10.0-windows`，MVVM）** 作為 DeltaCAT Windows 桌面應用程式框架，建立 `src/DeltaCAT.Desktop` 與 `tests/DeltaCAT.Desktop.Tests`，並嚴格保持 `DeltaCAT.Domain` 與 `DeltaCAT.Application` 零 WPF / OpenXml / SQLite / Word 依賴。
- **Rationale**: 符合既定架構候選（`ADR-003`、`Technical-Architecture.md`），本機已安裝 `Microsoft.WindowsDesktop.App 10.0.15`，可 100% 離線執行、無額外 WebView/Node 執行期負擔、可直接在同行程重用既有 Domain/Application/Infrastructure 用例，並天然相容 STA `Word.Application` COM 自動化。
- **Alternatives Considered**: WinUI 3（封裝與 workload 複雜度較高）、WebView2/Electron（額外 IPC 與執行期表面積）。
- **Trade-offs & Rollback**: 僅支援 Windows（符合目標譯者環境與 Word 驗收前置）；MVVM 分層將視圖與狀態邏輯隔離，若未來須更換 UI 技術可僅替換 Presentation 層。

## ADR-008（Accepted — Section property revisions are recorded, not blocking, in projection）
- **Decision**: `w:sectPrChange` 在 `OpenXmlRevisionProjector` 與 `OpenXmlDocxInventoryReader` 中標記為 `SectionRevision` 且 `IsBlocking=false`，保留 finding 供稽核；投影與比較模式照常進行，其他未知修訂維持 fail-closed。`OpenXmlTrackedRevisionPatcher` 對 old_en 的阻擋維持不變（輸出母版仍不得含未處置章節修訂），`OpenXmlPatchHelper.HasProtectedBlockElements` 仍保護 `sectPrChange`。
- **Rationale**: `sectPrChange` 只記錄頁面設定（紙張大小、邊界、欄數、頁首頁尾繫結）的舊值，不改變文字內容或 run 歸屬，投影原文／最新文字完全不受影響；與既有格式修訂（`rPrChange`/`pPrChange`）處理原則一致。
- **Alternatives Considered**: 以模式旗標僅在 comparison-only 放寬（需新增參數穿過 CLI/桌面/匯出呼叫鏈，且匯出母版另由 patcher 把關）；維持阻擋（真實年報比較檔 6 個章節修訂持續阻擋整個比較流程）。
- **Trade-offs & Rollback**: 投影結果不反映章節設定的舊值（僅記錄於 finding）；若日後需比對版面設定，可將 finding 升級為 `NeedsReview` 清單而不重新阻擋。回滾僅需還原 `OpenXmlRevisionProjector.BuildUnsupportedFinding` 與 inventory 分類。
