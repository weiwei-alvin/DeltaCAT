# 01 — 本機安全匯入與離線基線

**What to build:** 讓譯者在本機建立年報專案並安全登錄來源文件。系統記錄文件角色與原件雜湊，預設離線且不修改來源。

**Blocked by:** None — can start immediately

**Status:** done

- [x] 合成文件可依角色登錄並取得穩定 SHA-256。
- [x] 損壞、加密、路徑穿越與外部關聯案例均拒絕或阻擋；來源雜湊保持不變。
- [x] 記錄 Windows、Word 與 .NET 環境；缺少必要環境時明確標為 BLOCKED。
