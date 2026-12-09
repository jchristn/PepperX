namespace PepperX.Warden.Core.Security
{
    using System;

    /// <summary>
    /// An authorization version counter moved (W5.8).
    /// </summary>
    public class AuthzVersionChangedEventArgs : EventArgs
    {
        /// <summary>
        /// Scope: a tenant ID or <c>_global</c>. Never null.
        /// </summary>
        public string Scope { get; }

        /// <summary>
        /// The new value.
        /// </summary>
        public long Version { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="scope">Scope.</param>
        /// <param name="version">New value.</param>
        /// <exception cref="ArgumentException"><paramref name="scope"/> is null or empty.</exception>
        public AuthzVersionChangedEventArgs(string scope, long version)
        {
            ArgumentException.ThrowIfNullOrEmpty(scope);
            Scope = scope;
            Version = version;
        }
    }
}
