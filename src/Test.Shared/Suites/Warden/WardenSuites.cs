namespace Test.Shared.Suites.Warden
{
    using System.Collections.Generic;
    using Touchstone.Core;

    /// <summary>
    /// Every PepperX.Warden suite, in execution order. Included in <see cref="PepperXSuites.All"/>.
    /// </summary>
    public static class WardenSuites
    {
        /// <summary>
        /// The Warden suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    WardenSettingsSuite.Build(),
                    WardenReadinessSuite.Build(),
                    WardenHostSuite.Build(),
                    WardenTlsSuite.Build(),
                    WardenDatabaseSuite.Build(),
                    WardenIdentitySuite.Build(),
                    WardenAuthenticationSuite.Build(),
                    WardenKeyCacheSuite.Build(),
                    WardenSigningVectorsSuite.Build(),
                    WardenDataPlaneSuite.Build(),
                    WardenTenantSharesSuite.Build(),
                    WardenRespSuite.Build(),
                    WardenRespStateSuite.Build(),
                    WardenScriptSuite.Build(),
                    WardenScriptHttpSuite.Build(),
                    WardenLeaseSuite.Build(),
                    WardenSharedStateSuite.Build(),
                    WardenAuthorizationSuite.Build(),
                    WardenAuditSuite.Build(),
                    WardenAuditLoadSuite.Build(),
                    WardenAuditSharesSuite.Build(),
                    WardenAuditCallersSuite.Build(),
                    WardenScriptAuditSuite.Build(),
                    WardenRequestHistorySuite.Build(),
                    WardenAccountingSuite.Build(),
                    WardenNamespaceSuite.Build(),
                    WardenCoverageSuite.Build(),
                    WardenS3Suite.Build(),
                    WardenS3EndToEndSuite.Build(),
                    WardenRestSuite.Build(),
                    WardenRestEndToEndSuite.Build(),
                    WardenManagementSuite.Build(),
                    WardenFileProtocolSuite.Build(),
                    WardenNfsSuite.Build(),
                    WardenNfsKernelSuite.Build(),
                    WardenSmbClientsSuite.Build(),
                    WardenSmbSuite.Build(),
                    WardenSmbKerberosSuite.Build(),
                    WardenNfsKerberosSuite.Build(),
                    WardenSmbStateSuite.Build(),
                    TestTarget.Retarget(WardenSmbStateSuite.Build(), TestTargetEnum.Memory, WardenSmbStateSuite.MemorySkips),
                    WardenNfsStateSuite.Build(),
                    TestTarget.Retarget(WardenNfsStateSuite.Build(), TestTargetEnum.Memory, WardenNfsStateSuite.MemorySkips),
                    WardenStateBenchSuite.Build(),
                    WardenFileTelemetrySuite.Build(),
                    WardenMcpSuite.Build(),
                    WardenMcpEndToEndSuite.Build(),
                    WardenProxySuite.Build(),
                    WardenWebsocketSuite.Build(),
                    WardenWebsocketEndToEndSuite.Build(),
                    WardenMcpTcpSuite.Build(),
                    WardenMcpTcpEndToEndSuite.Build(),
                    WardenHarnessSuite.Build(),
                    WardenProtectionSuite.Build(),
                    WardenExampleDataSuite.Build(),
                    WardenBalanceSuite.Build(),
                    WardenBreachSuite.Build(),
                    WardenJsonAmbiguitySuite.Build(),
                    WardenScriptDenialSuite.Build(),
                    WardenVersioningSuite.Build(),
                    WardenSnapshotSuite.Build(),
                    WardenFileBatchSuite.Build(),
                    TestTarget.Retarget(WardenFileBatchSuite.Build(), TestTargetEnum.Memory),
                    WardenSnapshotFilesSuite.Build(),
                    TestTarget.Retarget(WardenSnapshotFilesSuite.Build(), TestTargetEnum.Memory)
                };
            }
        }
    }
}
