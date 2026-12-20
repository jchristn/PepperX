namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using PepperX.Core.Exceptions;
    using PepperX.StorageNode.Core;

    /// <summary>
    /// Why a job or a move failed: a sentence for people and a code for programs.
    /// </summary>
    public sealed class StorageWorkError
    {
        /// <summary>
        /// Code.
        /// </summary>
        public string Code { get; }

        /// <summary>
        /// Sentence.
        /// </summary>
        public string Message { get; }

        /// <summary>
        /// Numbers that belong to the code as JSON, or null.
        /// </summary>
        public string? ContextJson { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="code">Code.</param>
        /// <param name="message">Sentence.</param>
        /// <param name="context">Numbers that belong to the code, or null.</param>
        public StorageWorkError(string code, string message, Dictionary<string, object>? context = null)
        {
            Code = code ?? throw new ArgumentNullException(nameof(code));
            Message = message ?? throw new ArgumentNullException(nameof(message));
            ContextJson = context == null ? null : JsonSerializer.Serialize(context);
        }

        /// <summary>
        /// Describe an exception.
        /// </summary>
        /// <param name="exception">Exception.</param>
        /// <returns>Error.</returns>
        public static StorageWorkError Of(Exception exception)
        {
            ArgumentNullException.ThrowIfNull(exception);
            if (exception is PolicyUnsatisfiableException policy) return new StorageWorkError("PolicyUnsatisfiable", policy.Message, policy.Context);
            if (exception is InsufficientStorageException) return new StorageWorkError("InsufficientStorage", exception.Message);
            if (exception is StorageUnavailableException) return new StorageWorkError("SourceUnavailable", exception.Message);
            if (exception is ExtentCorruptException) return new StorageWorkError("ExtentCorrupt", exception.Message);
            if (exception is StorageNodeException node) return new StorageWorkError(node.Error.ToString(), node.Message);
            return new StorageWorkError("InternalError", exception.Message);
        }

        /// <summary>
        /// Read the numbers that belong to a code.
        /// </summary>
        /// <param name="json">JSON, or null.</param>
        /// <returns>Numbers, or null.</returns>
        public static Dictionary<string, object>? ParseContext(string? json)
        {
            return json == null ? null : JsonSerializer.Deserialize<Dictionary<string, object>>(json);
        }
    }
}
