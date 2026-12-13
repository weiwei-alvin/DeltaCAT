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

校訂檔模式以拒絕修訂投影為去年中文、接受修訂投影為今年中文。配對的移動修訂（moveFrom/moveTo range 以名稱配對，含跨段落與交叉 range）可投影：moveFrom 內容只進拒絕投影、moveTo 內容只進接受投影；未配對或未閉合的移動 range 等阻擋修訂存在時整體阻擋（exit 3），不靜默接受。格式修訂、段落標記修訂與章節修訂（`sectPrChange`，僅頁面設定）不影響區塊文字歸屬，僅記錄不阻擋；去年英文母版含 `sectPrChange` 時，紅字與追蹤修補亦可進行，原修訂原樣保留待譯者在 Word 處置，章節段落仍不可刪除或在其後插入段落。空區塊與表格儲存格不進正文對齊，分流至表格／數字審閱，數量會列在報告 warnings。

去年中文與去年英文的對應採錨點式對齊（數字／金額／百分比／年份含民國與西元換算、拉丁專有名詞、標題層級、長度比例）加單調序列配對，不依平行位置；任一語言多出或缺少章節不會使後續段落整批錯位。錨點信心不足或英文段落重複時維持 NeedsReview／Blocked，不盲目自動套用。
