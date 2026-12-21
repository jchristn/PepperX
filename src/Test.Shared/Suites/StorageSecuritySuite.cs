namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage.Distributed;
    using PepperX.Core.Storage.Format;
    using PepperX.StorageNode.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// The connection between controllers and storage nodes (archive/STORAGE_BACKEND_PLAN.md, ST19): TLS, and changing the cluster key while
    /// the cluster works. Single requests with bad signatures are in the StorageNode suite.
    /// </summary>
    public static class StorageSecuritySuite
    {
        private const string _Suite = "StorageSecurity";
        private const string _NewKey = "fedcba9876543210fedcba9876543210";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestSuiteDescriptor(_Suite, "Security between controllers and storage nodes (ST19)", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(_Suite, "Tls", "Shards travel over TLS, and a certificate that is not trusted is refused", TlsAsync, skipReason: skip),
                new TestCaseDescriptor(_Suite, "Rotation", "The cluster key changes one process at a time, with writes and reads all the way", RotationAsync, skipReason: skip)
            });
        }

        private static async Task TlsAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 1, ct, new ProtectionPolicy { Copies = 1, MinWriteShards = 1 }).ConfigureAwait(false))
            {
                StorageNodeHarness node = cluster.Nodes[0];
                string pfx = Path.Combine(node.Root, "node.pfx");
                string trusted = Path.Combine(node.Root, "ca.pem");
                string other = Path.Combine(node.Root, "other.pem");
                CreateCertificates(pfx, trusted, IPAddress.Loopback);
                CreateCertificates(Path.Combine(node.Root, "other.pfx"), other, IPAddress.Loopback);
                string wrongNamePfx = Path.Combine(node.Root, "wrong-name.pfx");
                string wrongName = Path.Combine(node.Root, "wrong-name.pem");
                CreateCertificates(wrongNamePfx, wrongName, IPAddress.Parse("192.0.2.1"));

                await RestartWithAsync(node, pfx, ct).ConfigureAwait(false);
                byte[] body = RandomNumberGenerator.GetBytes(300000);
                await using (DistributedExtentStorageDriver driver = Controller(cluster, "node2", StorageNodeHarness.ClusterKey, trusted))
                {
                    await driver.InitializeAsync(ct).ConfigureAwait(false);
                    Check.Equal(1, driver.Cluster.Topology.Writable.Count, "the storage node answers over TLS");
                    string location = await WriteAsync(driver, body, ct).ConfigureAwait(false);
                    Check.True((await StorageTestHelper.ReadAllAsync(driver, location, true, ct).ConfigureAwait(false)).SequenceEqual(body), "bytes");
                }
                await RefusedAsync(cluster, "node3", other, "signed by someone else", ct).ConfigureAwait(false);
                await RefusedAsync(cluster, "node4", null, "not in the system store", ct).ConfigureAwait(false);

                await RestartWithAsync(node, wrongNamePfx, ct).ConfigureAwait(false);
                await RefusedAsync(cluster, "node5", wrongName, "for another address", ct).ConfigureAwait(false);
            }
        }

        private static async Task RotationAsync(CancellationToken ct)
        {
            using (TelemetryCapture capture = new TelemetryCapture())
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 3, ct, new ProtectionPolicy { Copies = 3, MinWriteShards = 2 }).ConfigureAwait(false))
            await using (DistributedExtentStorageDriver old = Controller(cluster, "node2", StorageNodeHarness.ClusterKey, null))
            {
                await old.InitializeAsync(ct).ConfigureAwait(false);
                byte[] body = RandomNumberGenerator.GetBytes(50000);
                List<string> locations = new List<string> { await WriteAsync(old, body, ct).ConfigureAwait(false) };

                foreach (StorageNodeHarness node in cluster.Nodes)
                {
                    await RestartAsync(node, _NewKey, StorageNodeHarness.ClusterKey, ct).ConfigureAwait(false);
                    await old.Cluster.ProbeAsync(ct).ConfigureAwait(false);
                    locations.Add(await WriteAsync(old, body, ct).ConfigureAwait(false));
                }
                Check.True(old.Cluster.Topology.StorageNodes.Values.All(node => node.Row.Record.ClusterKeyMatch == ClusterKeyMatchEnum.Previous), "this controller still signs with the old key, and it shows");

                await using (DistributedExtentStorageDriver renewed = Controller(cluster, "node3", _NewKey, null))
                {
                    await renewed.InitializeAsync(ct).ConfigureAwait(false);
                    foreach (string location in locations) Check.True((await StorageTestHelper.ReadAllAsync(renewed, location, true, ct).ConfigureAwait(false)).SequenceEqual(body), "read with the new key");
                    locations.Add(await WriteAsync(old, body, ct).ConfigureAwait(false));
                    locations.Add(await WriteAsync(renewed, body, ct).ConfigureAwait(false));

                    foreach (StorageNodeHarness node in cluster.Nodes)
                    {
                        await RestartAsync(node, _NewKey, null, ct).ConfigureAwait(false);
                        await renewed.Cluster.ProbeAsync(ct).ConfigureAwait(false);
                        locations.Add(await WriteAsync(renewed, body, ct).ConfigureAwait(false));
                    }
                    Check.True(renewed.Cluster.Topology.StorageNodes.Values.All(node => node.Row.Record.ClusterKeyMatch == ClusterKeyMatchEnum.Current), "the new key is the only one");
                    foreach (string location in locations) Check.True((await StorageTestHelper.ReadAllAsync(renewed, location, true, ct).ConfigureAwait(false)).SequenceEqual(body), "read after the rotation");
                }

                double refused = capture.Sum("pepperx.storage_node.signatures.refused");
                bool isWritten = true;
                try
                {
                    await WriteAsync(old, body, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    isWritten = ex is OperationCanceledException;
                }
                Check.False(isWritten, "the old key opens nothing");
                Check.True(capture.Sum("pepperx.storage_node.signatures.refused") > refused, "refused signatures are counted");
            }
        }

        private static DistributedExtentStorageDriver Controller(StorageClusterHarness cluster, string id, string key, string? caCertificateFile)
        {
            DistributedStorageSettings settings = new DistributedStorageSettings { ClusterKey = key, CaCertificateFile = caCertificateFile, RunBackgroundJobs = false, StorageNodeHealthIntervalSeconds = 60 };
            settings.Seeds = cluster.Nodes.Select(node => (node.Settings.Rest.Ssl ? "https://127.0.0.1:" : "http://127.0.0.1:") + node.Settings.Rest.Port).ToList();
            return new DistributedExtentStorageDriver(new StorageCluster(cluster.Db, settings, id), cluster.Db.Shards!);
        }

        private static async Task<string> WriteAsync(DistributedExtentStorageDriver driver, byte[] body, CancellationToken ct)
        {
            ExtentHeader header = new ExtentHeader { ExtentId = IdGenerator.GenerateExtentId(), ContainerId = StorageClusterHarness.ContainerId, ContainerName = "test", Key = "key" };
            using (MemoryStream payload = new MemoryStream(body, false))
            {
                return (await driver.WriteAsync(header, payload, ct).ConfigureAwait(false)).Location;
            }
        }

        private static async Task RefusedAsync(StorageClusterHarness cluster, string id, string? ca, string what, CancellationToken ct)
        {
            await using (DistributedExtentStorageDriver driver = Controller(cluster, id, StorageNodeHarness.ClusterKey, ca))
            {
                await driver.Cluster.StartAsync(ct).ConfigureAwait(false);
                await driver.Cluster.ProbeAsync(ct).ConfigureAwait(false);
                long answers = (long)(await DurableTestHelper.ScalarAsync(cluster.Db, "SELECT COUNT(*) FROM storage_node_observations WHERE controller_id = @p0 AND last_success_utc IS NOT NULL;", ct, id).ConfigureAwait(false))!;
                Check.Equal(0L, answers, "a certificate " + what);
            }
        }

        private static Task RestartAsync(StorageNodeHarness node, string key, string? previous, CancellationToken ct)
        {
            node.Stop();
            node.Settings.Auth.ClusterKey = key;
            node.Settings.Auth.PreviousClusterKey = previous;
            return node.StartAsync(ct);
        }

        private static Task RestartWithAsync(StorageNodeHarness node, string pfx, CancellationToken ct)
        {
            node.Stop();
            node.Settings.Rest.Port = StorageNodeHarness.FreePort();
            node.Settings.Rest.Ssl = true;
            node.Settings.Rest.PfxCertificateFile = pfx;
            node.Settings.Rest.PfxCertificatePassword = "test";
            return node.StartAsync(ct);
        }

        private static void CreateCertificates(string pfx, string caFile, IPAddress address)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            using (RSA caKey = RSA.Create(2048))
            using (RSA key = RSA.Create(2048))
            {
                CertificateRequest authority = new CertificateRequest("CN=PepperX test " + Guid.NewGuid().ToString("N"), caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                authority.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
                authority.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(authority.PublicKey, false));
                using (X509Certificate2 ca = authority.CreateSelfSigned(now.AddDays(-1), now.AddDays(2)))
                {
                    File.WriteAllText(caFile, ca.ExportCertificatePem());
                    CertificateRequest request = new CertificateRequest("CN=storage", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                    SubjectAlternativeNameBuilder names = new SubjectAlternativeNameBuilder();
                    names.AddIpAddress(address);
                    request.CertificateExtensions.Add(names.Build());
                    request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
                    using (X509Certificate2 signed = request.Create(ca, now.AddHours(-1), now.AddDays(1), RandomNumberGenerator.GetBytes(8)))
                    using (X509Certificate2 withKey = signed.CopyWithPrivateKey(key))
                    {
                        File.WriteAllBytes(pfx, withKey.Export(X509ContentType.Pfx, "test"));
                    }
                }
            }
        }
    }
}
