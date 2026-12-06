namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// <c>RESTORE key ttl serialized-value [REPLACE] [ABSTTL] [IDLETIME seconds] [FREQ frequency]</c>.
    /// <para>
    /// The parser raises the option errors, which Redis checks first. Redis checks the key (<c>BUSYKEY</c>) before
    /// the TTL and the payload, so a bad TTL is carried in <see cref="TtlError"/> and the engine runs
    /// <see cref="Prepare"/> once it knows whether the key exists: that raises the remaining errors in Redis's order
    /// and decodes the payload.
    /// </para>
    /// </summary>
    public sealed class RestoreRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// <c>BUSYKEY Target key name already exists.</c>
        /// </summary>
        public static string BusyKeyError => "BUSYKEY Target key name already exists.";

        /// <summary>
        /// A negative TTL.
        /// </summary>
        public static string InvalidTtlError => "ERR Invalid TTL value, must be >= 0";

        /// <summary>
        /// A negative <c>IDLETIME</c>.
        /// </summary>
        public static string InvalidIdleTimeError => "ERR Invalid IDLETIME value, must be >= 0";

        /// <summary>
        /// A <c>FREQ</c> outside 0 to 255.
        /// </summary>
        public static string InvalidFrequencyError => "ERR Invalid FREQ value, must be >= 0 and <= 255";

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// TTL in milliseconds (0 for none), or with <see cref="AbsoluteTtl"/> an absolute Unix time in milliseconds.
        /// </summary>
        public long Ttl { get; set; } = 0;

        /// <summary>
        /// The TTL argument's error (not an integer, or negative), raised by <see cref="Prepare"/> after the key check,
        /// or null.
        /// </summary>
        public string? TtlError { get; set; } = null;

        /// <summary>
        /// The <c>DUMP</c> payload.
        /// </summary>
        public byte[] Payload { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// <c>REPLACE</c>: overwrite an existing key.
        /// </summary>
        public bool Replace { get; set; } = false;

        /// <summary>
        /// <c>ABSTTL</c>: <see cref="Ttl"/> is an absolute Unix time in milliseconds.
        /// </summary>
        public bool AbsoluteTtl { get; set; } = false;

        /// <summary>
        /// <c>IDLETIME</c> seconds, or null.
        /// </summary>
        public long? IdleTimeSeconds { get; set; } = null;

        /// <summary>
        /// <c>FREQ</c>, or null.
        /// </summary>
        public int? Frequency { get; set; } = null;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        /// <summary>
        /// Validate and decode in Redis's order (<c>restoreCommand</c>): <c>BUSYKEY</c> when the key exists without
        /// <c>REPLACE</c>, then the TTL error, then the payload footer
        /// (<c>ERR DUMP payload version or checksum are wrong</c>), then TTL overflow
        /// (<c>ERR invalid expire time in 'restore' command</c>), then the value (<c>ERR Bad data format</c>).
        /// </summary>
        /// <param name="keyExists">Whether the key holds a live value now.</param>
        /// <param name="nowUnixMs">The command's time, Unix milliseconds.</param>
        /// <param name="codec">Codec (null for <see cref="RdbValueCodec.Default"/>).</param>
        /// <returns>The plan.</returns>
        /// <exception cref="CommandException">Any of the errors above, with Redis's text.</exception>
        public RestorePlan Prepare(bool keyExists, long nowUnixMs, RdbValueCodec? codec = null)
        {
            RdbValueCodec c = codec ?? RdbValueCodec.Default;
            if (!Replace && keyExists) throw new CommandException(BusyKeyError);
            if (TtlError != null) throw new CommandException(TtlError);
            int version;
            if (!c.VerifyPayload(Payload, out version)) throw new CommandException(RdbValueCodec.VersionOrChecksumError);

            long? expires = null;
            if (Ttl != 0)
            {
                long at = Ttl;
                if (!AbsoluteTtl)
                {
                    if (Ttl > 0 && nowUnixMs > Int64.MaxValue - Ttl) throw new CommandException(RedisErrors.InvalidExpireTime("restore"));
                    at = Ttl + nowUnixMs;
                }
                expires = at;
            }

            RdbValue value;
            try
            {
                value = c.DecodeBody(Payload.AsSpan(0, Payload.Length - 10).ToArray(), version);
            }
            catch (RdbFormatException)
            {
                throw new CommandException(RdbValueCodec.BadDataFormatError);
            }

            return new RestorePlan
            {
                Value = value,
                ExpiresUnixMs = expires,
                AlreadyExpired = expires.HasValue && expires.Value <= nowUnixMs,
                IdleTimeSeconds = IdleTimeSeconds,
                Frequency = Frequency
            };
        }

        #endregion
    }
}
