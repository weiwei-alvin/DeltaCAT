# Evidence: Ticket 16 — Desktop Image Review & Safe Replacement

- **Date:** 2026-12-10
- **Workspace:** `D:\Workplace\01_Projects\DeltaCat\DeltaCAT` (non-git workspace)
- **Status:** Implemented and Verified (AC08)

## 1. Environment Snapshot
- **OS:** `Microsoft Windows NT 10.0.26300.0` (Windows 11 X64)
- **.NET SDK:** `10.0.404`
- **Microsoft Word:** `16.0.20625` (COM `Word.Application 16.0`)

## 2. Implemented Changes
1. **Domain (`src/DeltaCAT.Domain/ImageReviewModels.cs`)** — Zero external references (no WPF, OpenXml, SQLite, or Word dependencies):
   - Added `ImageReviewDisposition`, `ImageObjectKind`, `ImageBlockDetail`, `ImageApprovalFingerprint`, `ImagePreviewMetadata`, `ImageRelationshipNode`, `ImageReviewItem`, and `ImageInventoryReviewSession`.
2. **Application (`src/DeltaCAT.Application/ImageReviewAndReplaceUseCase.cs`)** — Zero external references:
   - Reused `IFileHasher`, `IImageInventoryReader`, and `ApplyPatchPlanUseCase`.
   - Extracts image location (`PartUri`, `ContainingBlockPath`, `DrawingPath`, `DocPrId`, `DocPrName`), shared-reference relationship graph (`ImageRelationshipNode`, `SharedSiblingOccurrences`, `RelationshipGraphSummary`), and Before/After preview metadata (format, pixel dimensions parsed from PNG/JPEG/GIF/BMP/TIFF headers, EMU/pt extent, `srcRect` crop, byte size, SHA-256, copy-on-write plan).
   - Lists explicit block reasons and blocks automatic staging/confirmation/replacement for unsupported image types: linked/external (`r:link` / `TargetMode="External"`), embedded chart (`c:chart`), SmartArt (`dgm:relIds`), legacy VML (`w:pict` / `v:imagedata`), floating (`wp:anchor`), tracked revision (`w:ins`/`w:del`/`w:moveFrom`/`w:moveTo`), grouped graphics (`wpg:wgp` / `a:grpSp` / `v:group`), and unsupported formats (e.g. `image/svg+xml`, corrupt bytes).
   - Enforces SHA-256 hash-bound confirmation (`ImageApprovalFingerprint`), stale invalidation, reopen/void, and copy-on-write replacement affecting ONLY the confirmed reference(s).
3. **Desktop (`src/DeltaCAT.Desktop`)**:
   - `ViewModels/ImageReviewViewModels.cs`, `Views/ImageReviewView.xaml`, `Views/ImageReviewView.xaml.cs`: Added `6. Image Review` view showing image queue, location, shared-reference relationship map, explicit block reason banner, side-by-side Before/After visual thumbnails & metadata, copy-on-write apply, and audit trail.
   - Wired `Services/DesktopServiceFactory.cs`, `ViewModels/WorkbenchViewModels.cs` (`MainShellViewModel`), `MainWindow.xaml`, and `App.xaml.cs` (`--view image` smoke mode).
4. **Tests**:
   - `tests/DeltaCAT.Tests/ImageReviewAndReplaceTests.cs` (5 tests)
   - `tests/DeltaCAT.Desktop.Tests/ImageReviewViewModelTests.cs` (3 tests)

## 3. Build & Automated Test Verification
- `dotnet build --no-restore -m:1`:
  - **Exit code:** `0` (`0 個錯誤`, 0 C# warnings; offline `NU1900` NuGet audit warning only)
- `dotnet test --no-build --verbosity normal` (unfiltered full solution run):
  - `DeltaCAT.Tests`: **95 passed**, 0 failed, 0 skipped
  - `DeltaCAT.Desktop.Tests`: **18 passed**, 0 failed, 0 skipped
  - **Total:** **113 passed**, 0 failed, 0 skipped

## 4. Live Desktop Smoke & Visual Screenshot Inspection
- Command: `DeltaCAT.Desktop.exe --capture-screenshot ...\03_Validation\evidence\T-16\t16-image-review.png --view image --demo-fixture ...\tests\fixtures\synthetic\s07 --width 1480 --height 900 --review-out ...\03_Validation\evidence\T-16\image-audit.json --redline-out ...\03_Validation\evidence\T-16\s07-desktop-replaced.docx`
- **Exit code:** `0` (`lingeringDesktop=0`)
- Visual inspection of `03_Validation/evidence/T-16/t16-image-review.png`:
  - Clean `6. Image Review` tab active with all 5 `s07` images (`Logo1` `Applied`, `Logo2` `Pending`, `Chart1` `Pending`, `FloatingBanner` `Blocked: FloatingAnchorUnsupported`, `TrackedImage` `Blocked: TrackedRevisionImageUnsupported`).
  - Displays location (`/word/document.xml • /w:document/w:body/w:p[1] -> /w:document/w:body//w:drawing[1]`), shared-resource copy-on-write protection notice, post-apply relationship map (`/media/image3.png` `Rf5f884d132e349b1` for `Logo1`; `/word/media/image1.png` `rId1` untouched for `Logo2`; `/word/media/image2.png` `rId2` untouched for `Chart1, FloatingBanner, TrackedImage`), Before (red) and After (blue) preview thumbnails + extent/crop metadata, and audit history with zero overlap/clipping.
- CLI relationship verification (`dotnet run --project src/DeltaCAT.Cli --no-build -- docx images --input ...\s07-desktop-replaced.docx --out ...\output-image-relationships.json`):
  - `Logo1` (`docPrId=1`): `embedRelationshipId="Rf5f884d132e349b1"`, `targetMediaPartUri="/media/image3.png"`, `mediaSha256="46fae46b3fc10acbfae7ce4855b266557afdcdb3899450f71b6b3073e6f71920"`, `mediaReferenceCount=1`, `extent=914400x914400`, `sourceCrop={left:10000, right:10000}`.
  - `Logo2` (`docPrId=2`): `embedRelationshipId="rId1"`, `targetMediaPartUri="/word/media/image1.png"`, `mediaSha256="d28164035ce93ee7a7834207e024840f16b052d6288656ed22f551b244e7f42b"`, `mediaReferenceCount=1` (untouched).
  - `Chart1` / `FloatingBanner` / `TrackedImage`: `embedRelationshipId="rId2"`, `targetMediaPartUri="/word/media/image2.png"`, `mediaSha256="0151646fca36395dda40e102d79d049a0f21333b46e3a88ccc0c595f1e3eb543"`, `mediaReferenceCount=3` (untouched).

## 5. Real Windows Word (`WINWORD.EXE` 16.0) Verification
Source: `03_Validation/evidence/T-16/word-check.json`
- Pre-existing PID check: `beforeWinwordPids=[28180, 29504]`, `afterWinwordPids=[28180, 29504]`, `newLingeringWinwordPids=[]`.
- `s07-desktop-replaced.docx` vs `tests/fixtures/synthetic/s07/old_en.docx`:
  - `openedWithoutRepair=true` (`wordVersion="16.0"`, `wordBuild="16.0.20625"`)
  - `inlineCountMatches=true` (`4` inline shapes)
  - `floatingCountMatches=true` (`1` floating shape)
  - `logo1ExtentAndCropPreserved=true` (`widthPt=72`, `heightPt=72`, `cropLeft=0.15`, `cropRight=0.15`; `Logo2` `72x72`, `Chart1` `144x72`, `TrackedImage` `72x72`)

## 6. Fixture SHA-256 Invariance & Evidence Hashes
Source: `03_Validation/evidence/T-16/hashes.json`
- `allPrePostHashesIdentical=true`:
  - `tests/fixtures/synthetic/s07/old_en.docx`: `045f9300719f54903525dc8a42fe9fa53fceb70478a8af1f353094e5efb1ce7f`
  - `tests/fixtures/synthetic/s07/original-red.png`: `d28164035ce93ee7a7834207e024840f16b052d6288656ed22f551b244e7f42b`
  - `tests/fixtures/synthetic/s07/replacement-blue.png`: `46fae46b3fc10acbfae7ce4855b266557afdcdb3899450f71b6b3073e6f71920`
- Generated evidence artifacts:
  - `03_Validation/evidence/T-16/image-audit.json`: `b7efbb0b9687a73b2339de51f9293ecfa22ebe4663988ad3a90b1cfbdab235c4`
  - `03_Validation/evidence/T-16/output-image-relationships.json`: `d97e309113634767f25dd73bffc74f94bd69f7b28aacd422cec72993a15a3c22`
  - `03_Validation/evidence/T-16/s07-desktop-replaced.docx`: `a3edd34f0db3522f6983474f851e0bbcd1f908ded53b350218b6eee1ce1c2c72`
  - `03_Validation/evidence/T-16/t16-image-review.png`: `c3daa293eb69a41d2092c8ef461d235a8dede2571e0e7548b36837294d636493`
  - `03_Validation/evidence/T-16/word-check.json`: `727761bd41ee1280c85df404cb84ee927e37fdd6dbdd5e0d49775872f52b16ce`
