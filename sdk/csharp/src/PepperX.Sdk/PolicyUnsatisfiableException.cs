namespace PepperX.Sdk
{
    using System;
    using System.Text.Json;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when the storage nodes that exist cannot hold a protection policy (409). Retrying does not help: add storage
    /// nodes, or change the policy. The numbers come from the <c>Context</c> of the error and are null when the server sent
    /// none.
    /// </summary>
    public class PolicyUnsatisfiableException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// Name of the policy, or null.
        /// </summary>
        public string? PolicyName { get; } = null;

        /// <summary>
        /// What two shards of an extent must not share, or null.
        /// </summary>
        public FailureDomainLevelEnum? FailureDomainLevel { get; } = null;

        /// <summary>
        /// Zones, racks, or hosts that the policy needs, or null.
        /// </summary>
        public int? RequiredDomains { get; } = null;

        /// <summary>
        /// Zones, racks, or hosts that there are, or null.
        /// </summary>
        public int? AvailableDomains { get; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available. Its <c>Context</c> has the numbers.</param>
        public PolicyUnsatisfiableException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.PolicyUnsatisfiable, statusCode, message, body)
        {
            if (String.IsNullOrEmpty(body)) return;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body))
                {
                    if (document.RootElement.ValueKind != JsonValueKind.Object) return;
                    if (!document.RootElement.TryGetProperty("Context", out JsonElement context) || context.ValueKind != JsonValueKind.Object) return;
                    if (context.TryGetProperty("PolicyName", out JsonElement name) && name.ValueKind == JsonValueKind.String) PolicyName = name.GetString();
                    if (context.TryGetProperty("FailureDomainLevel", out JsonElement level) && level.ValueKind == JsonValueKind.String
                        && Enum.TryParse(level.GetString(), true, out FailureDomainLevelEnum parsed)) FailureDomainLevel = parsed;
                    RequiredDomains = ReadNumber(context, "RequiredDomains");
                    AvailableDomains = ReadNumber(context, "AvailableDomains");
                }
            }
            catch (JsonException)
            {
                // The body is not a typed error; the message is all there is.
            }
        }

        #endregion

        #region Private-Methods

        private static int? ReadNumber(JsonElement context, string name)
        {
            return context.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;
        }

        #endregion
    }
}
