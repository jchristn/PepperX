namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Set operations on a caller's containers for the routes and tools that name several containers at once (W8.3,
    /// W10.2): fill an empty name list with what the caller may use, intersect a given one, find by frontend name, and
    /// join backend names for a node query. Shared by the REST and MCP surfaces. Stateless and thread-safe.
    /// </summary>
    public static class ContainerSelection
    {
        /// <summary>
        /// A backend name no container can have, sent as the only name of a node query when the caller selected no
        /// container: the node then answers what it answers for an empty selection (an empty page, or its own refusal,
        /// such as <c>NotSupportedInMode</c> for backups on a Memory-mode node) instead of Warden guessing.
        /// </summary>
        public const string NoMatchBackendName = "~warden-no-container~";

        /// <summary>
        /// The containers, of those permitted, that a name list selects: all of them when the list is null or empty,
        /// otherwise those named (each once, in list order). Names the caller may not use are ignored.
        /// </summary>
        /// <param name="permitted">The containers the caller may use.</param>
        /// <param name="names">Frontend names, or null.</param>
        /// <returns>The selection. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="permitted"/> is null.</exception>
        public static List<FrontendContainer> Select(List<FrontendContainer> permitted, List<string>? names)
        {
            ArgumentNullException.ThrowIfNull(permitted);
            if (names == null || names.Count == 0) return permitted;
            Dictionary<string, FrontendContainer> byName = new Dictionary<string, FrontendContainer>(StringComparer.Ordinal);
            foreach (FrontendContainer container in permitted) byName[container.Name] = container;
            List<FrontendContainer> selected = new List<FrontendContainer>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in names)
            {
                FrontendContainer? container;
                if (seen.Add(name) && byName.TryGetValue(name, out container)) selected.Add(container);
            }

            return selected;
        }

        /// <summary>
        /// Find a container by frontend name.
        /// </summary>
        /// <param name="containers">Candidates.</param>
        /// <param name="name">Frontend name.</param>
        /// <returns>The container, or null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containers"/> is null.</exception>
        public static FrontendContainer? Find(List<FrontendContainer> containers, string name)
        {
            ArgumentNullException.ThrowIfNull(containers);
            foreach (FrontendContainer container in containers)
            {
                if (String.Equals(container.Name, name, StringComparison.Ordinal)) return container;
            }

            return null;
        }

        /// <summary>
        /// Backend names joined with commas, for a node query parameter.
        /// </summary>
        /// <param name="containers">Containers.</param>
        /// <returns>The joined names. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containers"/> is null.</exception>
        public static string JoinBackendNames(List<FrontendContainer> containers)
        {
            ArgumentNullException.ThrowIfNull(containers);
            StringBuilder sb = new StringBuilder();
            foreach (FrontendContainer container in containers)
            {
                if (sb.Length > 0) sb.Append(',');
                sb.Append(container.BackendName);
            }

            return sb.ToString();
        }
    }
}
