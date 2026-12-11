# Risk Register
機率/影響為初始判斷（H/M/L），未經真實資料測量。
| ID | P/I | Risk | Mitigation / trigger | Owner | Gate |
|---|---|---|---|---|---|
| RK01 | H/H | run、欄位、書籤損毀 | 跨保護邊界即拒絕；part diff | Dev | 003 |
| RK02 | H/H | Word 修訂無法拒絕還原 | 真實 Word accept/reject 對照 | QA | 004/005 |
| RK03 | H/H | 雙語錯位 | 多候選人工確認；重複段落負測 | Translator | 008 |
| RK04 | H/H | 表格合併及跑版 | grid/merge 比對及 Word 渲染 | QA | 006 |
| RK05 | M/H | 共用圖片誤換 | 關聯圖與 copy-on-write | Dev | 007 |
| RK06 | H/M | 文字變長造成頁移 | 人工視覺驗收、異常報告 | Translator | 009 |
| RK07 | M/H | 客戶資料外洩 | 禁網預設、原件 gitignore、無遙測 | Dev | 001 |
| RK08 | M/H | 原件覆寫/半成品 | hash、交易式輸出、失敗注入 | Dev | 009 |
| RK09 | H/H | 缺真實年報及權限 | 用合成資料；真實 gate 不得假通過 | Owner | P3 |
| RK10 | M/H | 年份/金額誤改 | 歷史年度與單位負測，不全域替換 | Translator | P2 |
| RK11 | M/M | 法規與舊譯衝突 | 版本化參考及客戶確認 | Translator | P2 |
| RK12 | M/H | 不支援物件被靜默漏掉 | inventory、unknown blocked | Dev | 002 |
| RK13 | H/H | 跨翻譯單位年度漏轉換／表頭錯判 | context graph、明確曆法及 115 負測 | Dev | 010 |
| RK14 | H/H | 表格數值污染 TM 或尺度錯置 | 位置+語意路由、精確 decimal、fake sink、獨立 QA | QA | 010 |
