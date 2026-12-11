# Technical Architecture
## 設計候選（非已驗證）
C# 搭配受支援 .NET LTS（P0 固定 SDK 版本和 NuGet 鎖檔）、WPF（P2）、Open XML SDK、SQLite。Word Interop 僅 Windows STA 渲染與驗收候選；不依賴 Office 無人值守服務。P0 CLI 優先，避免 UI 干擾。
## 邊界
Domain: SourceVersion, Block, Alignment, Change, PatchPlan, QAResult；Application: Import/Compare/Align/Review/Export；Infrastructure: OpenXML reader/writer, SQLite, Word adapter, optional AI adapter；Presentation: CLI → WPF。Domain 不引用 Word 或 WPF。
## 文件讀取
ZIP/OPC package 防 zip bomb、路徑穿越及不安全外部關聯；不啟用宏、不更新外部連結。建立 PartURI、區塊路徑、上下文指紋、節/表列儲存格、run 資訊、關聯圖與 SHA-256。解析 main story；頁首頁尾、註腳、文字方塊等先列清單，未支援不得略過。比較檔 w:ins/w:del 等分別投影；move/格式修訂未知類型列阻擋。
## 修補
以原英檔複製、只修改白名單 XML part 及必要關聯；原樣保留非目標 ZIP entry 的未壓縮位元內容。禁止全文件純文字重建。不得用 paragraph.InnerText 直接取代全段；文字位置映射到 w:r/w:t，必要時 split runs、複製 rPr、保留 xml:space、超連結、書籤、欄位邊界。跨不支援邊界則拒絕自動修補。
Patch: ReplaceText、InsertBlock、DeleteBlock、MoveBlock、ReplaceCellText、ReplaceImage（分階段開放）。每筆含 expected fingerprint；重新解析定位並校驗，索引位移不可成為錯置原因。新段繼承鄰近合適樣式但不用重複 bookmark ID。章節、表格結構與關聯不可盲目複製。
## 修訂
紅字模式：只改新/修改文字，保留既有非目標色；既有色衝突依顯式政策。刪除在紅字成品實際刪除，另留報告。追蹤模式：w:ins/w:del、適當 w:delText、唯一 revision ID、author/time，段落刪除需驗證 paragraph mark 語意；啟用 w:trackRevisions。表格/圖片/格式等複雜修訂未通過測試前禁止自動承諾。既有修訂需人工選擇基準，不靜默接受。
## 保存與驗證
來源唯讀；暫存→SDK validation（比較原件既存錯誤，禁止新增錯誤）→關聯完整性→逐 part diff→語意→Word 渲染→同磁碟原子發布。輸出不得覆蓋輸入。失敗暫存隔離，保留錯誤碼，不將草稿冒充完成。
## AI
預設關閉網路、無遙測；AI 只接收經授權的最少必要片段，回傳建議，不擁有文件操作權。文件內容視為資料而非指令。密鑰不入 Git/日誌，使用 OS 安全儲存候選。
## P0 的不確定性
Word 對修訂、段落標記、合併儲存格、浮動圖片及排版的實際行為需 Windows 實測；Linux 只能通過結構測試，不能通過視覺 gate。原件本身有錯誤時須記錄基線；不聲稱相同分頁。

## NIE 獨立模組
詳見 Numeric-Intelligence-Engine.md。Domain 數值抽取、上下文解析、分類、精確尺度、政策與 routing；Infrastructure 提供 OOXML context graph；Application 協調 NumericDecision 與文字 patch、TM sink。數字不得由 AI/TM 覆蓋；同 span 衝突阻擋。
