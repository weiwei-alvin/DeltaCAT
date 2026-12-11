# DeltaCAT — 年報版本更新翻譯
**規劃基準：2026-12-08｜v0.2｜尚未實作**

Translate the changes, preserve the document.

Windows 本機優先、中翻英、以去年英文 DOCX 為母版，僅更新今年差異。不建造通用 CAT。

## 開工順序
1. 閱讀 AGENTS.md、00_Governance/Project-Charter.md、01_Product/PRD.md。
2. 閱讀 02_Architecture 與 03_Validation，檢查 Windows、Word、.NET SDK、測試資料可用性。
3. 從 P0-001 開始，依 P0/README.md 的依賴順序逐工單執行；先寫測試，再做最小原型。
4. 在 evidence/ 保存可重現的合成測試證據；真實文件留在 Git 之外。
5. P0 gate 未通過不得宣稱可正式交付或開始完整 UI。
6. 通過後才依 Roadmap 推進；更新 Progress.md 與 Decision-Log.md。

## 文件導覽
- 00_Governance：目標、路線、風險、決策與進度。
- 01_Product：需求與流程。
- 02_Architecture：技術架構及資料模型。
- 03_Validation：測試資料、驗收及 P0 工單。
- 04_Delivery：交付規範。
- src、tests/fixtures：預留實作位置（目前沒有程式碼與實際年報）。

## 本機工作區
建議解壓至 D:\\04_Product-Lab\\DeltaCAT，實際位置自行選定。以 Windows 原生 Word 驗收，不可用 Linux 測試代替。

新增 NIE：02_Architecture/Numeric-Intelligence-Engine.md；P0 請依 001–008 → 010 → 009 的順序（依賴優先）。

## align compare 模式

三方對齊（去年中文＋今年中文＋去年英文，列出需修改的英文段落）：

```
deltacat align compare --old-zh <去年中文.docx> --new-zh <今年中文.docx> --old-en <去年英文.docx> [--comparison <校訂檔.docx>] [--exclude <章節關鍵字>...] [--out <candidates.json>]
```

校訂檔模式（客戶只給帶追蹤修訂的中文年報＋去年英文）：

```
deltacat align compare --comparison <帶修訂中文年報.docx> --old-en <去年英文.docx> [--out <candidates.json>]
```

校訂檔模式以拒絕修訂投影為去年中文、接受修訂投影為今年中文。投影含阻擋修訂（移動、章節等）時整體阻擋（exit 3），不靜默接受。格式修訂與段落標記修訂不影響區塊文字歸屬，僅記錄不阻擋。空區塊與表格儲存格不進正文對齊，分流至表格／數字審閱，數量會列在報告 warnings。
