namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Switchboard.Core;

    /// <summary>
    /// Rules and audit records for requests that change how data is stored, over REST and WebSockets.
    /// </summary>
    public static class StorageChanges
    {
        /// <summary>
        /// Request type that changes the protection of a container.
        /// </summary>
        public const string ProtectionUpdate = "ContainerProtectionUpdate";

        /// <summary>
        /// Request type of reading the protection of a container.
        /// </summary>
        public const string ProtectionRead = "ContainerProtectionRead";

        private static readonly OperationScope _Update = OperationScopeMap.ClassifyRest("PUT", "/v1.0/containers/c/protection", out _);

        /// <summary>
        /// Check a change of a container's protection that the caller is authorized to make, and replace its body. A
        /// system administrator may set anything. Anyone else may choose a policy published to the tenant, keep the
        /// policy the container has, or return to the default; <c>Volatile</c> stays as it is, and stored data is not
        /// protected again.
        /// </summary>
        /// <param name="surface">Shared services.</param>
        /// <param name="state">Request state; gets the audit record for an accepted change.</param>
        /// <param name="context">Request.</param>
        /// <param name="container">Container.</param>
        /// <param name="body">Body. Emptied and written again with the three known fields.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A refusal, or null to forward the request.</returns>
        public static async Task<GatewayDecision?> CheckProtectionAsync(RestSurface surface, RestRequestState state, RequestContext context, FrontendContainer container, JsonObject body, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(surface);
            ArgumentNullException.ThrowIfNull(state);
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(container);
            ArgumentNullException.ThrowIfNull(body);
            JsonNode? policyNode = RestPayload.Get(body, "PolicyId");
            if (policyNode != null && policyNode.GetValueKind() != JsonValueKind.String) return surface.Error(state, context, 400, "BadRequest", "PolicyId must be a string or null.");
            string? policyId = policyNode?.GetValue<string>();
            if (String.IsNullOrEmpty(policyId)) policyId = null;
            bool? isVolatile;
            bool? reprotect;
            if (!TryGetFlag(body, "Volatile", out isVolatile)) return surface.Error(state, context, 400, "BadRequest", "Volatile must be true or false.");
            if (!TryGetFlag(body, "Reprotect", out reprotect)) return surface.Error(state, context, 400, "BadRequest", "Reprotect must be true or false.");

            if (!AdminFlagPolicy.IsSystemAdministrator(context))
            {
                state.HidesCluster = true;
                if (reprotect == true) return Refuse(surface, state, context, "Only a system administrator may protect stored data again. Leave out Reprotect; the policy applies to what is written from now on.");
                BackendResult read = await surface.Node.SendAsync(HttpMethod.Get, "/v1.0/containers/" + Uri.EscapeDataString(container.BackendName) + "/protection", null, "container.protection", token).ConfigureAwait(false);
                JsonObject? current = read.IsSuccess && read.Body != null ? JsonNode.Parse(read.Body) as JsonObject : null;
                if (current == null) return surface.Error(state, context, 503, "BackendUnavailable", "The node did not answer.");
                bool wasVolatile = RestPayload.Get(current, "Volatile")?.GetValueKind() == JsonValueKind.True;
                if (isVolatile != null && isVolatile != wasVolatile) return Refuse(surface, state, context, ContainerProvisioningService.VolatileNotAllowed);
                isVolatile = wasVolatile;
                bool isInherited = RestPayload.Get(current, "IsInherited")?.GetValueKind() != JsonValueKind.False;
                bool keeps = !isInherited && String.Equals(RestPayload.GetString(current, "PolicyId"), policyId, StringComparison.Ordinal);
                if (policyId != null && !keeps && !await ProtectionPublicationService.IsPublishedAsync(surface.Namespace.Database, container.TenantId, policyId, token).ConfigureAwait(false))
                    return Refuse(surface, state, context, ContainerProvisioningService.PolicyNotOffered);
            }

            body.Clear();
            body["PolicyId"] = policyId;
            body["Volatile"] = isVolatile ?? false;
            body["Reprotect"] = reprotect ?? false;
            AuditRecord record = AuditRecordFactory.FromContext(AuditEventTypeEnum.ContainerPolicyChanged, context);
            record.TenantId = container.TenantId;
            record.ResourceId = container.Id;
            record.ResourceType = EnumText.Of(ResourceTypeEnum.Container);
            record.StatusDescription = "container " + container.Name + " follows " + (policyId == null ? "the default protection policy" : "protection policy " + policyId) + (isVolatile == true ? " and may be in RAM only" : String.Empty);
            state.AcceptedAudit = record;
            return null;
        }

        /// <summary>
        /// The audit record for a drain, undrain, or retirement of a storage node or volume.
        /// </summary>
        /// <param name="context">Request.</param>
        /// <param name="requestType">Request type.</param>
        /// <param name="id">Storage node or volume.</param>
        /// <returns>The record, or null when the request is none of these.</returns>
        public static AuditRecord? NodeRecord(RequestContext context, string? requestType, string? id)
        {
            ArgumentNullException.ThrowIfNull(context);
            string what;
            switch (requestType)
            {
                case "StorageNodeDrain":
                    what = "storage node drained";
                    break;
                case "StorageNodeUndrain":
                    what = "storage node drain ended";
                    break;
                case "StorageNodeRetire":
                    what = "storage node retired";
                    break;
                case "StorageVolumeDrain":
                    what = "volume drained";
                    break;
                case "StorageVolumeUndrain":
                    what = "volume drain ended";
                    break;
                case "StorageVolumeRetire":
                    what = "volume retired";
                    break;
                default:
                    return null;
            }

            AuditRecord record = AuditRecordFactory.FromContext(AuditEventTypeEnum.StorageNodeStateChanged, context);
            record.ResourceId = id;
            record.ResourceType = EnumText.Of(ResourceTypeEnum.Node);
            record.StatusDescription = what;
            return record;
        }

        /// <summary>
        /// Note which protection policies a tenant may see in the answer to a request about the protection of its container.
        /// </summary>
        /// <param name="surface">Surface.</param>
        /// <param name="state">State of the request.</param>
        /// <param name="context">Request context.</param>
        /// <param name="requestType">Request type.</param>
        /// <param name="tenantId">Tenant that the container belongs to.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static async Task LimitPoliciesAsync(RestSurface surface, RestRequestState state, RequestContext context, string? requestType, string tenantId, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(surface);
            ArgumentNullException.ThrowIfNull(state);
            ArgumentNullException.ThrowIfNull(context);
            if ((requestType != ProtectionRead && requestType != ProtectionUpdate) || AdminFlagPolicy.IsSystemAdministrator(context)) return;
            HashSet<string> visible = new HashSet<string>(StringComparer.Ordinal);
            foreach (ProtectionPolicyPublication record in await surface.Namespace.Database.ProtectionPolicyPublications.ListByTenantAsync(tenantId, token).ConfigureAwait(false))
            {
                if (record.Active) visible.Add(record.PolicyId);
            }
            state.VisiblePolicies = visible;
        }

        /// <summary>
        /// Take out of a container's protection what a tenant has no business with: the default policy when it is not published, and the ID of a job that only administrators can read.
        /// </summary>
        /// <param name="protection">Answer of PepperX. Changed in place.</param>
        /// <param name="visible">Policies that the tenant may see.</param>
        public static void HidePolicy(JsonObject? protection, HashSet<string> visible)
        {
            ArgumentNullException.ThrowIfNull(visible);
            if (protection == null) return;
            if (RestPayload.Get(protection, "ReprotectJobId") != null) RestPayload.Set(protection, "ReprotectJobId", null);
            // A policy that the container was given stays visible, also after it is no longer published.
            if (RestPayload.Get(protection, "IsInherited")?.GetValueKind() == JsonValueKind.False) return;
            string? id = RestPayload.GetString(protection, "PolicyId");
            if (id != null && visible.Contains(id)) return;
            RestPayload.Set(protection, "PolicyId", String.Empty);
            RestPayload.Set(protection, "PolicyName", String.Empty);
        }

        /// <summary>
        /// Replace an error that counts the parts of the cluster.
        /// </summary>
        /// <param name="error">Error object of PepperX. Changed in place.</param>
        public static void HideCluster(JsonObject? error)
        {
            if (error == null || RestPayload.GetString(error, "Error") != "PolicyUnsatisfiable") return;
            RestPayload.Set(error, "Message", ContainerProvisioningService.PolicyNotAvailable);
            RestPayload.Remove(error, "Context");
        }

        private static GatewayDecision Refuse(RestSurface surface, RestRequestState state, RequestContext context, string message)
        {
            surface.RecordDenial(context, _Update, message);
            return surface.Error(state, context, 403, ContainerProvisioningService.ProtectionNotAllowed, message);
        }

        private static bool TryGetFlag(JsonObject body, string name, out bool? value)
        {
            value = null;
            JsonNode? node = RestPayload.Get(body, name);
            if (node == null) return true;
            JsonValueKind kind = node.GetValueKind();
            if (kind != JsonValueKind.True && kind != JsonValueKind.False) return false;
            value = kind == JsonValueKind.True;
            return true;
        }
    }
}
