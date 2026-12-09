namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using System.Text;

    /// <summary>
    /// The per-tenant pub/sub namespace (W12.5): every channel a tenant names becomes <c>t:&lt;tenantId&gt;:&lt;channel&gt;</c>
    /// on the node, and every pattern becomes the same prefix, with glob characters escaped, followed by the tenant's
    /// pattern, so a pattern can only match channels inside the prefix. Immutable and thread-safe.
    /// </summary>
    public sealed class RespChannelPrefix
    {
        /// <summary>
        /// The channel prefix bytes, <c>t:&lt;tenantId&gt;:</c>.
        /// </summary>
        public byte[] Channel { get; }

        /// <summary>
        /// The pattern prefix bytes: <see cref="Channel"/> with <c>*</c>, <c>?</c>, <c>[</c>, <c>]</c>, and <c>\</c>
        /// escaped by a backslash.
        /// </summary>
        public byte[] Pattern { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> is null or empty.</exception>
        public RespChannelPrefix(string tenantId)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            string channel = "t:" + tenantId + ":";
            Channel = Encoding.UTF8.GetBytes(channel);
            StringBuilder pattern = new StringBuilder();
            foreach (char c in channel)
            {
                if (c == '*' || c == '?' || c == '[' || c == ']' || c == '\\') pattern.Append('\\');
                pattern.Append(c);
            }

            Pattern = Encoding.UTF8.GetBytes(pattern.ToString());
        }

        /// <summary>
        /// Remove the channel prefix.
        /// </summary>
        /// <param name="name">Channel name from the node.</param>
        /// <param name="stripped">The tenant's channel name.</param>
        /// <returns>False when the name is outside the tenant's namespace (the caller drops it).</returns>
        public bool TryStripChannel(byte[]? name, out byte[] stripped)
        {
            return TryStrip(name, Channel, out stripped);
        }

        /// <summary>
        /// Remove the pattern prefix.
        /// </summary>
        /// <param name="pattern">Pattern from the node.</param>
        /// <param name="stripped">The tenant's pattern.</param>
        /// <returns>False when the pattern is outside the tenant's namespace.</returns>
        public bool TryStripPattern(byte[]? pattern, out byte[] stripped)
        {
            return TryStrip(pattern, Pattern, out stripped);
        }

        /// <summary>
        /// Whether a channel or pattern names Redis keyspace notifications (<c>__keyspace@</c> or <c>__keyevent@</c>),
        /// which Warden refuses (Q10). A pattern starting with <c>__key</c> is refused too.
        /// </summary>
        /// <param name="name">Channel or pattern.</param>
        /// <returns>True when refused.</returns>
        public static bool IsKeyspace(ReadOnlySpan<byte> name)
        {
            return RespAscii.StartsWith(name, "__key");
        }

        private static bool TryStrip(byte[]? name, byte[] prefix, out byte[] stripped)
        {
            stripped = Array.Empty<byte>();
            if (name == null || name.Length < prefix.Length) return false;
            if (!new ReadOnlySpan<byte>(name, 0, prefix.Length).SequenceEqual(prefix)) return false;
            stripped = new ReadOnlySpan<byte>(name, prefix.Length, name.Length - prefix.Length).ToArray();
            return true;
        }
    }
}
