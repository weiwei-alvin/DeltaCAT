# Acceptance Criteria
| ID | Given / When / Then | Evidence |
|---|---|---|
| AC01 | 三份或缺舊中之合法配置匯入→角色及 hash 正確；缺檔或比較矛盾可見 | manifest |
| AC02 | 已知差異含同文、修改、新增、移動→每項被分類/阻擋；同文舊譯不變 | expected diff + actual |
| AC03 | 含紅/藍/黑 run 局部修改→僅新文字紅色，非目標色保留，衝突有顯式決策 | XML + Word |
| AC04 | 追蹤輸出→Word 可接受/拒絕，接受為預期，拒絕為母版相應內容；track 開啟 | Word evidence |
| AC05 | 修補→非目標 ZIP part payload hash 不變；無新增 SDK error；Word 無修復提示 | hashes + validation |
| AC06 | 排除章節內有差異→標記 excluded 且其英文字及結構不變 | report + diff |
| AC07 | 合併儲存格內改字→grid、span、vMerge、非目標 cell 不變；結構更新需確認 | XML + render |
| AC08 | 共用圖兩處，替換一處→另一處資源不變、目標圖片及關聯正確 | relationship + render |
| AC09 | 已有/新術語→舊譯優先；新詞含來源上下文及確認狀態匯出 | CSV/XLSX |
| AC10 | 刪除段落→紅字版實刪；追蹤版 accept 刪除/reject 還原；無誤刪相鄰段 | Word views |
| AC11 | 第二批同文與新差異→舊確認沿用、只列新差異計費、可回復快照 | batch audit |
| AC12 | 重複段落或一對多→不確定定位阻止自動 patch；人工確認可重跑 | negative tests |
| AC13 | 預設離線→無外送；啟用須明確 consent；AI 不寫文件 | network/mock audit |
| AC14 | 錯誤 hash、鎖檔、中途故障→拒絕發布，原件 hash 不變 | fault tests |
| AC15 | 年份、數值、術語、結構、版面異常→有定位與處置；阻擋未解不得正式交付 | QA report |
## 驗收規則
合成 fixtures 預期結果逐項 100% 相符（或對預定不支援案例正確阻擋）；零靜默漏改、零未批准變更。真實年報由譯者完整覆核；不設定無根據的自動對齊成功率。每項 PASS/FAIL/BLOCKED，附命令、環境、hash、預期與實際；SKIP 不等於 PASS。Word 測試需真實 Windows Word，頁數改變可接受但需人工判定，不保證像素不變。

## NIE 驗收
| ID | Given / When / Then | Evidence |
|---|---|---|
| AC16 | 分割年份、表頭/鄰格、數量及代碼→以結構上下文正確分類，歧義列 REVIEW | N01–N05 |
| AC17 | 正文 diff 與純數值格→新值正確，完整正文經驗證入 TM，純格不入 TM | N06,N07 |
| AC18 | 民國正年、歷史年份、日期、scale→只在批准政策和明確語意下轉換；保留 ID/精度 | N03,N08–N10 |
| AC19 | 錯欄、缺值、漏值、重複數值→獨立 QA 檢出、所有事件有處置且阻擋未解項 | N11,N12 |

