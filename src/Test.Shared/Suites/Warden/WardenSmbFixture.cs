namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.Settings;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// A Warden with its SMB data plane on (FP10) in front of one in-process node, and helpers to turn SMB on for a tenant
    /// through the management API, connect, and read what was audited.
    /// </summary>
    public sealed class WardenSmbFixture : IAsyncDisposable
    {
        /// <summary>
        /// The harness.
        /// </summary>
        public WardenHarness Harness { get; }

        /// <summary>
        /// SMB port.
        /// </summary>
        public int Port { get; }

        private static readonly TimeSpan _Timeout = TimeSpan.FromSeconds(30);
        private string? _AdminToken = null;

        private WardenSmbFixture(WardenHarness harness)
        {
            Harness = harness;
            Port = harness.Server.Smb!.Port;
        }

        /// <summary>
        /// Start Warden with SMB on.
        /// </summary>
        /// <param name="configure">Further settings, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="harnessOptions">Last change to the harness, such as its nodes, or null.</param>
        /// <returns>The fixture.</returns>
        public static async Task<WardenSmbFixture> StartAsync(Action<WardenSettings>? configure, CancellationToken token, Action<WardenHarnessOptions>? harnessOptions = null)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.S3 = false;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            options.Configure = s =>
            {
                s.DataPlane.Smb.Enabled = true;
                s.DataPlane.Smb.Hostname = "127.0.0.1";
                s.DataPlane.Smb.Port = WardenTestPorts.Free();
                configure?.Invoke(s);
            };
            harnessOptions?.Invoke(options);
            WardenHarness harness = await WardenHarness.StartAsync(options, token).ConfigureAwait(false);
            try
            {
                Check.True(await TestWait.UntilAsync(() => harness.Server.Smb != null, token, _Timeout).ConfigureAwait(false), "Warden's SMB listener started");
                return new WardenSmbFixture(harness);
            }
            catch
            {
                await harness.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>
        /// Call the management API as the system administrator.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="path">Path.</param>
        /// <param name="json">Body, or null.</param>
        /// <param name="status">Expected status.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reply.</returns>
        public async Task<WardenRestReply> ManageAsync(HttpMethod method, string path, string? json, int status, CancellationToken token)
        {
            _AdminToken ??= await Harness.AdminTokenAsync(token).ConfigureAwait(false);
            WardenRestReply reply = await Harness.HttpAsync(method, Harness.ManagementUrl + path, WardenHarness.Bearer(_AdminToken, null), json != null ? new StringContent(json, Encoding.UTF8, "application/json") : null, token).ConfigureAwait(false);
            Check.Equal(status, reply.Status, method + " " + path + ": " + reply);
            return reply;
        }

        /// <summary>
        /// Set a tenant's SMB settings.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="enabled">Whether SMB is offered.</param>
        /// <param name="accessKey">Accept access keys.</param>
        /// <param name="password">Accept SMB passwords.</param>
        /// <param name="encryption">Encryption policy.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public Task SmbAsync(string tenantId, bool enabled, bool accessKey, bool password, SmbEncryptionEnum encryption, CancellationToken token)
        {
            string body = "{\"smb\":{\"enabled\":" + (enabled ? "true" : "false") + ",\"accessKey\":" + (accessKey ? "true" : "false") + ",\"password\":" + (password ? "true" : "false") + ",\"encryption\":\"" + encryption + "\"}}";
            return ManageAsync(HttpMethod.Put, "/v1.0/tenants/" + tenantId + "/file-protocols", body, 200, token);
        }

        /// <summary>
        /// Create a container.
        /// </summary>
        /// <param name="who">Credential.</param>
        /// <param name="name">Name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container's ID.</returns>
        public async Task<string> ContainerAsync(CredentialSecret who, string name, CancellationToken token)
        {
            WardenRestReply reply = await Harness.RestAsync(HttpMethod.Put, "/v1.0/containers", WardenHarness.Headers(who), "{\"Name\":\"" + name + "\"}", token).ConfigureAwait(false);
            Check.Equal(201, reply.Status, "create " + name + ": " + reply);
            return (await Harness.Server.Namespace!.ResolveAsync(who.Credential.TenantId, name, token).ConfigureAwait(false))!.Id;
        }

        /// <summary>
        /// Write an object over REST.
        /// </summary>
        /// <param name="who">Credential.</param>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="text">Content.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task PutAsync(CredentialSecret who, string container, string key, string text, CancellationToken token)
        {
            WardenRestReply reply = await Harness.HttpAsync(HttpMethod.Put, Harness.RestUrl + "/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key), WardenHarness.Headers(who), new StringContent(text, Encoding.UTF8, "text/plain"), token).ConfigureAwait(false);
            Check.True(reply.Status == 200 || reply.Status == 201, "write " + container + "/" + key + ": " + reply);
        }

        /// <summary>
        /// Read an object over REST.
        /// </summary>
        /// <param name="who">Credential.</param>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reply.</returns>
        public Task<WardenRestReply> GetAsync(CredentialSecret who, string container, string key, CancellationToken token)
        {
            return Harness.HttpAsync(HttpMethod.Get, Harness.RestUrl + "/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key), WardenHarness.Headers(who), null, token);
        }

        /// <summary>
        /// Connect with an access key.
        /// </summary>
        /// <param name="who">Credential.</param>
        /// <param name="share">Share.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="dialect">Highest dialect offered.</param>
        /// <param name="encryption">Whether encryption is offered.</param>
        /// <returns>The client.</returns>
        public Task<SmbTestClient> ConnectAsync(CredentialSecret who, string share, CancellationToken token, SmbDialect dialect = SmbDialect.Smb311, bool encryption = true)
        {
            return SmbTestClient.ConnectAsync(Port, share, who.Credential.AccessKey, who.SecretKey, token, dialect, encryption);
        }

        /// <summary>
        /// Audit records of a tenant and type.
        /// </summary>
        /// <param name="tenantId">Tenant, or null for every tenant.</param>
        /// <param name="type">Type.</param>
        /// <param name="contains">Text the description contains.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The first record found within ten seconds, or null.</returns>
        public async Task<AuditRecord?> AuditedAsync(string? tenantId, AuditEventTypeEnum type, string contains, CancellationToken token)
        {
            AuditRecord? found = null;
            await TestWait.UntilAsync(async () =>
            {
                EnumerationResult<AuditRecord> page = await Harness.Server.Database!.AuditRecords.EnumerateAsync(new AuditFilter { TenantId = tenantId, EventTypes = new List<AuditEventTypeEnum> { type } }, new EnumerationQuery { MaxResults = 1000 }, token).ConfigureAwait(false);
                foreach (AuditRecord record in page.Objects)
                {
                    if (record.Protocol == ProtocolEnum.Smb && (record.DenialReason + " " + record.StatusDescription + " " + record.Details).Contains(contains, StringComparison.OrdinalIgnoreCase)) found = record;
                }

                return found != null;
            }, token, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            return found;
        }

        /// <summary>
        /// Expect a call to fail with an NT status.
        /// </summary>
        /// <param name="action">Call.</param>
        /// <param name="expected">Status.</param>
        /// <param name="what">What was attempted.</param>
        /// <returns>A task.</returns>
        public static async Task RefusedAsync(Func<Task> action, NtStatus expected, string what)
        {
            ArgumentNullException.ThrowIfNull(action);
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (OpenCifsStatusException ex)
            {
                Check.Equal(expected, ex.Status, what);
                return;
            }
            catch (OpenCifsClientException ex)
            {
                Check.True(ex.ToString().Contains(expected.ToString(), StringComparison.OrdinalIgnoreCase), what + ": expected " + expected + ", got " + ex.GetType().Name + ": " + ex.Message);
                return;
            }

            throw new InvalidOperationException(what + ": expected " + expected + ", but it succeeded.");
        }

        /// <summary>
        /// Wait for a call to start failing with an NT status, as after a change that reaches Warden's caches.
        /// </summary>
        /// <param name="action">Call.</param>
        /// <param name="expected">Status.</param>
        /// <param name="what">What is waited for.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public static async Task BecomesRefusedAsync(Func<Task> action, NtStatus expected, string what, CancellationToken token)
        {
            // Less than the 30 seconds after which a session is checked anyway: the change itself must reach it.
            string last = "it succeeded";
            bool refused = await TestWait.UntilAsync(async () =>
            {
                try
                {
                    await action().ConfigureAwait(false);
                    last = "it succeeded";
                    return false;
                }
                catch (OpenCifsStatusException ex)
                {
                    last = ex.Status.ToString();
                    return ex.Status == expected;
                }
                catch (OpenCifsClientException ex)
                {
                    last = ex.Message;
                    return ex.ToString().Contains(expected.ToString(), StringComparison.OrdinalIgnoreCase);
                }
            }, token, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            Check.True(refused, what + ": " + last);
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            return Harness.DisposeAsync();
        }
    }
}
