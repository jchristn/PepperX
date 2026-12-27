namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.IO;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using OpenNFS.Server.Abstractions.Capabilities;
    using OpenNFS.Server.Requests;
    using OpenNFS.Server.Responses;

    /// <summary>
    /// Byte-range locks: who may take one. OpenNFS asks here first, for NLM (NFSv3) and for NFSv4 LOCK, LOCKT, and LOCKU, and
    /// its state store then decides conflicts between the callers this grants.
    /// </summary>
    public sealed partial class WardenNfsFileSystem : INfsLocking
    {
        private const int _NfsV4 = 4;
        private const string _Unlock = "LOCKU";

        /// <summary>
        /// Authorize a lock call: taking a lock, shared or exclusive, can hold up writers, so LOCK is <c>Object:Update</c>;
        /// LOCKT (test) and LOCKU (unlock and cancel) are <c>Object:Read</c>, so a caller whose role was narrowed can still
        /// release what it holds.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>
        /// Granted when the caller may make the call. An NLM caller that may not gets <c>Failed</c>, because NLM has no status
        /// for a refusal and a kernel client retries an unlock that ends in an RPC error forever; an object that is gone, or is
        /// in another tenant's container, is <c>StaleFileHandle</c>.
        /// </returns>
        /// <exception cref="UnauthorizedAccessException">An NFSv4 caller may not make the call.</exception>
        public async Task<NfsLockResponse> ProcessLockAsync(NfsLockRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            // The library lets go of the locks of a client whose lease ended, or that an administrator took away. No client calls.
            if (request.Caller == null && request.Operation == NfsLockOperation.Unlock) return new NfsLockResponse(NfsLockDisposition.Granted);
            string operation = LockOperation(request.Operation);
            try
            {
                return await RunAsync(operation, request.Caller, async principal =>
                {
                    // A lock on a file of a snapshot needs what one on the live file does, and the snapshots.
                    if (!WardenNfsSnapshotSourceId.TryParse(request.Target.SourcePath, out WardenNfsSnapshotSourceId old))
                        await ResolveAsync(request.Target.SourcePath, principal, request.Caller, operation, request.CancellationToken).ConfigureAwait(false);
                    else if (await TryResolveSnapshotAsync(old, principal, request.Caller, operation, request.CancellationToken).ConfigureAwait(false) == null && request.Operation != NfsLockOperation.Unlock && request.Operation != NfsLockOperation.Cancel)
                        // Letting go works after the snapshot went too, or the lock would stay as long as its client.
                        throw new FileNotFoundException("The snapshot no longer exists.", old.ToString());
                    if (request.Operation == NfsLockOperation.Lock && request.Caller?.ProtocolVersion != _NfsV4 && Locks != null)
                        await Locks.LockingAsync(principal.Key, request.Owner.CallerName, request.State, request.Caller).ConfigureAwait(false);
                    return new NfsLockResponse(NfsLockDisposition.Granted);
                }, request.Operation != NfsLockOperation.Cancel).ConfigureAwait(false);
            }
            catch (FileNotFoundException)
            {
                return new NfsLockResponse(NfsLockDisposition.StaleFileHandle);
            }
            catch (UnauthorizedAccessException) when (request.Caller?.ProtocolVersion != _NfsV4)
            {
                return new NfsLockResponse(NfsLockDisposition.Failed);
            }
        }

        private static string LockOperation(NfsLockOperation operation)
        {
            switch (operation)
            {
                case NfsLockOperation.Lock:
                    return "LOCK";
                case NfsLockOperation.Test:
                    return "LOCKT";
                case NfsLockOperation.Unlock:
                case NfsLockOperation.Cancel:
                    return _Unlock;
                default:
                    throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unknown lock operation.");
            }
        }
    }
}
