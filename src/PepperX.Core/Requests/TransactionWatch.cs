namespace PepperX.Core.Requests
{
    using System;

    /// <summary>
    /// A watched key of a transaction (D10): the transaction runs only when the key still has
    /// <see cref="Version"/>, checked inside the transaction's locks.
    /// </summary>
    public class TransactionWatch
    {
        #region Public-Members

        /// <summary>
        /// Key, in the transaction's container.
        /// </summary>
        public string? Key { get; set; } = null;

        /// <summary>
        /// The version read earlier: <c>x-pepperx-version</c> on a REST read or head, <c>Version</c> in metadata or
        /// in a write result. <c>0</c> means the key did not exist, so the transaction runs only if it still does
        /// not.
        /// </summary>
        public long Version
        {
            get
            {
                return _Version;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(Version), "Version must be zero or greater.");
                _Version = value;
            }
        }

        #endregion

        #region Private-Members

        private long _Version = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty watch.
        /// </summary>
        public TransactionWatch()
        {
        }

        /// <summary>
        /// Instantiate a watch.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="version">Version read earlier, or 0 for a key that did not exist.</param>
        public TransactionWatch(string key, long version)
        {
            Key = key;
            Version = version;
        }

        #endregion
    }
}
