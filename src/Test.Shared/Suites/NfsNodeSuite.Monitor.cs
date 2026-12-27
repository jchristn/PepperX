namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Client;
    using OpenNFS.Server.State;
    using PepperX.Core.Settings;
    using Test.Shared.FileProtocols;

    /// <summary>
    /// NFSv3 status monitoring of <see cref="NfsNodeSuite"/>: clients told of a failure, and clients that say they restarted.
    /// </summary>
    public static partial class NfsNodeSuite
    {
        #region Private-Methods

        // The survivor tells the dead node's client, once, by the address it used and the configured names, and only when it can reclaim.
        private static async Task NotifyClientsAsync(NfsNode n, CancellationToken ct)
        {
            const string virtualAddress = "192.0.2.10";
            await using (FakeStatusMonitor client = new FakeStatusMonitor())
            await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(settings =>
            {
                EnableNfs(settings);
                settings.Nfs.ServerHostnames = new List<string> { virtualAddress };
            }, ct))
            {
                foreach (PepperX.Core.Nfs.NfsClientNotifier notifier in new[] { cluster.NodeA.FileState!.Notifier, cluster.NodeB.FileState!.Notifier })
                    notifier.Settings = new NfsStatusNotifierSettings { StatusMonitorPort = client.Port, FirstRetryDelay = TimeSpan.FromMilliseconds(200) };
                NfsCluster c = await NfsCluster.CreateAsync(cluster, ct);
                byte[] handle;
                await using (NfsTestMount a = await NfsTestMount.MountAsync(_Loopback, cluster.SettingsA.Nfs.Port, cluster.SettingsA.Nfs.MountPort, "/" + c.ExportName, 0, 0, ct))
                {
                    NfsTestResult made = await a.CreateFileAsync("notify.bin", ct);
                    Ok(made, "create");
                    handle = made.Handle!;
                }
                await using (NfsLockClient lockA = await NfsLockClient.ConnectAsync(_Loopback, cluster.SettingsA.Nfs.LockManagerPort, ct))
                    Check.Equal(OpenNfsNlmV4Status.Granted, await lockA.LockAsync(handle, "survivor", 7, 0, 10, true, false, ct), "lock through A");
                Check.Equal(0, client.Received.Count, "nobody is told while node A lives");

                // The client's status monitor does not answer at first, as when it is still busy.
                client.Answers = false;
                await NfsCluster.ExecAsync(cluster, "UPDATE fs_state_instances SET expires_utc = now() - interval '1 second' WHERE instance_id = 'node-a';", ct);
                await cluster.NodeA.StopAsync();
                await cluster.NodeB.FileState!.RunMaintenanceAsync(ct);
                await cluster.NodeB.FileState!.Notifier.RunAsync(ct);
                NfsGracePeriod grace = await cluster.NodeB.FileState!.Nfs.GetGracePeriodAsync(ct) ?? throw new Exception("a grace period runs");
                Check.True(await TestWait.UntilAsync(() => Task.FromResult(client.Received.Count >= 1), ct, TimeSpan.FromSeconds(60)), "node B tells the client");
                DateTimeOffset half = grace.StartsUtc + ((grace.EndsUtc - grace.StartsUtc) / 2);
                Check.True(DateTimeOffset.UtcNow >= half.AddSeconds(-1) && DateTimeOffset.UtcNow < grace.EndsUtc, "when half of the grace period is over, because the address may lead to node A until then");
                client.Answers = true;
                Check.True(await TestWait.UntilAsync(() => Task.FromResult(cluster.NodeB.FileState!.Notifier.Sending == 0), ct, TimeSpan.FromSeconds(60)), "and tries again until it answers");
                IReadOnlyList<KeyValuePair<string, int>> told = client.Received;
                Check.Equal(_Loopback + "," + virtualAddress, String.Join(",", told.Select(t => t.Key).Distinct()), "by the address the client used, and the configured one");
                Check.True(told.Select(t => t.Value).Distinct().Count() == 1 && told[0].Value % 2 == 1, "with one odd state number, as a running server has");

                await using (NfsLockClient lockB = await NfsLockClient.ConnectAsync(_Loopback, cluster.SettingsB.Nfs.LockManagerPort, ct))
                    Check.Equal(OpenNfsNlmV4Status.Granted, await lockB.LockAsync(handle, "survivor", 7, 0, 10, true, true, ct), "the client takes its lock back through B");
                Check.Equal(0, await cluster.NodeB.FileState!.Notifier.RunAsync(ct), "nothing is left to send");
                Check.Equal(told.Count, client.Received.Count, "and the client is not told again");
            }
        }

        // A Linux client says over UDP that it restarted. Its locks go only when the setting is on.
        private static async Task NsmUdpAsync(NfsNode shared, CancellationToken ct)
        {
            foreach (bool udp in new bool[] { false, true })
            {
                int nsm = FreePort();
                await using (NfsNode n = await NfsNode.StartAsync(settings =>
                {
                    EnableNfs(settings);
                    settings.Nfs.NsmPort = nsm;
                    settings.Nfs.EnableNsmUdp = udp;
                }, ct))
                {
                    byte[] handle;
                    await using (NfsTestMount m = await n.MountAsync(0, 0, ct))
                    {
                        NfsTestResult made = await m.CreateFileAsync("restart.bin", ct);
                        Ok(made, "create");
                        handle = made.Handle!;
                    }
                    await using (NfsLockClient locks = await NfsLockClient.ConnectAsync(_Loopback, n.LockPort, ct))
                    {
                        Check.Equal(OpenNfsNlmV4Status.Granted, await locks.LockAsync(handle, "restarter", 7, 0, 10, true, false, 1, ct), "lock");
                        Check.Equal(udp, await FakeStatusMonitor.NotifyAsync(nsm, "restarter", 3, ct), "SM_NOTIFY over UDP is answered only with the setting on");
                        OpenNfsNlmV4Status expected = udp ? OpenNfsNlmV4Status.Granted : OpenNfsNlmV4Status.Denied;
                        Check.Equal(expected, await locks.LockAsync(handle, "other", 9, 0, 10, true, false, ct), udp ? "the restarted client's lock is gone" : "the lock stays");
                    }
                }
            }
        }

        private static Task NsmSettingsAsync(NfsNode n, CancellationToken ct)
        {
            NfsSettings settings = new NfsSettings { Enabled = true };
            Check.False(settings.EnableNsmUdp, "NSM over UDP is off by default");
            Check.Equal(0, settings.NsmPort, "the NSM port is any free one by default");
            settings.NsmPort = settings.LockManagerPort;
            Check.False(settings.Validate(out string? error) || error == null || !error.Contains("NsmPort", StringComparison.Ordinal), "the port of another NFS service is refused");
            settings.NsmPort = 32804;
            Check.True(settings.Validate(out error), "a port of its own is taken: " + error);
            Check.True(settings.ListenerPorts().Any(p => p.Value == 32804), "and counts among the listeners");
            settings.ServerHostnames = new List<string> { "files.example.com", "192.0.2.10", "2001:db8::1" };
            Check.True(settings.Validate(out error), "names and addresses are taken: " + error);
            settings.ServerHostnames = new List<string> { "not a host" };
            Check.False(settings.Validate(out error), "anything else is not");
            return Task.CompletedTask;
        }

        #endregion
    }
}
