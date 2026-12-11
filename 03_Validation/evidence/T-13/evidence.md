# Evidence — T-13（Ticket 13：術語確認與可選 AI 建議）

- **工單**：Ticket 13（`13-terms-and-optional-ai.md`，對應 AC09、AC13、`Delivery-Protocol.md`）
- **日期**：2026-12-09 (UTC: 2026-12-09T09:27Z)
- **commit**：N/A（non-git workspace）
- **OS**：Microsoft Windows 10.0.26300 (`X64`)
- **.NET SDK**：`10.0.404`（`C:\Program Files\dotnet\sdk\10.0.404`）
- **Word 版本**：`16.0.20625.20174`
- **SQLite**：`Microsoft.Data.Sqlite 9.0.21`（`PRAGMA foreign_keys = ON;`，`Terms` 與 `ProjectAiConsents` 表）
- **Status**：PENDING INDEPENDENT REVIEW（builder self-run PASS）
- **Reviewer**：`verifier`（待獨立驗收）

## Output SHA-256

| Artifact | Path | SHA-256 | Details |
|---|---|---|---|
| `t13-terms-ai.png` | `03_Validation/evidence/T-13/t13-terms-ai.png` | `57148b613d0e9653c1f45ebd805b340a96a30f9bd853c7d6a52215e5a181de41` | `218,659 B` PNG (`1440x880`) |
| `Pending-Terms.csv` | `03_Validation/evidence/T-13/Pending-Terms.csv` | `137277d5f7b855d4431021a79f2807c8642108167d586619854b86777c89326a` | UTF-8 BOM (`EF BB BF`) + Formula escaping |
| `terms-state.json` | `03_Validation/evidence/T-13/terms-state.json` | `ce3e28aa1366f16fc30d21891ff03b420d9e1f60dcba012d0d6a552a432b85ab` | Serialized term states & `canAiWriteDocuments=false` |
| `ai-audit.json` | `03_Validation/evidence/T-13/ai-audit.json` | `831d8847087fdb700d0a897eaffd0d25615618c1b27b1b0f2d421ab76ee6337a` | Offline-default block log + consent + suggestion audit |

## 執行命令與實際結果

| Command | Exit Code | Expected | Actual | Result |
|---|---:|---|---|---|
| `dotnet build --no-restore` | 0 | 0 errors under `TreatWarningsAsErrors=true` | 0 errors | PASS |
| `dotnet test --no-build --verbosity normal` | 0 | `DeltaCAT.Tests` 84/84 + `DeltaCAT.Desktop.Tests` 11/11 pass (0 failed, 0 skipped) | `DeltaCAT.Tests: 84 passed`, `DeltaCAT.Desktop.Tests: 11 passed` (0 failed, 0 skipped) | PASS |
| `DeltaCAT.Desktop.exe --capture-screenshot ...\t13-terms-ai.png --view terms --scenario consented --width 1440 --height 880 --terms-out ...\terms-state.json --csv-out ...\Pending-Terms.csv --ai-audit-out ...\ai-audit.json` | 0 | Clean Terms & AI UI PNG; UTF-8 BOM CSV with leading `=`/`+`/`-`/`@`/`\t` escaped; initial unconsented AI blocked (`OfflinePolicyBlocked`), explicit consent enables suggestion-only (`writtenToDocument=false`); 0 lingering processes | `exit=0`, `lingering=0`, `218,659 B` PNG, `csvBom=True`, `formulaEscaped=True`, `offlineDefaultVerified=true`, `canAiWriteDocuments=false` | PASS |

## AC09 / AC13 驗收對照

- **舊譯優先與法規衝突處理（AC09）**：既有舊報表詞彙（`營業收入 -> Operating Revenue`）維持 `ExistingConfirmed` 優先；法規來源 `https://law.moj.gov.tw/LawClass/LawAll.aspx?pcode=G0400022` 必帶版本（`2025-12-01 Amendment`）、日期（`2025-12-01`）及 `IsOfficialTranslation=false`，與既有譯文衝突時標記為 `ConflictNeedsTranslator` 交譯者決定（`Keep Old` / `Confirm` / `Flag Conflict`）。
- **CSV 匯出與安全防護（`Delivery-Protocol.md`）**：`Pending-Terms.csv` 寫入 UTF-8 BOM（`0xEF,0xBB,0xBF`）與規範欄位 `中文,建議英文,舊譯證據位置,上下文,狀態,法規參考版本,法規日期,是否官方譯文`，並於公式字首（`=`、`+`、`-`、`@`、`\t`、`\r`）加上前置 `'` 防護試算表公式注入（如 `'+調整後EBITDA`、`'=Adjusted EBITDA`、`'-Summary table...`）。
- **預設離線與逐專案授權（AC13）**：預設 `OfflinePolicy.DefaultOffline()`（`AiEnabled=false`, `AllowOutboundNetwork=false`, `CanAiWriteDocuments=false`）；未授權請求於 `OfflineNetworkGuard` 阻擋並記錄 `OfflinePolicyBlocked`；授與可撤銷 `ProjectAiConsent` 後僅透過本地測試轉接器回傳建議草稿（`Accept` / `Save Edit` / `Reject`），全程 `WrittenToDocument=false`、零實網呼叫。
- **SQLite 持久化**：`LocalProjectRepository` 新增 `Terms` 與 `ProjectAiConsents` 資料表（`PRAGMA foreign_keys = ON;`、`ON DELETE CASCADE`）並記錄 AI 授權／撤銷稽核事件。

## 證據路徑

- [t13-terms-ai.png](t13-terms-ai.png)
- [Pending-Terms.csv](Pending-Terms.csv)
- [terms-state.json](terms-state.json)
- [ai-audit.json](ai-audit.json)
- [hashes.json](hashes.json)
