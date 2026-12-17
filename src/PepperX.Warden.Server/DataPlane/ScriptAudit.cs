namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.Globalization;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// The audit records about scripts, the same for every protocol that runs them. Nothing here waits for the store.
    /// Thread-safe.
    /// </summary>
    public static class ScriptAudit
    {
        /// <summary>
        /// The command name under which the node reports the number of refusals that it did not list.
        /// </summary>
        public const string NotListed = "*";

        /// <summary>
        /// Why nothing is known about a script's refusals when the node's answer did not arrive.
        /// </summary>
        public const string ConnectionEnded = "the connection ended before the node reported which commands it refused inside scripts";

        /// <summary>
        /// Record a command that the node refused inside a script.
        /// </summary>
        /// <param name="audit">Audit store, or null.</param>
        /// <param name="call">Context of the command that ran the script.</param>
        /// <param name="command">Refused command as the node names it (<c>set</c>, <c>config|get</c>), or <see cref="NotListed"/>.</param>
        /// <param name="script">SHA-1 or function name. Ignored for <see cref="NotListed"/>.</param>
        /// <param name="count">How often.</param>
        /// <exception cref="ArgumentNullException">An argument other than <paramref name="audit"/> is null.</exception>
        public static void Refused(AuditService? audit, RequestContext call, string command, string script, long count)
        {
            ArgumentNullException.ThrowIfNull(call);
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(script);
            string number = count.ToString(CultureInfo.InvariantCulture);
            if (command == NotListed)
            {
                Unknown(audit, call, number + " more commands refused inside scripts, which the node did not list");
                return;
            }

            int bar = command.IndexOf('|', StringComparison.Ordinal);
            OperationScope scope = bar < 0 ? OperationScopeMap.ClassifyResp(command, null) : OperationScopeMap.ClassifyResp(command.Substring(0, bar), command.Substring(bar + 1));
            RequestContext context = Copy(call);
            if (call.Protocol == ProtocolEnum.Resp) context.Method = command;
            context.RequestType = scope.IsMapped ? scope.RequestType : "Resp:" + command.ToUpperInvariant();
            context.Authorization.ResourceType = scope.ResourceType;
            context.Authorization.OperationType = scope.OperationType;
            context.Authorization.Result = AuthorizationResultEnum.DeniedImplicit;
            audit?.PostDenial(context, "refused inside script " + script + ", " + number + (count == 1 ? " time" : " times"), 403);
        }

        /// <summary>
        /// Record that commands may have been refused, or were, without their names.
        /// </summary>
        /// <param name="audit">Audit store, or null.</param>
        /// <param name="call">Context of the command that ran the script, with its resource and operation type.</param>
        /// <param name="reason">What is known.</param>
        /// <exception cref="ArgumentNullException"><paramref name="call"/> or <paramref name="reason"/> is null.</exception>
        public static void Unknown(AuditService? audit, RequestContext call, string reason)
        {
            ArgumentNullException.ThrowIfNull(call);
            ArgumentNullException.ThrowIfNull(reason);
            RequestContext context = Copy(call);
            context.Authorization.ResourceType = call.Authorization.ResourceType;
            context.Authorization.OperationType = call.Authorization.OperationType;
            context.Authorization.Result = AuthorizationResultEnum.DeniedImplicit;
            audit?.PostDenial(context, reason, 403);
        }

        /// <summary>
        /// Record that scripts or libraries were changed, or that someone tried.
        /// </summary>
        /// <param name="audit">Audit store, or null.</param>
        /// <param name="call">Context of the command.</param>
        /// <param name="description">What happened.</param>
        /// <param name="status">Status code, or null when the outcome is not known.</param>
        /// <param name="source">Source of a library, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="call"/> is null.</exception>
        public static void Managed(AuditService? audit, RequestContext call, string description, int? status, string? source)
        {
            ArgumentNullException.ThrowIfNull(call);
            AuditRecord record = AuditRecordFactory.FromContext(AuditEventTypeEnum.ScriptManaged, call);
            record.StatusDescription = description;
            record.StatusCode = status;
            record.Details = source;
            audit?.Post(record);
        }

        /// <summary>
        /// A copy of the parts of a request that its audit records need, without its authorization.
        /// </summary>
        /// <param name="from">Request.</param>
        /// <returns>The copy.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="from"/> is null.</exception>
        public static RequestContext Copy(RequestContext from)
        {
            ArgumentNullException.ThrowIfNull(from);
            RequestContext context = new RequestContext();
            context.RequestId = from.RequestId;
            context.Protocol = from.Protocol;
            context.Method = from.Method;
            context.RawUrl = from.RawUrl;
            context.RequestType = from.RequestType;
            context.CorrelationId = from.CorrelationId;
            context.TraceId = from.TraceId;
            context.SourceIp = from.SourceIp;
            context.UserAgent = from.UserAgent;
            context.TenantId = from.TenantId;
            context.Authentication = from.Authentication;
            return context;
        }
    }
}
