namespace PepperX.Warden.Server.DataPlane.S3
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The S3 routes whose request bodies the edge buffers for the decision hook (Switchboard's
    /// <c>Hooks.DecisionBodyRoutes</c>): only <c>POST /{bucket}</c>, which is <c>DeleteObjects</c> (the only bucket-level
    /// <c>POST</c> PepperX implements), so Warden can see whether an entry names a version ID (V13.2 in
    /// <c>S3_VERSIONING_PLAN.md</c>), and <c>POST /</c>, which is <c>DeleteObjects</c> on a virtual-hosted request (S17).
    /// Object bodies keep streaming. Thread-safe.
    /// </summary>
    public static class S3BodyRoutes
    {
        /// <summary>
        /// Build the route table, keyed by HTTP method.
        /// </summary>
        /// <returns>The routes. Never null.</returns>
        public static Dictionary<string, List<string>> Build()
        {
            Dictionary<string, List<string>> routes = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            routes["POST"] = new List<string> { "/", "/{bucket}" };
            return routes;
        }
    }
}
