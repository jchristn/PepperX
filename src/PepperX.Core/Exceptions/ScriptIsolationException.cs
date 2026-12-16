namespace PepperX.Core.Exceptions
{
    using System;

    /// <summary>
    /// A script reached a container it does not hold. This is an internal error: the script was classed as one that stays in
    /// its database. Waiting for the other container instead could deadlock.
    /// </summary>
    public class ScriptIsolationException : InvalidOperationException
    {
        #region Public-Members

        /// <summary>
        /// The container the script does not hold.
        /// </summary>
        public string ContainerId { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="containerId">The container the script does not hold.</param>
        public ScriptIsolationException(string containerId)
            : base("The script reached container '" + containerId + "', which it does not hold; it must be classed as reaching other databases.")
        {
            ContainerId = containerId ?? String.Empty;
        }

        #endregion
    }
}
