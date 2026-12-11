# Data Model (proposal)
UUID 主鍵，UTC 時戳；SQLite foreign_keys=ON，交易與 migration 版本化。文件原件存私有 project vault，DB 僅索引；敏感片段同樣不得提交 Git。
| 實體 | 主要欄位 |
|---|---|
| Project | id,name,locale,outputMode,excludeRules,yearMap,aiConsent |
| Batch | id,projectId,parentBatchId,baselineVersionId,status |
| DocumentVersion | id,batchId,role,path,sha256,byteSize,revisionPolicy |
| Block | id,versionId,partUri,structuralPath,kind,text,hash,contextHash,styleId,ordinal |
| RunSpan | id,blockId,start,end,xmlPath,formatHash,color,protectedBoundary |
| DiffItem | id,batchId,kind,status,confidence,reason,severity |
| DiffMember | diffId,blockId,side,ordinal |
| Alignment | id,batchId,confidence,method,approvedBy,status |
| AlignmentMember | alignmentId,blockId,side,ordinal |
| Translation | id,diffId,revisionNo,draft,approvedText,status,approvedBy |
| Term | id,projectId,source,target,context,status,provenance,referenceVersion |
| Patch | id,diffId,targetVersionId,operation,locator,expectedHash,payload,status |
| PatchDependency | patchId,dependsOnPatchId |
| QAResult | id,batchId,patchId,checkCode,severity,status,evidencePath |
| Artifact | id,batchId,kind,path,sha256,createdAt |
| AuditEvent | id,projectId,entityId,action,actor,time,beforeHash,afterHash |
| ChargeItem | id,batchId,diffId,unit,quantity,rate,amount,currency,policyVersion |
## 不變量
role: old_zh/old_en/new_zh/comparison/reference/golden_en；每批一個明確母版；任何 DocumentVersion 不就地覆寫。Block ID 只在對應版本有效，禁止跨版本依賴裸 ordinal。offset 以 UTF-16 code unit 定義且不得切斷 surrogate/組合字元。Approval 綁定來源與譯文 hash；變更使其失效。正式 Artifact 要所有 blocking QA pass。ChargeItem unique(batchId,diffId,policyVersion)；實際計價政策待客戶同意。

## NIE 與 TM 路由（v0.2）
| Entity | Fields |
|---|---|
| NumericOccurrence | id,blockId,spanList,raw,locationType,semanticType,calendar,canonicalDecimalString,unit,currency,scale,precision,sign,headerIds |
| NumericDecision | id,batchId,sourceOccurrenceId,targetOccurrenceId,policyVersion,evidenceJson,rendered,decisionState,tmRoute,expectedHash |
| NumericPolicy | id,projectId,version,scope,calendarRule,unitRule,precisionRule,approvedBy |
| NumericQA | id,decisionId,actualOccurrenceId,expectedCanonical,actualCanonical,status,reason |
| TMEntry | id,projectId,sourceText,targetText,sourceHash,targetHash,approvedBy,provenance,templateId |
多 span 按原節點保存；數值以精確字串序列化，ID/缺值不強制數值化。TM entry 僅 verified 正文或批准文字模板；純數值/表格數值禁止；不覆蓋原年度記憶。
