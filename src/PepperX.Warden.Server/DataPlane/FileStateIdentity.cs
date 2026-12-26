namespace PepperX.Warden.Server.DataPlane
{
    using System;

    /// <summary>
    /// The name of a file server of Warden on the nodes, and the secret that proves it owns the name.
    /// </summary>
    internal sealed class FileStateIdentity
    {
        /// <summary>
        /// Instance ID.
        /// </summary>
        public string InstanceId { get; }

        /// <summary>
        /// Secret. Never logged.
        /// </summary>
        public string Secret { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="instanceId">Instance ID.</param>
        /// <param name="secret">Secret.</param>
        public FileStateIdentity(string instanceId, string secret)
        {
            ArgumentException.ThrowIfNullOrEmpty(instanceId);
            ArgumentException.ThrowIfNullOrEmpty(secret);
            InstanceId = instanceId;
            Secret = secret;
        }
    }
}
