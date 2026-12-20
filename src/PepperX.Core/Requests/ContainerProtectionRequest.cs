namespace PepperX.Core.Requests
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// How a container should be protected. It replaces what was set before.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class ContainerProtectionRequest
    {
        /// <summary>
        /// Policy, or null to follow the default policy.
        /// </summary>
        public string? PolicyId { get; set; } = null;

        /// <summary>
        /// Accept policies whose copies may all be in RAM, where a restart loses them.
        /// </summary>
        public bool Volatile { get; set; } = false;

        /// <summary>
        /// Also rewrite the objects that are there.
        /// </summary>
        public bool Reprotect { get; set; } = false;
    }
}
