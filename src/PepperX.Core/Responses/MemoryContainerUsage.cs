namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One container's share of a Memory-mode node's memory (<c>GET /v1.0/admin/memory</c>).
    /// </summary>
    public class MemoryContainerUsage
    {
        #region Public-Members

        /// <summary>
        /// Container name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// RESP database index, or null when the container has none.
        /// </summary>
        public int? RespDatabaseIndex { get; set; } = null;

        /// <summary>
        /// Keys held.
        /// </summary>
        public long Keys { get; set; } = 0;

        /// <summary>
        /// Accounted bytes of the container's entries.
        /// </summary>
        public long AccountedBytes { get; set; } = 0;

        /// <summary>
        /// Keys by value type name (types with keys only).
        /// </summary>
        public Dictionary<string, long> KeysByType
        {
            get
            {
                return _KeysByType;
            }
            set
            {
                _KeysByType = value ?? new Dictionary<string, long>();
            }
        }

        #endregion

        #region Private-Members

        private Dictionary<string, long> _KeysByType = new Dictionary<string, long>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public MemoryContainerUsage()
        {
        }

        #endregion
    }
}
