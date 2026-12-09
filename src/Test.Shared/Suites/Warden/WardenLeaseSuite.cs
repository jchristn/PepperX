namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// W14.3: leases. One holder at a time, renewal, takeover after expiry, release, a race between replicas, and a
    /// stalled holder giving up its claim locally.
    /// </summary>
    public static class WardenLeaseSuite
    {
        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            string p = WardenTestDatabase.Provider.ToString();
            return new TestSuiteDescriptor(
                suiteId: "WardenLeases",
                displayName: "Warden leases (" + p + ")",
                cases: new List<TestCaseDescriptor>
                {
                    Case("Exclusive", p + ": one holder at a time; the holder renews", ExclusiveAsync),
                    Case("Takeover", p + ": another replica takes an expired lease; release frees it at once", TakeoverAsync),
                    Case("Race", p + ": replicas racing for a free or expired lease produce exactly one holder", RaceAsync),
                    Case("Keeper", p + ": the keeper holds, renews, and stops believing it holds a lease it could not renew", KeeperAsync),
                    Case("List", p + ": leases list by name prefix with their creation and last update times; pattern characters are refused", ListAsync)
                });
        }

        private static TestCaseDescriptor Case(string id, string name, Func<WardenAuthFixture, Task> body)
        {
            return new TestCaseDescriptor("WardenLeases", id, name, async _ =>
            {
                await using (WardenAuthFixture f = await WardenAuthFixture.OpenAsync().ConfigureAwait(false))
                {
                    await body(f).ConfigureAwait(false);
                }
            });
        }

        private static async Task ExclusiveAsync(WardenAuthFixture f)
        {
            DatabaseDriverBase a = f.Identity.Database;
            DatabaseDriverBase b = await f.ReplicaAsync().ConfigureAwait(false);
            DateTime now = f.Now;
            Check.True(await a.Leases.TryAcquireAsync("job", "a", now, now.AddSeconds(30)).ConfigureAwait(false), "a takes a free lease");
            Check.False(await b.Leases.TryAcquireAsync("job", "b", now.AddSeconds(5), now.AddSeconds(35)).ConfigureAwait(false), "b cannot take a held lease");
            Check.True(await a.Leases.TryAcquireAsync("job", "a", now.AddSeconds(10), now.AddSeconds(40)).ConfigureAwait(false), "a renews");
            Lease? lease = await b.Leases.ReadAsync("job").ConfigureAwait(false);
            Check.NotNull(lease, "lease readable from the other replica");
            Check.Equal("a", lease!.Holder, "holder");
            Check.True(Math.Abs((lease.ExpiresUtc - now.AddSeconds(40)).TotalSeconds) < 1, "renewal moved the expiry");
            Check.False(await b.Leases.TryAcquireAsync("job", "b", now.AddSeconds(35), now.AddSeconds(65)).ConfigureAwait(false), "b still cannot take it before the renewed expiry");
            Check.True(await b.Leases.TryAcquireAsync("other", "b", now, now.AddSeconds(30)).ConfigureAwait(false), "leases are independent by name");
        }

        private static async Task ListAsync(WardenAuthFixture f)
        {
            DatabaseDriverBase a = f.Identity.Database;
            DatabaseDriverBase b = await f.ReplicaAsync().ConfigureAwait(false);
            DateTime now = f.Now;
            Check.True(await a.Leases.TryAcquireAsync("node-drain:10.0.0.7", "warden-drain", now, now.AddYears(1)).ConfigureAwait(false), "first drain row");
            Check.True(await b.Leases.TryAcquireAsync("node-drain:10.0.0.8", "warden-drain", now.AddSeconds(1), now.AddYears(1)).ConfigureAwait(false), "second drain row");
            Check.True(await a.Leases.TryAcquireAsync("instance:abc", "host-1", now, now.AddSeconds(30)).ConfigureAwait(false), "heartbeat row");
            Check.True(await a.Leases.TryAcquireAsync("node-drain:10.0.0.7", "warden-drain", now.AddSeconds(5), now.AddYears(1)).ConfigureAwait(false), "renewed drain row");

            List<Lease> drains = await b.Leases.ListAsync("node-drain:").ConfigureAwait(false);
            Check.Equal(2, drains.Count, "two drain rows");
            Check.Equal("node-drain:10.0.0.7", drains[0].Name, "ordered by name");
            Check.Equal("warden-drain", drains[0].Holder, "holder");
            Check.True(Math.Abs((drains[0].CreatedUtc - now).TotalSeconds) < 1, "a renewal keeps the creation time");
            Check.True(Math.Abs((drains[0].LastUpdateUtc - now.AddSeconds(5)).TotalSeconds) < 1, "a renewal moves the last update time");
            Check.Equal(3, (await a.Leases.ListAsync(String.Empty).ConfigureAwait(false)).Count, "an empty prefix lists every lease");
            Check.Equal(0, (await a.Leases.ListAsync("nothing:").ConfigureAwait(false)).Count, "no match");
            Lease? read = await a.Leases.ReadAsync("instance:abc").ConfigureAwait(false);
            Check.True(read != null && Math.Abs((read.CreatedUtc - now).TotalSeconds) < 1, "read carries the creation time");
            await Check.ThrowsAsync<ArgumentException>(() => a.Leases.ListAsync("node_drain"), "an underscore is a pattern character").ConfigureAwait(false);
            await Check.ThrowsAsync<ArgumentException>(() => a.Leases.ListAsync("50%"), "a percent sign is a pattern character").ConfigureAwait(false);
        }

        private static async Task TakeoverAsync(WardenAuthFixture f)
        {
            DatabaseDriverBase a = f.Identity.Database;
            DatabaseDriverBase b = await f.ReplicaAsync().ConfigureAwait(false);
            DateTime now = f.Now;
            Check.True(await a.Leases.TryAcquireAsync("job", "a", now, now.AddSeconds(30)).ConfigureAwait(false), "a takes it");
            Check.True(await b.Leases.TryAcquireAsync("job", "b", now.AddSeconds(31), now.AddSeconds(61)).ConfigureAwait(false), "b takes it after expiry");
            Check.False(await a.Leases.TryAcquireAsync("job", "a", now.AddSeconds(32), now.AddSeconds(62)).ConfigureAwait(false), "a lost it");
            await a.Leases.ReleaseAsync("job", "a").ConfigureAwait(false);
            Check.Equal("b", (await a.Leases.ReadAsync("job").ConfigureAwait(false))?.Holder, "releasing a lease held by another does nothing");
            await b.Leases.ReleaseAsync("job", "b").ConfigureAwait(false);
            Check.True(await a.Leases.TryAcquireAsync("job", "a", now.AddSeconds(33), now.AddSeconds(63)).ConfigureAwait(false), "a takes a released lease at once");
        }

        private static async Task RaceAsync(WardenAuthFixture f)
        {
            DatabaseDriverBase a = f.Identity.Database;
            DatabaseDriverBase b = await f.ReplicaAsync().ConfigureAwait(false);
            DateTime now = f.Now;
            for (int round = 0; round < 2; round++)
            {
                DateTime at = now.AddSeconds(round * 100);
                List<Task<bool>> attempts = new List<Task<bool>>();
                for (int i = 0; i < 8; i++)
                {
                    DatabaseDriverBase driver = i % 2 == 0 ? a : b;
                    string holder = "r" + round + "-" + i;
                    attempts.Add(Task.Run(() => driver.Leases.TryAcquireAsync("race", holder, at, at.AddSeconds(30))));
                }

                bool[] results = await Task.WhenAll(attempts).ConfigureAwait(false);
                int winners = 0;
                foreach (bool r in results) if (r) winners++;
                Check.Equal(1, winners, (round == 0 ? "free" : "expired") + " lease has exactly one winner");
                Lease? lease = await a.Leases.ReadAsync("race").ConfigureAwait(false);
                Check.True(lease != null && lease.Holder.StartsWith("r" + round + "-", StringComparison.Ordinal), "the winner holds it");
            }
        }

        private static async Task KeeperAsync(WardenAuthFixture f)
        {
            DateTime now = f.Now;
            LeaseKeeper a = new LeaseKeeper(f.Identity.Database, "keeper-a", TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10), () => now);
            LeaseKeeper b = new LeaseKeeper(await f.ReplicaAsync().ConfigureAwait(false), "keeper-b", TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10), () => now);
            a.Track("maintenance");
            b.Track("maintenance");
            Check.False(a.IsHeld("maintenance"), "nothing held before a tick");
            await a.TickAsync().ConfigureAwait(false);
            await b.TickAsync().ConfigureAwait(false);
            Check.True(a.IsHeld("maintenance") && !b.IsHeld("maintenance"), "one keeper holds it");

            now = now.AddSeconds(10);
            await a.TickAsync().ConfigureAwait(false);
            await b.TickAsync().ConfigureAwait(false);
            Check.True(a.IsHeld("maintenance") && !b.IsHeld("maintenance"), "renewed on schedule");

            now = now.AddSeconds(31);
            Check.False(a.IsHeld("maintenance"), "a stalled holder stops believing it holds the lease at its expiry");
            await b.TickAsync().ConfigureAwait(false);
            Check.True(b.IsHeld("maintenance"), "the other keeper takes over");
            await a.TickAsync().ConfigureAwait(false);
            Check.False(a.IsHeld("maintenance"), "the stalled keeper does not take it back");

            await b.ReleaseAllAsync().ConfigureAwait(false);
            Check.False(b.IsHeld("maintenance"), "released");
            await a.TickAsync().ConfigureAwait(false);
            Check.True(a.IsHeld("maintenance"), "taken after release without waiting for expiry");
        }
    }
}
