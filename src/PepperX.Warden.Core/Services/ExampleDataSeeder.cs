namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using SyslogLogging;

    /// <summary>
    /// The first-run example data: a container <see cref="ContainerName"/> in the default tenant holding one object,
    /// <see cref="ObjectKey"/> (<c>text/plain</c>), that says what it is and how to fetch it. The container is
    /// provisioned through <see cref="ContainerProvisioningService.CreateAsSystemAsync"/>, so it is an ordinary
    /// container of the tenant (a <c>wx-</c> backend name, a registry row, a system audit record) and every data plane
    /// and the dashboard see it as one a user created.
    /// </summary>
    /// <remarks>
    /// The example is offered once per database. It is seeded when it was never seeded and the default tenant has no
    /// containers at all; when the tenant already has containers it is recorded as seeded without creating anything.
    /// The record is the lease <see cref="DoneLeaseName"/> (held by <see cref="DoneHolder"/>, expiring in the year
    /// 9999), so the example is never created again, even after it is deleted. Replicas take
    /// <see cref="LockLeaseName"/> before doing any work and check the record again under it, and the tenant's unique
    /// container names back that up, so replicas starting together seed it once. Nodes may not be ready at start:
    /// each attempt waits for the caller's readiness check, and attempts back off up to
    /// <see cref="ExampleDataOptions.MaxDelayMs"/>. Never throws except for cancellation. Thread-safe.
    /// </remarks>
    public sealed class ExampleDataSeeder
    {
        /// <summary>
        /// Frontend name of the example container.
        /// </summary>
        public const string ContainerName = "example";

        /// <summary>
        /// Key of the example object.
        /// </summary>
        public const string ObjectKey = "hello.txt";

        /// <summary>
        /// Content type of the example object.
        /// </summary>
        public const string ContentType = "text/plain";

        /// <summary>
        /// The lease a replica holds while it seeds.
        /// </summary>
        public const string LockLeaseName = "bootstrap:example-data";

        /// <summary>
        /// The lease that records, permanently, that the example data was seeded (or skipped).
        /// </summary>
        public const string DoneLeaseName = "bootstrap:example-data:done";

        /// <summary>
        /// Holder of <see cref="DoneLeaseName"/>. Not a replica ID, so the lease is never listed against a replica.
        /// </summary>
        public const string DoneHolder = "bootstrap";

        private const string _Header = "[ExampleData] ";
        private static readonly DateTime _Forever = new DateTime(9999, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private readonly DatabaseDriverBase _Database;
        private readonly ContainerProvisioningService _Provisioning;
        private readonly string _HolderId;
        private readonly ExampleDataOptions _Options;
        private readonly LoggingModule? _Logging;
        private string? _CreatedId = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="provisioning">Container provisioning; its backend client writes the object.</param>
        /// <param name="holderId">This replica's lease holder ID.</param>
        /// <param name="options">Options, or null for defaults.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> or <paramref name="provisioning"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="holderId"/> is null or empty.</exception>
        public ExampleDataSeeder(DatabaseDriverBase database, ContainerProvisioningService provisioning, string holderId, ExampleDataOptions? options = null, LoggingModule? logging = null)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Provisioning = provisioning ?? throw new ArgumentNullException(nameof(provisioning));
            ArgumentException.ThrowIfNullOrEmpty(holderId);
            _HolderId = holderId;
            _Options = options ?? new ExampleDataOptions();
            _Logging = logging;
        }

        /// <summary>
        /// The text of the example object.
        /// </summary>
        /// <param name="tenantId">The default tenant's ID.</param>
        /// <param name="options">Ports, region, and administrator email.</param>
        /// <returns>The text. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
        public static string HelloText(string tenantId, ExampleDataOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            string rest = "http://127.0.0.1:" + options.RestPort.ToString(CultureInfo.InvariantCulture);
            string s3 = "http://127.0.0.1:" + options.S3Port.ToString(CultureInfo.InvariantCulture);
            StringBuilder sb = new StringBuilder();
            sb.Append("Hello from PepperX.Warden!\n");
            sb.Append('\n');
            sb.Append("This is ").Append(ObjectKey).Append(", an example object in the container \"").Append(ContainerName).Append("\" of the default tenant (ID \"").Append(tenantId).Append("\").\n");
            sb.Append("Warden created both on its first run so there is something to look at. They are ordinary data:\n");
            sb.Append("read them, change them, or delete them. Warden does not create them again.\n");
            sb.Append('\n');
            sb.Append("Fetch this object over REST as the administrator (sign in, then read):\n");
            sb.Append('\n');
            sb.Append("  TOKEN=$(curl -s -X POST ").Append(rest).Append("/v1.0/token -H \"x-email: ").Append(options.AdministratorEmail).Append("\" -H \"x-password: <password>\" | jq -r .token)\n");
            sb.Append("  curl -H \"Authorization: Bearer $TOKEN\" -H \"x-tenant-guid: ").Append(tenantId).Append("\" \"").Append(rest).Append("/v1.0/containers/").Append(ContainerName).Append("/object?key=").Append(ObjectKey).Append("\"\n");
            sb.Append('\n');
            sb.Append("Fetch it over S3 with the access key and secret key of a credential in the default tenant that may read\n");
            sb.Append("it (granted the Viewer role, for example):\n");
            sb.Append('\n');
            sb.Append("  AWS_ACCESS_KEY_ID=<access key> AWS_SECRET_ACCESS_KEY=<secret key> aws s3 cp s3://").Append(ContainerName).Append('/').Append(ObjectKey).Append(" - --endpoint-url ").Append(s3).Append(" --region ").Append(options.S3Region).Append('\n');
            return sb.ToString();
        }

        /// <summary>
        /// Whether the example data was recorded as seeded (or skipped) in this database.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when recorded.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public static async Task<bool> IsRecordedAsync(DatabaseDriverBase database, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(database);
            return await database.Leases.ReadAsync(DoneLeaseName, token).ConfigureAwait(false) != null;
        }

        /// <summary>
        /// Seed the example data if this database never had it, retrying with backoff until the nodes are ready.
        /// </summary>
        /// <param name="isReady">Whether the data plane is ready and at least one node is healthy.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What happened. Never throws except <see cref="OperationCanceledException"/>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="isReady"/> is null.</exception>
        public async Task<ExampleDataOutcomeEnum> SeedAsync(Func<CancellationToken, Task<bool>> isReady, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(isReady);
            string last = "the nodes were not ready";
            for (int attempt = 0; attempt < _Options.MaxAttempts; attempt++)
            {
                if (attempt > 0) await Task.Delay(Delay(attempt), token).ConfigureAwait(false);
                try
                {
                    if (await IsRecordedAsync(_Database, token).ConfigureAwait(false)) return ExampleDataOutcomeEnum.AlreadySeeded;
                    if (!await isReady(token).ConfigureAwait(false))
                    {
                        last = "the nodes were not ready";
                        continue;
                    }

                    DateTime now = DateTime.UtcNow;
                    if (!await _Database.Leases.TryAcquireAsync(LockLeaseName, _HolderId, now, now.AddSeconds(_Options.LockSeconds), token).ConfigureAwait(false))
                    {
                        // Another replica is seeding; the record answers on a later attempt.
                        last = "another replica held " + LockLeaseName;
                        continue;
                    }

                    try
                    {
                        ExampleDataOutcomeEnum? outcome = await AttemptAsync(token).ConfigureAwait(false);
                        if (outcome != null) return outcome.Value;
                        last = "the nodes did not accept the writes";
                    }
                    finally
                    {
                        await _Database.Leases.ReleaseAsync(LockLeaseName, _HolderId, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    last = ex.GetType().Name + ": " + ex.Message;
                    _Logging?.Debug(_Header + "attempt " + (attempt + 1) + " failed: " + last);
                }
            }

            _Logging?.Warn(_Header + "gave up seeding the example container after " + _Options.MaxAttempts + " attempts (" + last + "); the next start tries again");
            return ExampleDataOutcomeEnum.GaveUp;
        }

        private async Task<ExampleDataOutcomeEnum?> AttemptAsync(CancellationToken token)
        {
            // Under the lock: another replica may have finished between the first check and taking it.
            if (await IsRecordedAsync(_Database, token).ConfigureAwait(false)) return ExampleDataOutcomeEnum.AlreadySeeded;

            Tenant? tenant = await _Database.Tenants.ReadAsync(FirstRunOptions.TenantId, token).ConfigureAwait(false)
                ?? await _Database.Tenants.ReadAsync(FirstRunOptions.LegacyTenantId, token).ConfigureAwait(false);
            if (tenant == null)
            {
                _Logging?.Info(_Header + "there is no default tenant; no example container is created");
                return ExampleDataOutcomeEnum.NoTenant;
            }

            FrontendContainer? container = await _Database.Containers.ReadByNameAsync(tenant.Id, ContainerName, token).ConfigureAwait(false);
            if (container == null)
            {
                _CreatedId = null;
                EnumerationQuery one = new EnumerationQuery { MaxResults = 1 };
                if ((await _Database.Containers.EnumerateAsync(tenant.Id, one, token).ConfigureAwait(false)).TotalRecords > 0)
                {
                    await RecordAsync(token).ConfigureAwait(false);
                    _Logging?.Info(_Header + "the default tenant " + tenant.Id + " already has containers; no example container is created");
                    return ExampleDataOutcomeEnum.Skipped;
                }

                ContainerOperationResult created = await _Provisioning.CreateAsSystemAsync(tenant.Id, ContainerName, token).ConfigureAwait(false);
                if (created.Container != null) _CreatedId = created.Container.Id;
                if (!created.IsSuccess || created.Container == null)
                {
                    _Logging?.Debug(_Header + "the example container was not created yet: " + created.StatusCode + " " + created.Error + " " + created.Message);
                    return null;
                }

                container = created.Container;
            }
            else if (!String.Equals(container.Id, _CreatedId, StringComparison.Ordinal) && container.CreatedBy != null)
            {
                // A container named example that someone else made counts as done.
                await RecordAsync(token).ConfigureAwait(false);
                _Logging?.Info(_Header + "the default tenant " + tenant.Id + " already has a container named " + ContainerName + "; it is left as it is");
                return ExampleDataOutcomeEnum.Skipped;
            }

            // Ours: created now, by an earlier attempt, or by a replica that stopped before writing the object.
            if (container.State != ContainerStateEnum.Active) return null;
            byte[] data = Encoding.UTF8.GetBytes(HelloText(tenant.Id, _Options));
            BackendResult put = await _Provisioning.Backend.PutObjectAsync(container.BackendName, ObjectKey, ContentType, data, token).ConfigureAwait(false);
            if (!put.IsSuccess)
            {
                _Logging?.Debug(_Header + "the example object was not written yet: " + put);
                return null;
            }

            await RecordAsync(token).ConfigureAwait(false);
            _Logging?.Info(_Header + "created the example container " + ContainerName + " with " + ObjectKey + " in the default tenant " + tenant.Id);
            return ExampleDataOutcomeEnum.Seeded;
        }

        private async Task RecordAsync(CancellationToken token)
        {
            await _Database.Leases.TryAcquireAsync(DoneLeaseName, DoneHolder, DateTime.UtcNow, _Forever, token).ConfigureAwait(false);
        }

        private TimeSpan Delay(int attempt)
        {
            double ms = _Options.InitialDelayMs * Math.Pow(2, Math.Min(attempt - 1, 20));
            return TimeSpan.FromMilliseconds(Math.Min(ms, _Options.MaxDelayMs));
        }
    }
}
