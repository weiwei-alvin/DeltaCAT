using DeltaCAT.Application;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Desktop.Services;

public sealed record DesktopServices(
    Sha256FileHasher Hasher,
    CreateProjectAndRegisterSourcesUseCase ProjectCreator,
    InspectDocxUseCase DocxInspector,
    EnvironmentCheckService EnvironmentChecker,
    CrossLanguageAlignmentUseCase AlignmentUseCase,
    OpenXmlDocxInventoryReader InventoryReader,
    TermsAndAiUseCase TermsUseCase,
    OfflineNetworkGuard OfflineGuard,
    OfflineMockOutboundTransport MockTransport,
    TextReviewAndApplyUseCase ReviewApplyUseCase,
    LocalProjectRepository ProjectRepository,
    OpenXmlTableInventoryReader TableReader,
    InMemoryFakeTmSink TmSink,
    NumericIntelligenceUseCase NieUseCase,
    NumericTableReviewUseCase NumericTableReviewUseCase,
    OpenXmlImageInventoryReader ImageReader,
    ImageReviewAndReplaceUseCase ImageReviewUseCase,
    QaAndDeliveryBundleUseCase QaDeliveryUseCase,
    NextBatchReuseAndPricingUseCase BatchReusePricingUseCase);

public static class DesktopServiceFactory
{
    public static DesktopServices CreateImportOrchestrator()
    {
        var hasher = new Sha256FileHasher();
        var safety = new DocxSafetyInspector();
        var invReader = new OpenXmlDocxInventoryReader(safety, hasher);
        var revProjector = new OpenXmlRevisionProjector(safety, hasher);
        var repo = new LocalProjectRepository();
        var tableReader = new OpenXmlTableInventoryReader(safety, hasher);
        var imageReader = new OpenXmlImageInventoryReader(safety, hasher);

        var creator = new CreateProjectAndRegisterSourcesUseCase(
            hasher,
            safety,
            repo,
            revProjector,
            invReader);

        var inspector = new InspectDocxUseCase(
            hasher,
            safety,
            invReader,
            revProjector);

        var envChecker = new EnvironmentCheckService(new WindowsEnvironmentProbe());
        var aligner = new CrossLanguageAlignmentUseCase(hasher, safety, invReader, revProjector);
        var mockTransport = new OfflineMockOutboundTransport();
        var offlineGuard = new OfflineNetworkGuard(mockTransport);
        var termsUseCase = new TermsAndAiUseCase(offlineGuard);

        var redlineApply = new ApplyPatchPlanUseCase(hasher, safety, new OpenXmlRedlinePatcher(safety, hasher));
        var trackedApply = new ApplyPatchPlanUseCase(hasher, safety, new OpenXmlTrackedRevisionPatcher(safety, hasher));
        var exporter = new TransactionalExportUseCase(hasher, safety, invReader, revProjector, redlineApply, trackedApply);
        var reviewUseCase = new TextReviewAndApplyUseCase(hasher, invReader, exporter);
        var tmSink = new InMemoryFakeTmSink();
        var nieUseCase = new NumericIntelligenceUseCase(hasher, safety, invReader, tableReader, tmSink);
        var numericTableReviewUseCase = new NumericTableReviewUseCase(
            hasher, invReader, tableReader, revProjector, nieUseCase, exporter, tmSink, redlineApply);
        var imageReviewUseCase = new ImageReviewAndReplaceUseCase(hasher, imageReader, redlineApply);
        var qaDeliveryUseCase = new QaAndDeliveryBundleUseCase(
            hasher, safety, invReader, revProjector, redlineApply, trackedApply, tableReader);
        var batchReusePricingUseCase = new NextBatchReuseAndPricingUseCase(hasher, revProjector);

        return new DesktopServices(
            hasher,
            creator,
            inspector,
            envChecker,
            aligner,
            invReader,
            termsUseCase,
            offlineGuard,
            mockTransport,
            reviewUseCase,
            repo,
            tableReader,
            tmSink,
            nieUseCase,
            numericTableReviewUseCase,
            imageReader,
            imageReviewUseCase,
            qaDeliveryUseCase,
            batchReusePricingUseCase);
    }
}
