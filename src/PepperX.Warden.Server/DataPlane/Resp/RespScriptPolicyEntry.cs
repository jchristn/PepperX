namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using PepperX.Warden.Server.Settings;

    /// <summary>
    /// One cached <see cref="RespScriptPolicy"/> with what it was built from. Immutable and thread-safe.
    /// </summary>
    internal sealed class RespScriptPolicyEntry
    {
        /// <summary>
        /// The policy.
        /// </summary>
        internal RespScriptPolicy Policy { get; }

        /// <summary>
        /// The tenant's authorization generation read before the build.
        /// </summary>
        internal long Generation { get; }

        /// <summary>
        /// The settings used.
        /// </summary>
        internal ScriptingSettings Settings { get; }

        /// <summary>
        /// When the entry stops being used (UTC).
        /// </summary>
        internal DateTime ExpiresUtc { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="policy">Policy.</param>
        /// <param name="generation">Generation.</param>
        /// <param name="settings">Settings.</param>
        /// <param name="expiresUtc">Expiry.</param>
        internal RespScriptPolicyEntry(RespScriptPolicy policy, long generation, ScriptingSettings settings, DateTime expiresUtc)
        {
            Policy = policy;
            Generation = generation;
            Settings = settings;
            ExpiresUtc = expiresUtc;
        }
    }
}
