namespace Test.Shared
{
    using System.Collections.Generic;
    using Test.Shared.Suites;
    using Test.Shared.Suites.Probabilistic;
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
                DurableContractTarget durable = new DurableContractTarget();
                return new List<TestSuiteDescriptor>
                {
                    IdentifierSuite.Build(),
                    ModelValidationSuite.Build(),
                    EnumerationQuerySuite.Build(),
                    SerializationSuite.Build(),
                    SettingsSuite.Build(),
                    ModeSettingsSuite.Build(),
                    DataTypeAlgorithmSuite.Build(),
                    RdbValueSuite.Build(),
                    ValueEnvelopeSuite.Build(),
                    JsonSuite.Build(),
                    DataTypeParserSuite.Build(),
                    DataTypeEngineContractSuite.Build(MemoryTestHelper.NewEngine),
                    BloomSuite.Build(),
                    CuckooSuite.Build(),
                    CountMinSuite.Build(),
                    TopKSuite.Build(),
                    TDigestSuite.Build(),
                    VectorSetSuite.Build(),
                    DataTypeEngineContractSuite.Build(durable.CreateEngine, null, "Durable", durable.BeforeAsync, durable.AfterAsync,
                        DurableContractTarget.IsAvailable ? null : "PostgreSQL test database unavailable"),
                    SearchSchemaSuite.Build(),
                    SearchStemmerSuite.Build(),
                    SearchCommandSuite.Build(),
                    ExtentFormatSuite.Build(),
                    DiskStorageDriverSuite.Build(),
                    DiskStorageDriverSuite.Build(TestTargetEnum.Memory),
                    MemoryStorageDriverSuite.Build(),
                    MemoryMetadataDriverSuite.Build(),
                    MemoryAccountingSuite.Build(),
                    MemoryEvictionSuite.Build(),
                    MemoryExpirySuite.Build(),
                    TimeSeriesReferenceSuite.Build(),
                    ContainerCacheSettingsValidationSuite.Build(),
                    DatabaseMigrationSuite.Build(),
                    DurableSchemaSuite.Build(),
                    DurableMemberQuerySuite.Build(),
                    DurableEngineSuite.Build(),
                    DurableHashFieldExpirySuite.Build(),
                    SetMemberExpirySuite.Build(TestTargetEnum.Durable),
                    SetMemberExpirySuite.Build(TestTargetEnum.Memory),
                    FlushAllSuite.Build(TestTargetEnum.Durable),
                    FlushAllSuite.Build(TestTargetEnum.Memory),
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
                    TestTarget.Retarget(ObjectLifecycleSuite.Build(), TestTargetEnum.Memory),
                    MultipartUploadSuite.Build(),
                    TestTarget.Retarget(MultipartUploadSuite.Build(), TestTargetEnum.Memory),
                    MultipartConcurrencySuite.Build(),
                    TestTarget.Retarget(MultipartConcurrencySuite.Build(), TestTargetEnum.Memory),
                    ContainerCacheSuite.Build(),
                    ContainerCacheConcurrencySuite.Build(),
                    ContainerCacheConsistencySuite.Build(),
                    ContainerCacheSoakSuite.Build(),
                    MultiNodeSemanticsSuite.Build(),
                    RehydrationSuite.Build(),
                    ObjectExpirySuite.Build(),
                    TestTarget.Retarget(ObjectExpirySuite.Build(), TestTargetEnum.Memory),
                    ExpirySweeperSuite.Build(),
                    ExpiryMigrationSuite.Build(),
                    ExpiryRehydrationSuite.Build(),
                    ObjectNotificationSuite.Build(),
                    TestTarget.Retarget(ObjectNotificationSuite.Build(), TestTargetEnum.Memory),
                    RestApiSuite.Build(),
                    TestTarget.Retarget(RestApiSuite.Build(), TestTargetEnum.Memory),
                    S3ProtocolSuite.Build(),
                    TestTarget.Retarget(S3ProtocolSuite.Build(), TestTargetEnum.Memory),
                    S3MultipartSuite.Build(),
                    TestTarget.Retarget(S3MultipartSuite.Build(), TestTargetEnum.Memory),
                    RespInteropSuite.Build(),
                    TestTarget.Retarget(RespInteropSuite.Build(), TestTargetEnum.Memory),
                    WebsocketProtocolSuite.Build(),
                    TestTarget.Retarget(WebsocketProtocolSuite.Build(), TestTargetEnum.Memory),
                    McpProtocolSuite.Build(),
                    TestTarget.Retarget(McpProtocolSuite.Build(), TestTargetEnum.Memory),
                    ExpiryProtocolSuite.Build(),
                    TestTarget.Retarget(ExpiryProtocolSuite.Build(), TestTargetEnum.Memory),
                    RespRedisParitySuite.Build(),
                    TestTarget.Retarget(RespRedisParitySuite.Build(), TestTargetEnum.Memory),
                    RespSmokeParitySuite.Build(),
                    TestTarget.Retarget(RespSmokeParitySuite.Build(), TestTargetEnum.Memory),
                    RespServerCommandSuite.Build(),
                    TestTarget.Retarget(RespServerCommandSuite.Build(), TestTargetEnum.Memory),
                    RespStringSuite.Build(),
                    TestTarget.Retarget(RespStringSuite.Build(), TestTargetEnum.Memory),
                    RespBitSuite.Build(),
                    TestTarget.Retarget(RespBitSuite.Build(), TestTargetEnum.Memory),
                    RespHyperLogLogSuite.Build(),
                    TestTarget.Retarget(RespHyperLogLogSuite.Build(), TestTargetEnum.Memory),
                    RespKeySuite.Build(),
                    TestTarget.Retarget(RespKeySuite.Build(), TestTargetEnum.Memory),
                    RespSetSuite.Build(),
                    TestTarget.Retarget(RespSetSuite.Build(), TestTargetEnum.Memory),
                    RespSortedSetSuite.Build(),
                    TestTarget.Retarget(RespSortedSetSuite.Build(TestTargetEnum.Memory), TestTargetEnum.Memory),
                    ProtocolParitySuite.Build(),
                    TestTarget.Retarget(ProtocolParitySuite.Build(), TestTargetEnum.Memory),
                    LibraryTelemetrySuite.Build(),
                    TestTarget.Retarget(LibraryTelemetrySuite.Build(), TestTargetEnum.Memory),
                    OtlpLogExportSuite.Build(),
                    RobustnessSuite.Build(),
                    ModeServerSuite.Build(),
                    TestTarget.Retarget(RobustnessSuite.Build(), TestTargetEnum.Memory),
                    SearchQuerySuite.Build(),
                    SearchScoringSuite.Build(),
                    SearchAggregateSuite.Build(),
                    SearchTokenizerSuite.Build()
                };
            }
        }
    }
}
