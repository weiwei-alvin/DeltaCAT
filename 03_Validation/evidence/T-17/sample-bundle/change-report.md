# DeltaCAT Delivery Change & QA Report — T17-Delivery-p0-009

- **Generated (UTC):** 2026-12-10T16:23:05.5058670+00:00
- **Delivery Status:** FORMAL DELIVERY
- **Output Mode:** TrackRevisions
- **Source DOCX:** `D:\Workplace\01_Projects\DeltaCat\DeltaCAT\tests\fixtures\synthetic\p0-009\old_en.docx` (`53a03080c14d022998bb89426b57793a0d04cfb1276cf662ccf59ea413cde236`)
- **Output DOCX:** `D:\Workplace\01_Projects\DeltaCat\DeltaCAT\03_Validation\evidence\T-17\sample-bundle\output-delivery.docx` (`3820b25ded5fc4642a9392d441f5d75c135c65bb41cdf9a6acaec0b52ab32593`)
- **QA Summary:** READY FOR FORMAL DELIVERY • 0 unresolved blockers • 2 warning(s) • 12 resolved

## QA Category Breakdown
| Category | Total | Blocking Open | Warnings | Resolved/Waived |
|---|---:|---:|---:|---:|
| Text | 1 | 0 | 0 | 1 |
| Numeric | 8 | 0 | 0 | 8 |
| Terminology | 3 | 0 | 1 | 2 |
| Image | 0 | 0 | 0 | 0 |
| Structure | 1 | 0 | 1 | 0 |
| Revision | 0 | 0 | 0 | 0 |
| Layout | 1 | 0 | 0 | 1 |

## Itemized Changes
| Category | Location | Kind | Status | Before | After |
|---|---|---|---|---|---|
| Text | `/w:document/w:body/w:p[1]` | Modify | Approved | Year: 2025 | Year: 2026 |
| Numeric | `/w:document/w:body/w:p[1]` | ProseNumeric | Approved | 2025 | 2026 |
| Numeric | `/w:document/w:body/w:p[2]` | ProseNumeric | Approved | NT$5.0 billion | NT$5.6 billion |
| Numeric | `/w:document/w:body/w:p[2]` | ProseNumeric | Approved | 12.5% | 2026 |
| Numeric | `/w:document/w:body/w:p[2]` | ProseNumeric | Approved | 12.5% | 13.0% |
| Numeric | `/w:document/w:body/w:tbl[1]/w:tr[2]/w:tc[2]/w:p[1]` | TablePureNumeric | Unchanged | (1,100) | (1,100) |
| Numeric | `/w:document/w:body/w:tbl[1]/w:tr[2]/w:tc[3]/w:p[1]` | TablePureNumeric | Approved | (1,200) | (1,500) |
| Numeric | `/w:document/w:body/w:tbl[1]/w:tr[3]/w:tc[2]/w:p[1]` | TablePureNumeric | Unchanged | 11,000 | 11,000 |
| Numeric | `/w:document/w:body/w:tbl[1]/w:tr[3]/w:tc[3]/w:p[1]` | TablePureNumeric | Approved | 12,345 | 13,456 |
| Terminology | `/w:document/w:body/w:p[1]` | OldReport | ExistingConfirmed | 合併營業收入 | consolidated operating revenue |
| Terminology | `/w:document/w:body/w:p[2]` | ClientGlossary | PendingReview | 營業毛利率 | gross profit margin |
| Terminology | `/w:document/w:body/w:tbl[1]` | RegulatoryRef | ConflictNeedsTranslator | 淨損 | operating deficit |

## Unresolved Warnings / Resolved Blockers
- **[Text] [Info/Resolved]** `/w:document/w:body/w:p[1]` — Text Modify Approved: Approved/applied target text at '/w:document/w:body/w:p[1]' (rev#1). *(Resolution: Disposition=Approved by review-stage)*
- **[Numeric] [Info/Resolved]** `/w:document/w:body/w:p[1]` — Numeric/table item Approved: '115' -> '2026' (TM=None). *(Resolution: Disposition=Approved by numeric-stage)*
- **[Numeric] [Info/Resolved]** `/w:document/w:body/w:p[2]` — Numeric/table item Approved: '新台幣56億元' -> 'NT$5.6 billion' (TM=ApprovedFullParagraphOnly). *(Resolution: Disposition=Approved by numeric-stage)*
- **[Numeric] [Info/Resolved]** `/w:document/w:body/w:p[2]` — Numeric/table item Approved: '115' -> '2026' (TM=ApprovedFullParagraphOnly). *(Resolution: Disposition=Approved by numeric-stage)*
- **[Numeric] [Info/Resolved]** `/w:document/w:body/w:p[2]` — Numeric/table item Approved: '13.0%' -> '13.0%' (TM=ApprovedFullParagraphOnly). *(Resolution: Disposition=Approved by numeric-stage)*
- **[Numeric] [Info/Resolved]** `/w:document/w:body/w:tbl[1]/w:tr[2]/w:tc[2]/w:p[1]` — Numeric/table item Unchanged: '(1,100)' -> '(1,100)' (TM=NoneNumericTableCell). *(Resolution: Disposition=Unchanged by numeric-stage)*
- **[Numeric] [Info/Resolved]** `/w:document/w:body/w:tbl[1]/w:tr[2]/w:tc[3]/w:p[1]` — Numeric/table item Approved: '(1,500)' -> '(1,500)' (TM=NoneNumericTableCell). *(Resolution: Disposition=Approved by numeric-stage)*
- **[Numeric] [Info/Resolved]** `/w:document/w:body/w:tbl[1]/w:tr[3]/w:tc[2]/w:p[1]` — Numeric/table item Unchanged: '11,000' -> '11,000' (TM=NoneNumericTableCell). *(Resolution: Disposition=Unchanged by numeric-stage)*
- **[Numeric] [Info/Resolved]** `/w:document/w:body/w:tbl[1]/w:tr[3]/w:tc[3]/w:p[1]` — Numeric/table item Approved: '13,456' -> '13,456' (TM=NoneNumericTableCell). *(Resolution: Disposition=Approved by numeric-stage)*
- **[Terminology] [Info/Resolved]** `/w:document/w:body/w:p[1]` — Terminology ExistingConfirmed: 合併營業收入: Selected 'consolidated operating revenue' (/w:document/w:body/w:p[1]). *(Resolution: Status=ExistingConfirmed by terms-stage)*
- **[Terminology] [Warning/Open]** `/w:document/w:body/w:p[2]` — Pending terminology confirmation: 營業毛利率 -> gross profit margin: Exported to Pending-Terms.csv for client/translator confirmation (/w:document/w:body/w:p[2]).
- **[Terminology] [Blocking/Resolved]** `/w:document/w:body/w:tbl[1]` — Terminology conflict: 淨損: Conflict between candidate translations [operating deficit, net loss] at '/w:document/w:body/w:tbl[1]'. *(Resolution: Verified in desktop QA & Windows Word layout inspection. by DeltaCAT-Desktop)*
- **[Structure] [Warning/Open]** `/word/document.xml` — Baseline OpenXML SDK schema notice: /w:document[1]/w:body[1]/w:tbl[1]: The element has unexpected child element 'http://schemas.openxmlformats.org/wordprocessingml/2006/main:tblGrid'. List of possible elements expected: <http://schemas.openxmlformats.org/wordprocessingml/2006/main:bookmarkEnd>,<http://schemas.openxmlformats.org/wordprocessingml/2006/main:bookmarkStart>,<http://schemas.openxmlformats.org/wordprocessingml/2006/main:commentRangeEnd>,<http://schemas.openxmlformats.org/wordprocessingml/2006/main:commentRangeStart>,<http://schemas.openxmlformats.org/wordprocessingml/2006/main:customXmlDelRangeEnd>,<http://schemas.openxmlformats.org/wordprocessingml/2006/main:customXmlDelRangeStart>,<http://schemas.openxmlformats.org/wordprocessingml/2006/main:customXmlInsRangeEnd>,<http://schemas.openxmlformats.org/wordprocessingml/2006/main:customXmlInsRangeStart>,<http://schemas.openxmlformats.org/wordprocessingml/2006/main:customXmlMoveFromRangeEnd>,<http://schemas.openxmlformats.org/wordprocessingml/2006/main:customXmlMoveFromRangeStart>,<http://schemas.openxmlformats.org/wordprocessingml/2006/main:customXmlMoveToRangeEnd>,<http://schemas.openxmlformats.org/wordprocessingml/2006/main:customXmlMoveToRangeStart>,<http://schemas.openxmlformats.org/wordprocessingml/2006/main:moveFromRangeEnd>,<http://schemas.openxmlformats.org/wordprocessingml/2006/main:moveFromRangeStart>,<http://schemas.openxmlformats.org/wordprocessingml/2006/main:moveToRangeEnd>,<http://schemas.openxmlformats.org/wordprocessingml/2006/main:moveToRangeStart>.
- **[Layout] [Blocking/Resolved]** `(document-layout)` — Layout & Word page-flow verification pending: Open output DOCX in Windows Word, inspect page breaks, table alignment, image placement, and Accept/Reject rendering before formal delivery. *(Resolution: Verified in desktop QA & Windows Word layout inspection. by DeltaCAT-Desktop)*
