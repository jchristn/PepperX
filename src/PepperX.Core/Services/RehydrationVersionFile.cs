namespace PepperX.Core.Services
{
    using System;
    using PepperX.Core.Storage.Format;

    /// <summary>
    /// A string extent file of a versioned container whose row is missing, held by <see cref="RehydrationService"/>
    /// until every file of its key is known, so the key's versions are rebuilt in order (V5.4).
    /// </summary>
    internal sealed class RehydrationVersionFile
    {
        #region Internal-Members

        internal ExtentHeader Header { get; }

        internal string Location { get; }

        internal DateTime? ExpiresUtc { get; }

        #endregion

        #region Constructors-and-Factories

        internal RehydrationVersionFile(ExtentHeader header, string location, DateTime? expiresUtc)
        {
            Header = header ?? throw new ArgumentNullException(nameof(header));
            Location = location ?? throw new ArgumentNullException(nameof(location));
            ExpiresUtc = expiresUtc;
        }

        #endregion
    }
}
