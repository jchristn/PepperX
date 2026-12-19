namespace PepperX.Core.Storage.Distributed
{
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// What was found at an address.
    /// </summary>
    internal sealed class StorageProbeResult
    {
        internal StorageProbeTarget Target { get; }

        internal StorageNodeStatus? Status { get; }

        internal string? Error { get; }

        internal StorageNodeErrorEnum Code { get; }

        internal StorageProbeResult(StorageProbeTarget target, StorageNodeStatus? status, string? error, StorageNodeErrorEnum code = StorageNodeErrorEnum.Unavailable)
        {
            Target = target;
            Status = status;
            Error = error;
            Code = code;
        }
    }
}
