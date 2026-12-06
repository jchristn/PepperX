namespace PepperX.Core.Responses
{
    using System;

    /// <summary>
    /// One key in <c>GET /v1.0/admin/memory/top-keys</c>: what it costs in memory (the bytes <c>MEMORY USAGE</c>
    /// reports) and how recently it was used.
    /// </summary>
    public class MemoryKeyUsage
    {
        #region Public-Members

        /// <summary>
        /// Container name.
        /// </summary>
        public string Container { get; set; } = String.Empty;

        /// <summary>
        /// Key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Value type name (String, Hash, List, ...).
        /// </summary>
        public string ValueType { get; set; } = String.Empty;

        /// <summary>
        /// Accounted bytes of the entry (key, metadata, and value), as <c>MEMORY USAGE</c> reports.
        /// </summary>
        public long AccountedBytes { get; set; } = 0;

        /// <summary>
        /// Members of a structured value (1 for a string).
        /// </summary>
        public long MemberCount { get; set; } = 0;

        /// <summary>
        /// Expiry, or null.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// Seconds since the key was last accessed (<c>OBJECT IDLETIME</c>).
        /// </summary>
        public long IdleSeconds { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public MemoryKeyUsage()
        {
        }

        #endregion
    }
}
