namespace PepperX.Core.Exceptions
{
    using System;

    /// <summary>
    /// A script reached a container or a key that it does not hold. This is an internal error: the script was classed as one that
    /// does not. Waiting for it instead could deadlock.
    /// </summary>
    public class ScriptIsolationException : InvalidOperationException
    {
        #region Public-Members

        /// <summary>
        /// The container that the script does not hold, or the one with the key.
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

        /// <summary>
        /// Instantiate for a script that holds only its declared keys and used another, or the whole container.
        /// </summary>
        /// <param name="containerId">The container.</param>
        /// <param name="command">The command, or null when it is not known. The key is not named, because it is data.</param>
        public ScriptIsolationException(string containerId, string? command)
            : base("The script" + (command == null ? String.Empty : "'s command " + command) + " used something in container '" + containerId + "' other than the keys that it declares; it must be classed as one that runs alone (Resp.Scripting.SharedPathEnabled = false avoids this).")
        {
            ContainerId = containerId ?? String.Empty;
        }

        #endregion
    }
}
