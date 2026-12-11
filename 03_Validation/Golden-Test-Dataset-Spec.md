# Golden Test Dataset
## 分層
S：合成 DOCX，可提交 Git；R：經授權真實/去識別年報，只存在私有工作區。每組包含 old_zh.docx、old_en.docx、new_zh.docx、comparison.docx、golden_en.docx；可另存 golden_red.docx、golden_track.docx、expected.json、manifest.json。真實資料可以缺部分，但需標明缺件，不把不完整組當完整 golden。
## 案例矩陣
| Case | Scenario | Expected |
|---|---|---|
| S01 | 無差異、重複段落 | 0 patch；歧義阻擋 |
| S02 | 113→114；歷史113保留；億元變動 | 2024→2025 僅指定處；正確單位 |
| S03 | 多色 run、空格、粗體、超連結 | 格式與非目標文字保持 |
| S04 | 修訂插入/刪除/改字 | 雙投影、accept/reject |
| S05 | 段落新增/刪除、拆分/合併/移動 | 安全操作或阻擋 |
| S06 | 合併格、跨頁表、巢狀表 | cell 修補或明示不支援 |
| S07 | 共用圖、內嵌與浮動 | 單處替換；不支援阻擋 |
| S08 | 頁首頁尾、欄位、註腳、文字方塊 | inventory，不靜默丟失 |
| S09 | 排除章節、比較檔缺件/矛盾 | excluded/blocked |
| S10 | 已有修訂、損壞 zip、鎖檔、hash drift | 拒絕覆寫 |
| S11 | 第二批相同及新差異 | 繼承、不重複計價 |
## 標註
manifest: dataset_id,synthetic,permission,roles[{path,sha256}],word_version,locale,known_limitations。expected.json: change_id,kind,old/new block anchors,old_en anchor,expected_en,expected_action,expected_color,expected_revision_projection,expected_block_reason。標註者與覆核者簽核；資料集版本固定後才跑回歸。除預期修改部件，比較所有 ZIP entry 未壓縮 hash。
## 真實資料保護
先取得授權；去識別時保留結構、合併格、修訂、色彩、圖片關聯，替換識別資料並重新核對 golden；禁止上傳 AI、Git 或公開日誌。R1 龍邦、R2 瑞築是候選，尚未取得檔案。測試資料不存在時結果 BLOCKED。

## Numeric fixtures（新增）
| Case | Scenario / expected |
|---|---|
| N01 | 年份：/115/年跨 run，民國政策→Year: 2026 |
| N02 | 標籤格/值格分離，表頭與合併格→正確定位 |
| N03 | 115年 vs 115人 vs 0115→2026 vs 115 vs 0115 |
| N04 | 無標頭的115→REVIEW |
| N05 | 文字分段、表頭重複→歧義阻擋 |
| N06 | 正文 50→56億元→NT$5.6 billion；核准完整段落入 TM |
| N07 | 純表格數字更新且 fake TM sink 捕獲零條數值記憶 |
| N08 | 2025/2026 歷史欄，不同欄位不得互換 |
| N09 | 百分比、括號負數、小數尾零、千元尺度 |
| N10 | 明確民國日期、曆法不明日期、期間區間 |
| N11 | 0、空白、—、N/A 不混淆 |
| N12 | 誤置欄位、漏值、重複值、來源 hash 漂移、未批准規則→阻擋 |
expected-numeric.json 記 source spans、target anchors、header context、semantic/location type、canonical value、rendered、tmRoute、decision、QA expected；不以人工修補 golden 後跳過 QA。

