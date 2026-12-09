namespace Test.Shared.Suites.Warden
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// W1.8: readiness aggregation, failures, timeouts, and draining.
    /// </summary>
    public static class WardenReadinessSuite
    {
        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "WardenReadiness",
                displayName: "Warden readiness",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("WardenReadiness", "AllPass", "Ready when every check passes", async _ =>
                    {
                        ReadinessService service = new ReadinessService();
                        service.Add(new StaticReadinessCheck("a", "pass"));
                        service.Add(new StaticReadinessCheck("b", "pass"));
                        ReadinessReport report = await service.CheckAsync(CancellationToken.None).ConfigureAwait(false);
                        Check.True(report.Ready, "ready");
                        Check.Equal(2, report.Checks.Count, "two results");
                        Check.Equal("a", report.Checks[0].Name, "registration order");
                    }),

                    new TestCaseDescriptor("WardenReadiness", "OneFails", "Not ready when one check fails, throws, or hangs", async _ =>
                    {
                        ReadinessService service = new ReadinessService();
                        service.CheckTimeoutMs = 200;
                        service.Add(new StaticReadinessCheck("ok", "pass"));
                        service.Add(new StaticReadinessCheck("bad", "fail"));
                        service.Add(new StaticReadinessCheck("thrower", "throw"));
                        service.Add(new StaticReadinessCheck("slow", "hang"));
                        ReadinessReport report = await service.CheckAsync(CancellationToken.None).ConfigureAwait(false);
                        Check.False(report.Ready, "not ready");
                        Check.True(report.Checks[0].Ready, "ok passes");
                        Check.False(report.Checks[1].Ready, "bad fails");
                        Check.False(report.Checks[2].Ready, "thrower fails");
                        Check.True(report.Checks[2].Detail != null && report.Checks[2].Detail!.Contains("boom"), "exception reported");
                        Check.False(report.Checks[3].Ready, "slow fails");
                        Check.True(report.Checks[3].Detail != null && report.Checks[3].Detail!.Contains("timed out"), "timeout reported");
                    }),

                    new TestCaseDescriptor("WardenReadiness", "Draining", "A draining instance is never ready", async _ =>
                    {
                        ReadinessService service = new ReadinessService();
                        service.Add(new StaticReadinessCheck("ok", "pass"));
                        service.BeginDraining();
                        ReadinessReport report = await service.CheckAsync(CancellationToken.None).ConfigureAwait(false);
                        Check.True(report.Draining, "draining");
                        Check.False(report.Ready, "not ready");
                    }),

                    new TestCaseDescriptor("WardenReadiness", "NodeUnreachable", "The node check fails for an address with nothing listening", async _ =>
                    {
                        using (NodeHealthCheck check = new NodeHealthCheck("127.0.0.1", WardenTestPorts.Free(), 500))
                        {
                            ReadinessCheckResult result = await check.CheckAsync(CancellationToken.None).ConfigureAwait(false);
                            Check.False(result.Ready, "not ready");
                            Check.Equal("0 of 1 nodes healthy", result.Detail, "detail");
                        }
                    })
                });
        }
    }
}
