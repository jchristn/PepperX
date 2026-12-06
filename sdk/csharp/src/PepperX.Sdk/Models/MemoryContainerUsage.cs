namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Memory used by one container on a Memory-mode node, as listed in <see cref="MemoryStatistics.Containers"/>.
    /// </summary>
    public class MemoryContainerUsage
    {
        #region Public-Members

        /// <summary>Container name.</summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>RESP database index mapped to the container, or null.</summary>
        public int? RespDatabaseIndex { get; set; } = null;

        /// <summary>Number of keys in the container.</summary>
        public long Keys { get; set; } = 0;

        /// <summary>Bytes the container's keys account for against the memory limit.</summary>
        public long AccountedBytes { get; set; } = 0;

        /// <summary>Keys by value type name, for example <c>Hash</c>.</summary>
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
        /// Instantiate an empty instance.
        /// </summary>
        public MemoryContainerUsage()
        {
        }

        #endregion
    }
}
