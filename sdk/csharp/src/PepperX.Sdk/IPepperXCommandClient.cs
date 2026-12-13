namespace PepperX.Sdk
{
    using System;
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
        /// type is always the envelope content type. Over REST, <see cref="WriteObjectRequest.IfMatch"/> and
        /// <see cref="WriteObjectRequest.IfNoneMatch"/> apply (against the envelope's ETag); user metadata and content
        /// headers are for strings only.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        /// <exception cref="InvalidValueEnvelopeException">The envelope is malformed.</exception>
        /// <exception cref="ArgumentException">The options carry user metadata or content headers, which a structured
        /// value does not take (the server refuses them with 400), or an invalid condition.</exception>
        /// <exception cref="NotSupportedException">The WebSocket client was given a write condition.</exception>
        Task<ObjectWriteResponse> WriteValueAsync(string container, string key, ValueEnvelope value, WriteObjectRequest? options = null, CancellationToken token = default);

        /// <summary>
        /// Read a value whose key is given as bytes. Bytes that are valid UTF-8 address the same key as the text
        /// overload; other bytes are sent as base64. The default implementation handles text keys only; both
        /// PepperX clients override it.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes.</param>
        /// <param name="offset">Members to skip; null for none.</param>
        /// <param name="count">Members to return; null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The value, or null when the key does not exist.</returns>
        /// <exception cref="NotSupportedException">The client cannot address keys that are not valid UTF-8.</exception>
        Task<ValueReadResult?> ReadValueAsync(string container, byte[] key, long? offset = null, long? count = null, CancellationToken token = default)
        {
            return ReadValueAsync(container, TextOnly(key), offset, count, token);
        }

        /// <summary>
        /// Create or replace a structured value whose key is given as bytes. The default implementation handles text
        /// keys only; both PepperX clients override it.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes.</param>
        /// <param name="value">The envelope.</param>
        /// <param name="options">Optional labels, tags, metadata object, overwrite behavior, and expiry.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        /// <exception cref="NotSupportedException">The client cannot address keys that are not valid UTF-8.</exception>
        Task<ObjectWriteResponse> WriteValueAsync(string container, byte[] key, ValueEnvelope value, WriteObjectRequest? options = null, CancellationToken token = default)
        {
            return WriteValueAsync(container, TextOnly(key), value, options, token);
        }

        private static string TextOnly(byte[] key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return PepperXKey.ToText(key) ?? throw new NotSupportedException("This client cannot address a key that is not valid UTF-8.");
        }
    }
}
