namespace PepperX.Core.DataTypes.Envelopes
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A JSON document (RedisJSON). The document is kept as UTF-8 JSON text, so key order and number
    /// formatting survive as stored.
    /// </summary>
    public sealed class JsonEnvelope : ValueEnvelope
    {
        /// <inheritdoc />
        public override ValueTypeEnum ValueType => ValueTypeEnum.Json;

        /// <summary>
        /// The document as UTF-8 JSON.
        /// </summary>
        public byte[] Document { get; set; } = Array.Empty<byte>();

        /// <inheritdoc />
        public override long PresentCount() => 1;
    }
}
