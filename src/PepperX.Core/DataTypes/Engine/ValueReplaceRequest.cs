namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Replace a key's value of any type with a structured value from an envelope (D12, §5.2), as <c>SET</c>
    /// replaces any value. An envelope with no members deletes the key (a stream with groups is kept).
    /// </summary>
    public sealed class ValueReplaceRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The validated envelope (<see cref="ValueEnvelopeReader"/>). <c>Count</c>, <c>Truncated</c>, and
        /// <c>LastId</c> are ignored. Null is refused with <see cref="System.ArgumentException"/> (a caller bug, not
        /// a Redis error); to delete a key, send an envelope with no members or use <c>KeyDeleteAsync</c>.
        /// </summary>
        public ValueEnvelope? Envelope { get; set; }

        /// <summary>
        /// Labels, as for a string write, or null for none.
        /// </summary>
        public List<string>? Labels { get; set; }

        /// <summary>
        /// Tags, or null for none.
        /// </summary>
        public Dictionary<string, string>? Tags { get; set; }

        /// <summary>
        /// Metadata object, or null.
        /// </summary>
        public object? MetadataObject { get; set; }

        /// <summary>
        /// Expiry to set, or null for none (the container default TTL applies as for strings).
        /// </summary>
        public DateTime? ExpiresUtc { get; set; }

        /// <summary>
        /// When <see cref="ExpiresUtc"/> is null, write the value with no expiry instead of the container's default
        /// TTL (REST <c>x-pepperx-no-expiry: true</c>, <c>NoExpiry</c> on the other protocols).
        /// </summary>
        public bool NoDefaultTtl { get; set; }

        /// <summary>
        /// Fail with <see cref="PepperX.Core.Exceptions.ObjectAlreadyExistsException"/> when the key exists.
        /// </summary>
        public bool NoOverwrite { get; set; }

        /// <summary>
        /// Compare-and-write condition (S3_IMPROVEMENTS_PLAN.md S13.1), or null for none: checked under the key lock
        /// before anything changes; when the key's live current value no longer satisfies it the request fails with
        /// <see cref="PepperX.Core.Exceptions.ConditionalWriteConflictException"/>.
        /// </summary>
        public PepperX.Core.Models.ObjectWriteCondition? Condition { get; set; }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
