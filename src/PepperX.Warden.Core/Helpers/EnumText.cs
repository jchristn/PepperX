namespace PepperX.Warden.Core.Helpers
{
    using System;
    using System.Text.Json;

    /// <summary>
    /// An enum value as Warden writes it into JSON: camelCase, the same as the serializer's enum converter writes typed
    /// enum properties (<c>permit</c>, <c>tenant</c>, <c>bearerToken</c>). Use it wherever a response or record carries an
    /// enum in a string field. Thread-safe; stateless.
    /// </summary>
    public static class EnumText
    {
        /// <summary>
        /// The camelCase name of an enum value.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>The name. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
        public static string Of(Enum value)
        {
            ArgumentNullException.ThrowIfNull(value);
            return JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
        }

        /// <summary>
        /// The camelCase name of an enum value, or null.
        /// </summary>
        /// <param name="value">Value, or null.</param>
        /// <returns>The name, or null.</returns>
        public static string? OfNullable(Enum? value)
        {
            return value == null ? null : Of(value);
        }

        /// <summary>
        /// A permission as Warden names it everywhere (denials, audit records, RESP errors, OpenAPI):
        /// <c>resourceType:operationType</c>, camelCase, for example <c>tenant:admin</c>.
        /// </summary>
        /// <param name="resourceType">Resource type.</param>
        /// <param name="operationType">Operation type.</param>
        /// <returns>The text. Never null.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static string Permission(Enum resourceType, Enum operationType)
        {
            return Of(resourceType) + ":" + Of(operationType);
        }
    }
}
