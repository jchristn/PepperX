namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A key a transaction watches: the transaction runs only if the key still has <see cref="Version"/>.
    /// </summary>
    public class TransactionWatch
    {
        #region Public-Members

        /// <summary>The watched key.</summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The version the key must still have, from <see cref="ObjectMetadata.Version"/>,
        /// <see cref="ValueReadResult.Version"/>, or the <c>x-pepperx-version</c> header. Zero means the key must
        /// still not exist.
        /// </summary>
        public long Version { get; set; } = 0;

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
        /// <param name="key">The watched key.</param>
        /// <param name="version">The version the key must still have; zero for a key that must not exist.</param>
        public TransactionWatch(string key, long version)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
            Version = version;
        }

        #endregion
    }
}
