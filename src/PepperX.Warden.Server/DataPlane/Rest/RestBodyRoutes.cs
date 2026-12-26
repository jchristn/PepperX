namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The REST routes whose request bodies the decision hook buffers (W8.1): Warden classifies <c>/command</c> and
    /// <c>/transaction</c> from the payload and rewrites container names in container create, the enumerate routes, the
    /// backup bodies, snapshot restores, and clones, and audits what a release of open files and locks names. Every other body (object uploads, multipart parts) streams untouched. Stateless.
    /// </summary>
    public static class RestBodyRoutes
    {
        /// <summary>
        /// Build the routes, keyed by HTTP method, in Switchboard's endpoint route syntax.
        /// </summary>
        /// <returns>A new dictionary. Never null.</returns>
        public static Dictionary<string, List<string>> Build()
        {
            Dictionary<string, List<string>> routes = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            routes["PUT"] = new List<string>
            {
                "/v1.0/containers",
                "/v1.0/containers/{container}/resp-index",
                "/v1.0/containers/{container}/protection"
            };
            routes["POST"] = new List<string>
            {
                "/v1.0/containers/enumerate",
                "/v1.0/containers/{container}/objects/enumerate",
                "/v1.0/containers/{container}/versions/enumerate",
                "/v1.0/objects/enumerate",
                "/v1.0/containers/{container}/command",
                "/v1.0/containers/{container}/transaction",
                "/v1.0/backups",
                "/v1.0/backups/enumerate",
                "/v1.0/backups/{id}/restore",
                "/v1.0/containers/{container}/snapshots/{snapshot}/restore",
                "/v1.0/containers/{container}/snapshots/enumerate",
                "/v1.0/containers/{container}/snapshots/{snapshot}/objects/enumerate",
                "/v1.0/containers/{container}/snapshot-schedules/enumerate",
                "/v1.0/snapshots/enumerate",
                "/v1.0/containers/{container}/snapshots/{snapshot}/clone",
                "/v1.0/containers/{container}/clone",
                "/v1.0/containers/{container}/fs/rename",
                "/v1.0/admin/files/holds/release"
            };
            return routes;
        }

        /// <summary>
        /// Whether a classified request type is one whose body is buffered.
        /// </summary>
        /// <param name="requestType">Request type from the operation scope map.</param>
        /// <returns>True when the decision hook sees the body.</returns>
        public static bool IsBuffered(string? requestType)
        {
            switch (requestType)
            {
                case "ContainerCreate":
                case "ContainerUpdateRespIndex":
                case "ContainerProtectionUpdate":
                case "ContainerEnumerate":
                case "ObjectEnumerate":
                case "ObjectVersionEnumerate":
                case "SearchEnumerate":
                case "Command":
                case "Transaction":
                case "BackupCreate":
                case "BackupEnumerate":
                case "BackupRestore":
                case "SnapshotRestore":
                case "CloneFromSnapshot":
                case "CloneFromContainer":
                case "FileRename":
                case "FileHoldRelease":
                    return true;
                default:
                    return false;
            }
        }
    }
}
