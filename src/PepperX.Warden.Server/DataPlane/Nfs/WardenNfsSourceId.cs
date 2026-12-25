namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Globalization;

    /// <summary>
    /// The source identifiers Warden's NFS frontend gives OpenNFS: <c>p:</c> for the pseudo root, and
    /// <c>o:{containerId}:{objectId}</c> for an object of a frontend container, where object ID 0 is the container's root
    /// folder.
    /// </summary>
    public sealed class WardenNfsSourceId
    {
        /// <summary>
        /// Prefix of an object's identifier.
        /// </summary>
        public const string ObjectPrefix = "o:";

        /// <summary>
        /// The pseudo root's identifier.
        /// </summary>
        public const string PseudoRoot = "p:";

        /// <summary>
        /// Whether this is the pseudo root.
        /// </summary>
        public bool IsPseudo { get; }

        /// <summary>
        /// Frontend container ID; empty for the pseudo root.
        /// </summary>
        public string ContainerId { get; }

        /// <summary>
        /// Object ID; 0 for a container's root folder and for the pseudo root.
        /// </summary>
        public long ObjectId { get; }

        /// <summary>
        /// Whether this names a container's root folder.
        /// </summary>
        public bool IsContainerRoot
        {
            get
            {
                return !IsPseudo && ObjectId == 0;
            }
        }

        private WardenNfsSourceId(bool pseudo, string containerId, long objectId)
        {
            IsPseudo = pseudo;
            ContainerId = containerId;
            ObjectId = objectId;
        }

        /// <summary>
        /// The identifier of an object.
        /// </summary>
        /// <param name="containerId">Frontend container ID.</param>
        /// <param name="objectId">Object ID, or 0 for the root folder.</param>
        /// <returns>Identifier.</returns>
        public static string ForObject(string containerId, long objectId)
        {
            return ObjectPrefix + containerId + ":" + Math.Max(0, objectId).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Parse an identifier.
        /// </summary>
        /// <param name="text">Identifier.</param>
        /// <param name="id">Parsed identifier.</param>
        /// <returns>True when the text is an identifier this frontend issues.</returns>
        public static bool TryParse(string? text, out WardenNfsSourceId id)
        {
            id = new WardenNfsSourceId(true, String.Empty, 0);
            if (String.IsNullOrEmpty(text)) return false;
            if (String.Equals(text, PseudoRoot, StringComparison.Ordinal)) return true;
            if (!text.StartsWith(ObjectPrefix, StringComparison.Ordinal)) return false;
            int separator = text.LastIndexOf(':');
            if (separator <= ObjectPrefix.Length) return false;
            string containerId = text.Substring(ObjectPrefix.Length, separator - ObjectPrefix.Length);
            if (!Int64.TryParse(text.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out long objectId) || objectId < 0) return false;
            id = new WardenNfsSourceId(false, containerId, objectId);
            return true;
        }
    }
}
