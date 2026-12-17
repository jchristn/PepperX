namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The function libraries of one script scope, as they are kept beside the extents and in backups. A metadata rebuild reads
    /// them back, because nothing else on the extent volume holds them.
    /// </summary>
    public class FunctionLibraryManifest
    {
        #region Public-Members

        /// <summary>
        /// Script scope. The empty one is the server's own. Never null.
        /// </summary>
        public string Scope
        {
            get
            {
                return _Scope;
            }
            set
            {
                _Scope = value ?? String.Empty;
            }
        }

        /// <summary>
        /// Epoch of the scope. Default: 0. Minimum: 0.
        /// </summary>
        public long Epoch
        {
            get
            {
                return _Epoch;
            }
            set
            {
                ArgumentOutOfRangeException.ThrowIfNegative(value, nameof(Epoch));
                _Epoch = value;
            }
        }

        /// <summary>
        /// Libraries. Never null.
        /// </summary>
        public List<FunctionLibraryRecord> Libraries
        {
            get
            {
                return _Libraries;
            }
            set
            {
                _Libraries = value ?? new List<FunctionLibraryRecord>();
            }
        }

        #endregion

        #region Private-Members

        private string _Scope = String.Empty;
        private long _Epoch = 0;
        private List<FunctionLibraryRecord> _Libraries = new List<FunctionLibraryRecord>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FunctionLibraryManifest()
        {
        }

        #endregion
    }
}
