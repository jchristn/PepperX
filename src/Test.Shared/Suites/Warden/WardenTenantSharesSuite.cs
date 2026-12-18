namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Server.DataPlane;
    using Switchboard.Core;
    using Touchstone.Core;

    /// <summary>
    /// Each tenant's share of the requests under way to the nodes (<c>Backend.TenantShare</c>) at the gate: a slot is
    /// given back once, in whatever order a request takes it, is cancelled, and is reported finished.
    /// </summary>
    public static class WardenTenantSharesSuite
    {
        private const int _Share = 2;

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "WardenTenantShares",
                displayName: "Warden tenant shares",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("WardenTenantShares", "Orders", "Every order of taking a slot, cancelling, timing out, failing, and the report that the request ended gives the slot back once", _ => OrdersAsync()),
                    new TestCaseDescriptor("WardenTenantShares", "Storm", "After thousands of requests that end at random moments, the tenant has its whole share", _ => StormAsync()),
                    new TestCaseDescriptor("WardenTenantShares", "LostReport", "The slot of a request whose report was lost comes back once its listener serves no such request, never while it may still run", _ => LostReportAsync())
                });
        }

        private static async Task OrdersAsync()
        {
            foreach (string order in new string[] { "normal", "twice", "in handler", "handler throws", "handler cancelled", "reported, then handler throws" })
            {
                DataPlaneGate gate = Gate();
                gate.Register(DataPlaneIds.RestHandler, (context, token) =>
                {
                    if (order == "in handler" || order.StartsWith("reported", StringComparison.Ordinal)) gate.Completed(context.RequestId);
                    if (order.EndsWith("throws", StringComparison.Ordinal)) throw new InvalidOperationException("test");
                    if (order == "handler cancelled") throw new OperationCanceledException();
                    return Task.FromResult(Forward());
                });

                for (int i = 0; i < _Share + 1; i++)
                {
                    string id = order + i;
                    try
                    {
                        await gate.DecideAsync(Request(id), CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    catch (OperationCanceledException)
                    {
                    }

                    if (order != "in handler" && !order.StartsWith("reported", StringComparison.Ordinal)) gate.Completed(id);
                    if (order == "twice") gate.Completed(id);
                }

                await WholeShareAsync(gate, order).ConfigureAwait(false);
            }

            // Orders while the request waits for a slot.
            foreach (string order in new string[] { "times out", "cancelled, then reported", "reported, then cancelled", "reported, then gets the slot", "gets the slot, then reported" })
            {
                DataPlaneGate gate = Gate();
                gate.SlotWait = TimeSpan.FromMilliseconds(order == "times out" ? 50 : 30000);
                gate.Register(DataPlaneIds.RestHandler, (context, token) => Task.FromResult(Forward()));
                for (int i = 0; i < _Share; i++) await gate.DecideAsync(Request("held" + i), CancellationToken.None).ConfigureAwait(false);
                using (CancellationTokenSource cancel = new CancellationTokenSource())
                {
                    Task<GatewayDecision> waiting = gate.DecideAsync(Request("waiting"), cancel.Token);
                    if (order.StartsWith("reported", StringComparison.Ordinal)) gate.Completed("waiting");
                    if (order.Contains("cancelled", StringComparison.Ordinal))
                    {
                        await cancel.CancelAsync().ConfigureAwait(false);
                        await Check.ThrowsAsync<OperationCanceledException>(async () => await waiting.ConfigureAwait(false), order).ConfigureAwait(false);
                    }

                    if (order.EndsWith("the slot", StringComparison.Ordinal) || order.StartsWith("gets", StringComparison.Ordinal)) gate.Completed("held0");
                    if (!order.Contains("cancelled", StringComparison.Ordinal)) await waiting.ConfigureAwait(false);
                    gate.Completed("waiting");
                    for (int i = 0; i < _Share; i++) gate.Completed("held" + i);
                }

                await WholeShareAsync(gate, order).ConfigureAwait(false);
            }
        }

        private static async Task StormAsync()
        {
            int seed = Environment.TickCount;
            DataPlaneGate gate = Gate();
            gate.SlotWait = TimeSpan.FromMilliseconds(5);
            gate.Register(DataPlaneIds.RestHandler, async (context, token) =>
            {
                await Task.Yield();
                return Forward();
            });

            List<Task> callers = new List<Task>();
            for (int k = 0; k < 16; k++)
            {
                int caller = k;
                callers.Add(Task.Run(async () =>
                {
                    Random random = new Random(seed + caller);
                    for (int i = 0; i < 500; i++)
                    {
                        string id = caller + "-" + i;
                        using (CancellationTokenSource cancel = new CancellationTokenSource())
                        {
                            Task<GatewayDecision> decision = gate.DecideAsync(Request(id), cancel.Token);
                            if (random.Next(3) == 0) await Task.Yield();
                            if (random.Next(3) == 0) await cancel.CancelAsync().ConfigureAwait(false);
                            bool early = random.Next(2) == 0;
                            if (early) gate.Completed(id);
                            try
                            {
                                await decision.ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                            }

                            if (!early) gate.Completed(id);
                        }
                    }
                }));
            }

            await Task.WhenAll(callers).ConfigureAwait(false);
            await WholeShareAsync(gate, "storm, seed " + seed).ConfigureAwait(false);
        }

        private static async Task LostReportAsync()
        {
            DataPlaneGate gate = Gate();
            int serving = 0;
            gate.InFlight = listener => listener == "rest" ? serving : 1;
            gate.Register(DataPlaneIds.RestHandler, (context, token) => Task.FromResult(Forward()));
            for (int i = 0; i < _Share; i++)
            {
                serving++;
                Check.Equal(GatewayDecisionKindEnum.Continue, (await gate.DecideAsync(Request("lost" + i), CancellationToken.None).ConfigureAwait(false)).Kind, "request " + i);
            }

            // Both may still run, then one of them.
            for (int running = _Share; running > 0; running--)
            {
                serving = running + 1;
                Check.Equal(GatewayDecisionKindEnum.Respond, (await gate.DecideAsync(Request("over" + running), CancellationToken.None).ConfigureAwait(false)).Kind, "over the share while " + running + " run");
                gate.Completed("over" + running);
            }

            // A request that Switchboard no longer waits for is not the one being served.
            serving = 1;
            using (CancellationTokenSource gone = new CancellationTokenSource())
            {
                await gone.CancelAsync().ConfigureAwait(false);
                await Check.ThrowsAsync<OperationCanceledException>(async () => await gate.DecideAsync(Request("gone"), gone.Token).ConfigureAwait(false), "cancelled").ConfigureAwait(false);
                gate.Completed("gone");
            }

            gate.InFlight = null;
            Check.Equal(GatewayDecisionKindEnum.Respond, (await gate.DecideAsync(Request("unknown"), CancellationToken.None).ConfigureAwait(false)).Kind, "still over the share");
            gate.Completed("unknown");

            // The listener serves only the request that asks, so the others have ended, and their reports never came.
            gate.InFlight = listener => 1;
            Check.Equal(GatewayDecisionKindEnum.Continue, (await gate.DecideAsync(Request("alone"), CancellationToken.None).ConfigureAwait(false)).Kind, "alone on the listener");
            gate.Completed("alone");
            for (int i = 0; i < _Share; i++) gate.Completed("lost" + i);
            gate.InFlight = null;
            await WholeShareAsync(gate, "lost reports").ConfigureAwait(false);
        }

        private static DataPlaneGate Gate()
        {
            DataPlaneGate gate = new DataPlaneGate(null);
            gate.Slots = new TenantSlots(_Share);
            gate.SlotWait = TimeSpan.FromMilliseconds(50);
            return gate;
        }

        private static GatewayDecisionContext Request(string id)
        {
            return new GatewayDecisionContext { RequestId = id, HandlerKey = DataPlaneIds.RestHandler, ListenerId = "rest", Path = "/v1.0/containers/box/object" };
        }

        private static GatewayDecision Forward()
        {
            GatewayDecision decision = GatewayDecision.Continue();
            decision.Identity = "tenant/user";
            return decision;
        }

        private static async Task WholeShareAsync(DataPlaneGate gate, string order)
        {
            gate.SlotWait = TimeSpan.FromMilliseconds(50);
            gate.Register(DataPlaneIds.RestHandler, (context, token) => Task.FromResult(Forward()));
            int free = 0;
            while (free <= _Share && (await gate.DecideAsync(Request("probe" + free), CancellationToken.None).ConfigureAwait(false)).Kind == GatewayDecisionKindEnum.Continue) free++;
            Check.Equal(_Share, free, "requests the tenant may have under way afterwards: " + order);
        }
    }
}
