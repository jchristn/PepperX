namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// The management routes for the open files and locks of one tenant (FP16.6), for tests.
    /// </summary>
    public sealed class WardenHoldApi
    {
        private readonly WardenHarness _Harness;
        private readonly string _TenantId;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="harness">Harness.</param>
        /// <param name="tenantId">Tenant.</param>
        public WardenHoldApi(WardenHarness harness, string tenantId)
        {
            _Harness = harness ?? throw new ArgumentNullException(nameof(harness));
            _TenantId = tenantId ?? throw new ArgumentNullException(nameof(tenantId));
        }

        /// <summary>
        /// A field of an entry.
        /// </summary>
        /// <param name="hold">Entry.</param>
        /// <param name="field">Field.</param>
        /// <returns>Its text; empty when it is not there.</returns>
        public static string Text(JsonElement hold, string field)
        {
            return hold.TryGetProperty(field, out JsonElement value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : String.Empty;
        }

        /// <summary>
        /// Call a route below the tenant's holds.
        /// </summary>
        /// <param name="who">Caller's headers.</param>
        /// <param name="path">What follows <c>holds</c>.</param>
        /// <param name="body">Body of a POST; null for a GET.</param>
        /// <param name="status">Expected status.</param>
        /// <param name="what">What is asserted.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The answer.</returns>
        public async Task<JsonElement> CallAsync(Dictionary<string, string> who, string path, object? body, int status, string what, CancellationToken token)
        {
            HttpContent? content = body == null ? null : new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            WardenRestReply reply = await _Harness.HttpAsync(body == null ? HttpMethod.Get : HttpMethod.Post, _Harness.ManagementUrl + "/v1.0/tenants/" + _TenantId + "/file-protocols/holds" + path, who, content, token).ConfigureAwait(false);
            Check.Equal(status, reply.Status, what + ": " + reply);
            return JsonDocument.Parse(reply.Body).RootElement.Clone();
        }

        /// <summary>
        /// List what the tenant's clients hold.
        /// </summary>
        /// <param name="who">Caller's headers.</param>
        /// <param name="query">Query string, or empty.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entries.</returns>
        public async Task<List<JsonElement>> ListAsync(Dictionary<string, string> who, string query, CancellationToken token)
        {
            JsonElement page = await CallAsync(who, query, null, 200, "list", token).ConfigureAwait(false);
            return page.GetProperty("objects").EnumerateArray().ToList();
        }

        /// <summary>
        /// Release, and expect every entry to be released.
        /// </summary>
        /// <param name="who">Caller's headers.</param>
        /// <param name="request">Request.</param>
        /// <param name="released">Entries expected.</param>
        /// <param name="what">What is asserted.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task ReleaseAsync(Dictionary<string, string> who, object request, int released, string what, CancellationToken token)
        {
            JsonElement answer = await CallAsync(who, "/release", request, 200, what, token).ConfigureAwait(false);
            Check.Equal(released, answer.GetProperty("released").GetInt32(), what + ": " + answer.GetRawText());
            Check.Equal(released, answer.GetProperty("items").GetArrayLength(), what + " leaves nothing pending or failed: " + answer.GetRawText());
        }

        /// <summary>
        /// Wait for the records of releases whose description contains a text.
        /// </summary>
        /// <param name="tenantId">Tenant of the records; null for any.</param>
        /// <param name="contains">Text.</param>
        /// <param name="count">Records expected.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records.</returns>
        public async Task<List<AuditRecord>> AuditedAsync(string? tenantId, string contains, int count, CancellationToken token)
        {
            List<AuditRecord> found = new List<AuditRecord>();
            await TestWait.UntilAsync(async () =>
            {
                EnumerationResult<AuditRecord> page = await _Harness.Server.Database!.AuditRecords.EnumerateAsync(new AuditFilter { TenantId = tenantId }, new EnumerationQuery { MaxResults = 1000 }).ConfigureAwait(false);
                found = page.Objects.Where(r => r.EventType == AuditEventTypeEnum.FileHoldsReleased && (r.StatusDescription ?? String.Empty).Contains(contains, StringComparison.Ordinal)).ToList();
                return found.Count >= count;
            }, token, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            Check.Equal(count, found.Count, "audit records with \"" + contains + "\"");
            return found;
        }
    }
}
