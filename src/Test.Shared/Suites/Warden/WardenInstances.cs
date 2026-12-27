namespace Test.Shared.Suites.Warden
{
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.FileState;

    /// <summary>
    /// The registrations of Wardens at the nodes behind them.
    /// </summary>
    internal static class WardenInstances
    {
        /// <summary>
        /// End the lease of every Warden registration, as when a Warden stood still for too long: in the cluster's database, or in the
        /// memory of the one Memory-mode node.
        /// </summary>
        /// <param name="harness">Harness.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Registrations ended.</returns>
        internal static async Task<int> EndLeasesAsync(WardenHarness harness, CancellationToken token)
        {
            if (harness.ClusterDatabase != null)
            {
                await using (NpgsqlDataSource db = NpgsqlDataSource.Create(TestEnvironment.SettingsFor(harness.ClusterDatabase).BuildConnectionString()))
                await using (NpgsqlCommand end = db.CreateCommand("UPDATE fs_state_instances SET expires_utc = now() - interval '1 second' WHERE instance_id LIKE 'warden-%';"))
                {
                    return await end.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }

            return await ((MemoryFileStateOwnerStore)harness.Nodes[0].Server.FileState!.Owners!).EndLeasesAsync(token).ConfigureAwait(false);
        }
    }
}
