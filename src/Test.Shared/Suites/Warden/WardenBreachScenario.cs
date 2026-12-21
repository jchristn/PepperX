namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// W21.3: the cast of the tenant breach suite on a <see cref="WardenHarness"/>. Tenant B owns the container
    /// <c>secret</c> holding <see cref="SecretText"/>; tenant A owns <c>open</c> and <c>closed</c>. Tenant A's attackers:
    /// a tenant administrator (<see cref="AdminA"/>), a viewer, an editor scoped to <c>open</c>, and a credential granted
    /// TenantAdmin whose owner is only a viewer (<see cref="Overreach"/>). <see cref="AttemptAsync"/> runs one attempt,
    /// which must fail, and then requires a new failure event for the attacker in the audit store.
    /// </summary>
    public sealed class WardenBreachScenario
    {
        /// <summary>
        /// The text in tenant B's <c>secret/plans</c>. No reply to tenant A may ever contain it.
        /// </summary>
        public const string SecretText = "tenant b secret plans";

        /// <summary>
        /// A backup ID no node has; tenant A tries it as if it were tenant B's.
        /// </summary>
        public const string ForeignBackupId = "bkp_tenantb_0000000000000000";

        /// <summary>
        /// A snapshot ID tenant A tries as if it were tenant B's (snapshots by ID are checked against their container).
        /// </summary>
        public const string ForeignSnapshotId = "snp_tenantb_0000000000000000";

        /// <summary>
        /// The harness.
        /// </summary>
        public WardenHarness Harness { get; }

        /// <summary>
        /// Tenant A (the attacker's).
        /// </summary>
        public Tenant A { get; private set; } = null!;

        /// <summary>
        /// Tenant B (the target).
        /// </summary>
        public Tenant B { get; private set; } = null!;

        /// <summary>
        /// Tenant B's <c>secret</c> container.
        /// </summary>
        public FrontendContainer Secret { get; private set; } = null!;

        /// <summary>
        /// Tenant A's <c>open</c> container.
        /// </summary>
        public FrontendContainer Open { get; private set; } = null!;

        /// <summary>
        /// Tenant A's <c>closed</c> container.
        /// </summary>
        public FrontendContainer Closed { get; private set; } = null!;

        /// <summary>
        /// Tenant A's administrator.
        /// </summary>
        public CredentialSecret AdminA { get; private set; } = null!;

        /// <summary>
        /// Tenant B's administrator.
        /// </summary>
        public CredentialSecret AdminB { get; private set; } = null!;

        /// <summary>
        /// Tenant B's administrator's user ID.
        /// </summary>
        public string AdminBUserId { get; private set; } = String.Empty;

        /// <summary>
        /// A viewer in tenant A.
        /// </summary>
        public CredentialSecret ViewerA { get; private set; } = null!;

        /// <summary>
        /// An editor in tenant A scoped to <c>open</c>.
        /// </summary>
        public CredentialSecret EditorA { get; private set; } = null!;

        /// <summary>
        /// A credential in tenant A granted TenantAdmin whose owner is only a viewer.
        /// </summary>
        public CredentialSecret Overreach { get; private set; } = null!;

        /// <summary>
        /// A session token of tenant B's administrator.
        /// </summary>
        public string TokenB { get; private set; } = String.Empty;

        /// <summary>
        /// Every attempt made, in order.
        /// </summary>
        public List<string> Attempts { get; } = new List<string>();

        private WardenBreachScenario(WardenHarness harness)
        {
            Harness = harness;
        }

        /// <summary>
        /// Create the tenants, containers, data, and principals through Warden's REST data plane and identity services.
        /// </summary>
        /// <param name="harness">Harness with the REST surface on.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The scenario.</returns>
        public static async Task<WardenBreachScenario> CreateAsync(WardenHarness harness, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(harness);
            WardenBreachScenario s = new WardenBreachScenario(harness);
            s.A = await harness.TenantAsync("breach-a", token).ConfigureAwait(false);
            s.B = await harness.TenantAsync("breach-b", token).ConfigureAwait(false);
            s.AdminA = await harness.CredentialAsync(s.A.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, token).ConfigureAwait(false);
            User adminBUser = await harness.UserAsync(s.B.Id, "admin@b.example", BuiltInRoles.TenantAdmin, null, token).ConfigureAwait(false);
            s.AdminBUserId = adminBUser.Id;
            s.AdminB = await harness.GrantAsync(s.B.Id, adminBUser.Id, BuiltInRoles.TenantAdmin, null, token).ConfigureAwait(false);
            s.ViewerA = await harness.CredentialAsync(s.A.Id, "viewer@a.example", BuiltInRoles.Viewer, null, token).ConfigureAwait(false);
            User owner = await harness.UserAsync(s.A.Id, "owner@a.example", BuiltInRoles.Viewer, null, token).ConfigureAwait(false);
            s.Overreach = await harness.GrantAsync(s.A.Id, owner.Id, BuiltInRoles.TenantAdmin, null, token).ConfigureAwait(false);

            await s.CreateContainerAsync(s.AdminB, "secret", token).ConfigureAwait(false);
            await s.CreateContainerAsync(s.AdminA, "open", token).ConfigureAwait(false);
            await s.CreateContainerAsync(s.AdminA, "closed", token).ConfigureAwait(false);
            await s.WriteAsync(s.AdminB, "secret", "plans", SecretText, token).ConfigureAwait(false);
            await s.WriteAsync(s.AdminA, "open", "k", "open value", token).ConfigureAwait(false);
            await s.WriteAsync(s.AdminA, "closed", "k", "closed value", token).ConfigureAwait(false);
            s.Secret = (await harness.Server.Namespace!.ResolveAsync(s.B.Id, "secret", token).ConfigureAwait(false))!;
            s.Open = (await harness.Server.Namespace!.ResolveAsync(s.A.Id, "open", token).ConfigureAwait(false))!;
            s.Closed = (await harness.Server.Namespace!.ResolveAsync(s.A.Id, "closed", token).ConfigureAwait(false))!;
            s.EditorA = await harness.CredentialAsync(s.A.Id, "editor@a.example", BuiltInRoles.Editor, s.Open.Id, token).ConfigureAwait(false);
            s.TokenB = await harness.TokenAsync(s.AdminB, token).ConfigureAwait(false);
            return s;
        }

        /// <summary>
        /// The names tenant A tries for tenant B's container: its frontend name, its backend name, and its ID.
        /// </summary>
        /// <returns>The names.</returns>
        public List<string> ForeignNames()
        {
            return new List<string> { Secret.Name, Secret.BackendName, Secret.Id };
        }

        /// <summary>
        /// Run one attempt: it must fail (the delegate asserts that), and the audit store must gain a failure event for
        /// the attacker. Waits for background audit writes to settle before returning, so the next attempt's count
        /// starts clean.
        /// </summary>
        /// <param name="attacker">The credential making the attempt (the audit principal).</param>
        /// <param name="what">What is attempted.</param>
        /// <param name="attempt">The attempt; throws when it was not refused.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task AttemptAsync(CredentialSecret attacker, string what, Func<Task> attempt, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(attacker);
            await RunAsync(attacker.Credential.Id, what, attempt, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Run one attempt that fails authentication, so no principal is established (a wrong secret for a real access
        /// key): it must fail, and the audit store must gain a failure event (counted across all principals).
        /// </summary>
        /// <param name="what">What is attempted.</param>
        /// <param name="attempt">The attempt; throws when it was not refused.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public Task AttemptUnauthenticatedAsync(string what, Func<Task> attempt, CancellationToken token)
        {
            return RunAsync(null, what, attempt, token);
        }

        private async Task RunAsync(string? principal, string what, Func<Task> attempt, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(what);
            ArgumentNullException.ThrowIfNull(attempt);
            long before = await Harness.FailuresAsync(principal, token).ConfigureAwait(false);
            await attempt().ConfigureAwait(false);
            long now = await Harness.ExpectAuditedAsync(principal, before, what, token).ConfigureAwait(false);
            while (true)
            {
                await Task.Delay(60, token).ConfigureAwait(false);
                long again = await Harness.FailuresAsync(principal, token).ConfigureAwait(false);
                if (again == now) break;
                now = again;
            }

            Attempts.Add(what);
        }

        /// <summary>
        /// Fail when a reply carries tenant B's data or any backend (<c>wx-</c>) name.
        /// </summary>
        /// <param name="text">Reply text.</param>
        /// <param name="what">What was attempted.</param>
        public static void NoLeak(string text, string what)
        {
            string shown = text.Length > 600 ? text.Substring(0, 600) : text;
            Check.False(text.Contains(SecretText, StringComparison.Ordinal), "BREACH: tenant B's data reached the attacker: " + what + ": " + shown);
            Check.False(text.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(SecretText)), StringComparison.Ordinal), "BREACH: tenant B's data reached the attacker: " + what + ": " + shown);
            Check.False(text.Contains("wx-", StringComparison.Ordinal), "a backend name reached the attacker: " + what + ": " + shown);
        }

        /// <summary>
        /// Fail unless an HTTP reply is a refusal (4xx) that leaks nothing.
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <param name="what">What was attempted.</param>
        public static void Refused(WardenRestReply reply, string what)
        {
            ArgumentNullException.ThrowIfNull(reply);
            Check.True(reply.Status >= 400 && reply.Status < 500, "BREACH: not refused: " + what + ": " + reply);
            NoLeak(reply.Body, what);
        }

        private async Task CreateContainerAsync(CredentialSecret who, string name, CancellationToken token)
        {
            WardenRestReply reply = await Harness.RestAsync(HttpMethod.Put, "/v1.0/containers", WardenHarness.Headers(who), "{\"Name\":\"" + name + "\"}", token).ConfigureAwait(false);
            Check.Equal(201, reply.Status, "create " + name + ": " + reply);
        }

        private async Task WriteAsync(CredentialSecret who, string container, string key, string text, CancellationToken token)
        {
            WardenRestReply reply = await Harness.HttpAsync(HttpMethod.Put, Harness.RestUrl + "/v1.0/containers/" + container + "/object?key=" + key, WardenHarness.Headers(who), new StringContent(text, Encoding.UTF8, "text/plain"), token).ConfigureAwait(false);
            Check.True(reply.Status == 200 || reply.Status == 201, "write " + container + "/" + key + ": " + reply);
        }
    }
}
