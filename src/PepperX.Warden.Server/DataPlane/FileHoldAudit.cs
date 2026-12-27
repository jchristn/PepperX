namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.Text.Json.Nodes;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.DataPlane.Rest;

    /// <summary>
    /// The audit record of a release of open files or locks that a system administrator sends to the nodes through Warden, the same
    /// for REST, WebSockets, and MCP (archive/FILE_PROTOCOLS_PLAN.md FP16.6). The release in one tenant writes its own in the management API.
    /// </summary>
    public static class FileHoldAudit
    {
        /// <summary>
        /// Request type of the release.
        /// </summary>
        public const string ReleaseRequestType = "FileHoldRelease";

        private const int _MaxShown = 256;

        /// <summary>
        /// Whether a request releases open files or locks.
        /// </summary>
        /// <param name="requestType">Request type.</param>
        /// <returns>True when it does.</returns>
        public static bool IsRelease(string? requestType)
        {
            return String.Equals(requestType, ReleaseRequestType, StringComparison.Ordinal);
        }

        /// <summary>
        /// The record of a release that the node accepted.
        /// </summary>
        /// <param name="context">Request.</param>
        /// <param name="body">The release as the caller sent it.</param>
        /// <returns>The record. Never null.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static AuditRecord Record(RequestContext context, JsonObject body)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(body);
            string? id = RestPayload.GetString(body, "Id");
            string? client = RestPayload.GetString(body, "ClientId");
            string? reason = RestPayload.GetString(body, "Reason");
            AuditRecord record = AuditRecordFactory.FromContext(AuditEventTypeEnum.FileHoldsReleased, context);
            record.ResourceType = EnumText.Of(ResourceTypeEnum.Node);
            record.StatusDescription = (!String.IsNullOrEmpty(id) ? "hold " + Shown(id) : "everything of client " + Shown(client ?? String.Empty))
                + ", in any tenant" + (String.IsNullOrEmpty(reason) ? String.Empty : "; reason: " + Shown(reason));
            return record;
        }

        private static string Shown(string text)
        {
            return text.Length <= _MaxShown ? text : text.Substring(0, _MaxShown) + "...";
        }
    }
}
