namespace PepperX.Warden.Core.Security
{
    using System;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// What one operation costs in permission terms (<c>AUTHENTICATION.md</c>, Operation Scope Mapping; W5.6): a
    /// request type, a <c>(ResourceType, OperationType)</c> pair, a gate, and whether it is admin-class. Produced only
    /// by <see cref="OperationScopeMap"/>. Immutable and thread-safe.
    /// </summary>
    public sealed class OperationScope
    {
        /// <summary>
        /// Request type, such as <c>ObjectRead</c> or <c>ContainerDelete</c>; <c>Unmapped</c> for the fail-closed
        /// classification. Never null.
        /// </summary>
        public string RequestType { get; }

        /// <summary>
        /// Resource type the operation needs a grant on.
        /// </summary>
        public ResourceTypeEnum ResourceType { get; }

        /// <summary>
        /// Operation the grant must cover. Always concrete (<see cref="OperationTypeEnum.Create"/>,
        /// <see cref="OperationTypeEnum.Read"/>, <see cref="OperationTypeEnum.Update"/>,
        /// <see cref="OperationTypeEnum.Delete"/>, <see cref="OperationTypeEnum.Execute"/>, or
        /// <see cref="OperationTypeEnum.Admin"/>), except <see cref="OperationTypeEnum.Write"/> for an unknown or
        /// unparseable payload, which needs Create, Update, and Delete.
        /// </summary>
        public OperationTypeEnum OperationType { get; }

        /// <summary>
        /// Gate.
        /// </summary>
        public OperationGateEnum Gate { get; }

        /// <summary>
        /// Admin-class (identity management, effective permission inspection, settings, restart, backups, restores,
        /// flush, node administration): never satisfied by the unassigned-principal fallback (W5.7).
        /// </summary>
        public bool IsAdminClass { get; }

        /// <summary>
        /// A principal may perform the operation on itself without a grant (reading its own effective permissions):
        /// the target resource ID equals the caller's user ID, or credential ID for a credential.
        /// </summary>
        public bool AllowSelf { get; }

        /// <summary>
        /// The route parameter, query parameter, or argument that names the target resource (for example
        /// <c>container</c>), or null for tenant-level operations. The data plane resolves it to a resource ID.
        /// </summary>
        public string? ResourceParameter { get; }

        /// <summary>
        /// False for the fail-closed classification of something the map does not know (D6); authorization denies it.
        /// </summary>
        public bool IsMapped { get; }

        /// <summary>
        /// The operation's cost depends on its payload (<c>/command</c>, <c>/transaction</c>, <c>pepperx_command</c>,
        /// <c>pepperx_transaction</c>, <c>pepperx_analytics</c>, WebSocket <c>Command</c>, <c>Transaction</c>, and
        /// <c>Analytics</c>): the data plane classifies the payload with
        /// <see cref="OperationScopeMap.ClassifyCommand"/>, <see cref="OperationScopeMap.ClassifyTransaction"/>, or
        /// <see cref="OperationScopeMap.ClassifyAnalyticsView"/>. Until then this scope stands for
        /// <see cref="OperationTypeEnum.Write"/>.
        /// </summary>
        public bool IsPayloadDependent { get; }

        /// <summary>
        /// The operation lists resources of its type (container list, cross-container search, backup list) and the
        /// data plane drops the rows the caller cannot read. It is permitted when the caller holds a matching grant at
        /// tenant scope or on at least one resource; rows are then filtered per resource.
        /// </summary>
        public bool IsCollection { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="requestType">Request type; null or empty uses <c>ResourceType + OperationType</c>.</param>
        /// <param name="resourceType">Resource type.</param>
        /// <param name="operationType">Operation.</param>
        /// <param name="gate">Gate.</param>
        /// <param name="isAdminClass">Admin-class.</param>
        /// <param name="allowSelf">Self access allowed.</param>
        /// <param name="resourceParameter">Resource parameter, or null.</param>
        /// <param name="isMapped">False only for the fail-closed classification.</param>
        /// <param name="isPayloadDependent">The payload decides the cost.</param>
        /// <param name="isCollection">The operation lists resources and the data plane filters rows.</param>
        public OperationScope(string? requestType, ResourceTypeEnum resourceType, OperationTypeEnum operationType, OperationGateEnum gate, bool isAdminClass, bool allowSelf, string? resourceParameter, bool isMapped, bool isPayloadDependent = false, bool isCollection = false)
        {
            IsPayloadDependent = isPayloadDependent;
            IsCollection = isCollection;
            RequestType = String.IsNullOrEmpty(requestType) ? resourceType.ToString() + operationType.ToString() : requestType;
            ResourceType = resourceType;
            OperationType = operationType;
            Gate = gate;
            IsAdminClass = isAdminClass;
            AllowSelf = allowSelf;
            ResourceParameter = resourceParameter;
            IsMapped = isMapped;
        }

        /// <summary>
        /// The permission the operation needs, as shown in denials and audit records: <c>resourceType:operationType</c>,
        /// camelCase (for example <c>tenant:admin</c>).
        /// </summary>
        /// <returns>The text. Never null.</returns>
        public string RequiredPermission()
        {
            return EnumText.Permission(ResourceType, OperationType);
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return RequestType + " (" + RequiredPermission() + ", " + Gate + (IsAdminClass ? ", admin-class" : "") + (IsMapped ? "" : ", unmapped") + ")";
        }
    }
}
