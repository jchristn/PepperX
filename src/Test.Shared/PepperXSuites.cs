namespace Test.Shared
{
    using System.Collections.Generic;
    using Test.Shared.Suites;
    using Touchstone.Core;

    /// <summary>
    /// Central registry of PepperX test suite descriptors. Runners consume <see cref="All"/>.
    /// Suites are added phase by phase; see PEPPERX_PLAN.md Appendix A for the target set.
    /// </summary>
    public static class PepperXSuites
    {
        /// <summary>
        /// All registered test suites, in execution order.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    IdentifierSuite.Build(),
                    ModelValidationSuite.Build(),
                    EnumerationQuerySuite.Build(),
                    SerializationSuite.Build(),
                    SettingsSuite.Build(),
                    ModeSettingsSuite.Build(),
                    DataTypeAlgorithmSuite.Build(),
                    ValueEnvelopeSuite.Build(),
                    DataTypeParserSuite.Build(),
                    SearchSchemaSuite.Build(),
                    SearchStemmerSuite.Build(),
                    DataTypeEngineContractSuite.Build(),
                    SearchCommandSuite.Build(),
                    ExtentFormatSuite.Build(),
                    DiskStorageDriverSuite.Build(),
                    DiskStorageDriverSuite.Build(TestTargetEnum.Memory),
                    MemoryStorageDriverSuite.Build(),
                    MemoryMetadataDriverSuite.Build(),
                    MemoryAccountingSuite.Build(),
                    MemoryEvictionSuite.Build(),
                    MemoryExpirySuite.Build(),
                    ContainerCacheSettingsValidationSuite.Build(),
                    DatabaseMigrationSuite.Build(),
                    DurableSchemaSuite.Build(),
                    DurableMemberQuerySuite.Build(),
                    DurableEngineSuite.Build(),
                    DurableSnapshotSuite.Build(),
                    DatabaseContainerSuite.Build(),
                    DatabaseContainerSuite.Build(TestTargetEnum.Memory),
                    DatabaseContainerCacheSuite.Build(),
                    DatabaseContainerCacheSuite.Build(TestTargetEnum.Memory),
                    DatabaseExtentSuite.Build(),
                    DatabaseExtentSuite.Build(TestTargetEnum.Memory),
                    DatabaseLeaseSuite.Build(),
                    DatabaseLeaseSuite.Build(TestTargetEnum.Memory),
                    DatabaseEnumerationSuite.Build(),
                    DatabaseEnumerationSuite.Build(TestTargetEnum.Memory),
                    DatabaseRequestHistorySuite.Build(),
                    DatabaseRequestHistorySuite.Build(TestTargetEnum.Memory),
                    DatabaseMultipartSuite.Build(),
                    DatabaseMultipartSuite.Build(TestTargetEnum.Memory),
                    ObjectLifecycleSuite.Build(),
                    MultipartUploadSuite.Build(),
                    MultipartConcurrencySuite.Build(),
                    ContainerCacheSuite.Build(),
                    ContainerCacheConcurrencySuite.Build(),
                    ContainerCacheConsistencySuite.Build(),
                    ContainerCacheSoakSuite.Build(),
                    MultiNodeSemanticsSuite.Build(),
                    RehydrationSuite.Build(),
                    ObjectExpirySuite.Build(),
                    ExpirySweeperSuite.Build(),
                    ExpiryMigrationSuite.Build(),
                    ExpiryRehydrationSuite.Build(),
                    ObjectNotificationSuite.Build(),
                    RestApiSuite.Build(),
                    S3ProtocolSuite.Build(),
                    S3MultipartSuite.Build(),
                    RespInteropSuite.Build(),
                    WebsocketProtocolSuite.Build(),
                    McpProtocolSuite.Build(),
                    ExpiryProtocolSuite.Build(),
                    RespRedisParitySuite.Build(),
                    ProtocolParitySuite.Build(),
                    LibraryTelemetrySuite.Build(),
                    OtlpLogExportSuite.Build(),
                    RobustnessSuite.Build(),
                    SearchQuerySuite.Build(),
                    SearchScoringSuite.Build(),
                    SearchAggregateSuite.Build(),
                    SearchTokenizerSuite.Build()
                };
            }
        }
    }
}
