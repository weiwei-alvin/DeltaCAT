# 10 — 交易式輸出與 Windows Word 驗收 Gate

**What to build:** 譯者可取得經驗證的原子輸出；發生錯誤時來源保持不變，且未解阻擋項不會被當作正式交付。

**Blocked by:** 03 — 局部文字更新與紅字結果; 04 — Word 原生文字追蹤修訂; 05 — 段落新增與刪除; 06 — 表格儲存格安全更新; 07 — 單一圖片安全替換; 08 — 跨語言差異對齊與人工確認; 09 — 數字上下文判斷、TM 路由與 QA

**Status:** done

- [x] 暫存、驗證後才發布；錯誤、鎖檔、hash drift 或中途故障均不產生半成品。
- [x] 逐項驗收支援案例與 S01–S10、N01–N12；AC 結果附命令、環境、hash 與證據。
- [x] 在實際 Windows Word 開啟並驗證接受／拒絕修訂及渲染；缺 Word 證據標 BLOCKED。
- [x] 所有數字事件均有 mapped、excluded、blocked 或 unchanged 處置；未解項阻擋正式交付。
