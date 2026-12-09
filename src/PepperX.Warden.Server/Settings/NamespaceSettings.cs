namespace PepperX.Warden.Server.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Frontend and backend container names (D2).
    /// </summary>
    public class NamespaceSettings
    {
        /// <summary>
        /// Prefix of every backend container name Warden creates in PepperX. Default <c>wx-</c>. 1 to 16 lowercase
        /// letters, digits, or hyphens.
        /// </summary>
        /// <exception cref="ArgumentException">The value is not 1 to 16 lowercase letters, digits, or hyphens.</exception>
        public string BackendPrefix
        {
            get
            {
                return _BackendPrefix;
            }
            set
            {
                if (String.IsNullOrEmpty(value) || value.Length > 16) throw new ArgumentException("BackendPrefix must be 1 to 16 characters.", nameof(BackendPrefix));
                foreach (char c in value)
                {
                    bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-';
                    if (!ok) throw new ArgumentException("BackendPrefix may contain only lowercase letters, digits, and hyphens.", nameof(BackendPrefix));
                }

                _BackendPrefix = value;
            }
        }

        /// <summary>
        /// RESP database indexes (<c>SELECT n</c>) each tenant can map to containers. Default 16, minimum 1,
        /// maximum 256.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 256.</exception>
        public int RespDatabasesPerTenant
        {
            get
            {
                return _RespDatabasesPerTenant;
            }
            set
            {
                if (value < 1 || value > 256) throw new ArgumentOutOfRangeException(nameof(RespDatabasesPerTenant), "RespDatabasesPerTenant must be between 1 and 256.");
                _RespDatabasesPerTenant = value;
            }
        }

        /// <summary>
        /// Frontend container names no tenant may create. Default empty. Never null.
        /// </summary>
        public List<string> ReservedNames
        {
            get
            {
                return _ReservedNames;
            }
            set
            {
                _ReservedNames = value ?? new List<string>();
            }
        }

        private string _BackendPrefix = "wx-";
        private int _RespDatabasesPerTenant = 16;
        private List<string> _ReservedNames = new List<string>();
    }
}
