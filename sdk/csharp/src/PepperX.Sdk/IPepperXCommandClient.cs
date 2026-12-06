namespace PepperX.Sdk
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// The data-type surface both clients share: typed value reads and writes, the command interface, and
    /// transactions. The convenience wrappers in <see cref="PepperXDataTypeExtensions"/> (hashes, lists, sorted
    /// sets, streams, JSON, Bloom filters, time series, vector sets, search) build on it, so they work the same
    /// over REST and WebSockets.
    /// </summary>
    public interface IPepperXCommandClient
    {
        /// <summary>
        /// Run one data-type command against one key (or a keyless command).
        /// </summary>
        /// <param name="container">Container name. The container is created if it does not exist.</param>
        /// <param name="request">The command.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The typed reply.</returns>
        /// <exception cref="CommandErrorException">The command returned a Redis error.</exception>
        /// <exception cref="CommandNotAllowedException">The command is not allowed on the command interface.</exception>
        /// <exception cref="InsufficientStorageException">Memory mode: the memory limit is reached.</exception>
        Task<CommandReply> ExecuteCommandAsync(string container, CommandRequest request, CancellationToken token = default);

        /// <summary>
        /// Run commands atomically and isolated, as MULTI/EXEC, optionally watching keys.
        /// </summary>
        /// <param name="container">Container name. The container is created if it does not exist.</param>
        /// <param name="request">The transaction.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result; <see cref="TransactionResult.Executed"/> is false when a watched key changed.</returns>
        /// <exception cref="CommandErrorException">A command did not parse, so the transaction was discarded (EXECABORT).</exception>
        Task<TransactionResult> ExecuteTransactionAsync(string container, TransactionRequest request, CancellationToken token = default);

        /// <summary>
        /// Read a value with its type: a structured value's envelope, or a string's bytes.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="offset">Members to skip, for paging a structured value; null for none.</param>
        /// <param name="count">Members to return, for paging a structured value; null for all (up to the server's
        /// render limit).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The value, or null when the key does not exist.</returns>
        Task<ValueReadResult?> ReadValueAsync(string container, string key, long? offset = null, long? count = null, CancellationToken token = default);

        /// <summary>
        /// Create or replace a structured value from its envelope. The key's existing value of any type is
        /// replaced. An envelope with no members deletes the key (<see cref="ObjectWriteResponse.Deleted"/>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="value">The envelope.</param>
        /// <param name="options">Optional labels, tags, metadata object, overwrite behavior, and expiry; the content
        /// type is always the envelope content type.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        /// <exception cref="InvalidValueEnvelopeException">The envelope is malformed.</exception>
        Task<ObjectWriteResponse> WriteValueAsync(string container, string key, ValueEnvelope value, WriteObjectRequest? options = null, CancellationToken token = default);
    }
}
