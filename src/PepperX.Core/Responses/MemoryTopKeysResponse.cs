namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The largest keys of a Memory-mode node by accounted bytes (<c>GET /v1.0/admin/memory/top-keys</c>). On a
    /// Durable node <see cref="Applicable"/> is false and <see cref="Keys"/> is empty.
    /// </summary>
    public class MemoryTopKeysResponse
    {
        #region Public-Members

        /// <summary>
        /// False on a Durable node, which has no memory limit (D15).
        /// </summary>
        public bool Applicable { get; set; } = true;

        /// <summary>
        /// Server mode.
        /// </summary>
        public string Mode { get; set; } = String.Empty;

        /// <summary>
        /// Keys examined (every key matching the filters).
        /// </summary>
        public long KeysScanned { get; set; } = 0;

        /// <summary>
        /// The largest keys, largest first.
        /// </summary>
        public List<MemoryKeyUsage> Keys
        {
            get
            {
                return _Keys;
            }
            set
            {
                _Keys = value ?? new List<MemoryKeyUsage>();
            }
        }

        #endregion

        #region Private-Members

        private List<MemoryKeyUsage> _Keys = new List<MemoryKeyUsage>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public MemoryTopKeysResponse()
        {
        }

        #endregion
    }
}
