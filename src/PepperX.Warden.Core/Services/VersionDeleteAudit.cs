namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Audit details of permanent version deletes (<c>ObjectVersion:Delete</c>, V13.4 in <c>S3_VERSIONING_PLAN.md</c>):
    /// the status description that names the version IDs, and the <see cref="AuditEventTypeEnum.ObjectVersionDeleted"/>
    /// record a surface stores when the node accepted the delete. Thread-safe.
    /// </summary>
    public static class VersionDeleteAudit
    {
        /// <summary>
        /// Longest status description, in characters: the <c>statusdescription</c> column's width (256).
        /// </summary>
        public const int MaxDescriptionLength = 256;

        /// <summary>
        /// Most version IDs a request context keeps for its audit records (an S3 <c>DeleteObjects</c> body names at most
        /// 1000 objects). Further IDs are counted, not kept.
        /// </summary>
        public const int MaxVersionIds = 1000;

        private const int _MaxShownLength = 64;

        /// <summary>
        /// Add a version ID to a request context, keeping at most <see cref="MaxVersionIds"/>.
        /// </summary>
        /// <param name="context">Request context.</param>
        /// <param name="versionId">Version ID; null is recorded as the empty string (a version ID parameter without a
        /// value is still a permanent delete request).</param>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public static void Add(RequestContext context, string? versionId)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (context.VersionIds.Count >= MaxVersionIds) return;
            context.VersionIds.Add(versionId ?? String.Empty);
        }

        /// <summary>
        /// The status description naming the version IDs: <c>version ID V</c> for one, <c>N version IDs: A, B, ...</c>
        /// for several, cut to <see cref="MaxDescriptionLength"/> with the number left out.
        /// </summary>
        /// <param name="versionIds">Version IDs.</param>
        /// <returns>The description, or null when there are none.</returns>
        public static string? Describe(IReadOnlyList<string>? versionIds)
        {
            if (versionIds == null || versionIds.Count == 0) return null;
            if (versionIds.Count == 1) return Cut("version ID " + Shown(versionIds[0]));
            StringBuilder sb = new StringBuilder();
            sb.Append(versionIds.Count).Append(" version IDs: ");
            for (int i = 0; i < versionIds.Count; i++)
            {
                string next = (i > 0 ? ", " : "") + Shown(versionIds[i]);
                int after = versionIds.Count - i - 1;
                int tail = after > 0 ? (" (+" + after + " more)").Length : 0;
                if (sb.Length + next.Length + tail > MaxDescriptionLength)
                {
                    sb.Append(" (+").Append(versionIds.Count - i).Append(" more)");
                    return Cut(sb.ToString());
                }

                sb.Append(next);
            }

            return Cut(sb.ToString());
        }

        /// <summary>
        /// Build the <see cref="AuditEventTypeEnum.ObjectVersionDeleted"/> record of a permanent delete the node accepted.
        /// </summary>
        /// <param name="context">The request's context, with its <see cref="RequestContext.VersionIds"/>.</param>
        /// <param name="tenantId">Tenant of the container.</param>
        /// <param name="containerId">Warden container ID.</param>
        /// <param name="statusCode">The node's status code, or null when the outcome is not observed (MCP, whose record is
        /// written when Warden forwards the call).</param>
        /// <returns>The record. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public static AuditRecord Record(RequestContext context, string? tenantId, string? containerId, int? statusCode)
        {
            ArgumentNullException.ThrowIfNull(context);
            AuditRecord record = AuditRecordFactory.FromContext(AuditEventTypeEnum.ObjectVersionDeleted, context);
            if (!String.IsNullOrEmpty(tenantId)) record.TenantId = tenantId;
            if (!String.IsNullOrEmpty(containerId)) record.ResourceId = containerId;
            record.ResourceType = EnumText.Of(ResourceTypeEnum.ObjectVersion);
            record.RequiredPermission = EnumText.Permission(ResourceTypeEnum.ObjectVersion, OperationTypeEnum.Delete);
            record.StatusCode = statusCode;
            record.StatusDescription = Describe(context.VersionIds) ?? "version ID not named";
            return record;
        }

        private static string Shown(string versionId)
        {
            // Version IDs in an S3 DeleteObjects body are whatever the client sent; a long one is shortened.
            if (versionId.Length == 0) return "(empty)";
            return versionId.Length <= _MaxShownLength ? versionId : versionId.Substring(0, _MaxShownLength) + "...";
        }

        private static string Cut(string text)
        {
            return text.Length <= MaxDescriptionLength ? text : text.Substring(0, MaxDescriptionLength);
        }
    }
}
