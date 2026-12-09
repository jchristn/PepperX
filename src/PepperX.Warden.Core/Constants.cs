namespace PepperX.Warden.Core
{
    using System;
    using System.Reflection;

    /// <summary>
    /// Fixed structural values for PepperX.Warden: product identity, route paths, and header names. Tunable
    /// operational values belong in the settings classes. This type is thread-safe.
    /// </summary>
    public static class Constants
    {
        /// <summary>
        /// Product name.
        /// </summary>
        public const string ProductName = "PepperX.Warden";

        /// <summary>
        /// Liveness route, answered on the management port (and on the REST data port once W14 hosts it).
        /// </summary>
        public const string HealthPath = "/v1.0/api/health";

        /// <summary>
        /// Readiness route, answered on the management port (and on the REST data port once W14 hosts it).
        /// </summary>
        public const string ReadyPath = "/v1.0/api/ready";

        /// <summary>
        /// The PepperX node route Warden probes to decide whether a node is healthy.
        /// </summary>
        public const string NodeHealthPath = "/v1.0/api/health";

        /// <summary>
        /// JSON content type.
        /// </summary>
        public const string JsonContentType = "application/json";

        /// <summary>
        /// Product version, read from the assembly so it follows the single version in
        /// <c>src/Directory.Build.props</c>. Never null.
        /// </summary>
        public static string ProductVersion
        {
            get
            {
                Assembly assembly = typeof(Constants).Assembly;
                AssemblyInformationalVersionAttribute? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
                if (informational != null && !String.IsNullOrWhiteSpace(informational.InformationalVersion))
                {
                    string value = informational.InformationalVersion;
                    int plus = value.IndexOf('+');
                    return plus > 0 ? value.Substring(0, plus) : value;
                }

                Version? version = assembly.GetName().Version;
                return version != null ? version.ToString(3) : "0.0.0";
            }
        }
    }
}
