namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// No protection policy has the identifier. Maps to HTTP 404.
    /// </summary>
    public class ProtectionPolicyNotFoundException : PepperXException
    {
        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="id">Identifier that was not found.</param>
        public ProtectionPolicyNotFoundException(string id)
            : base(ApiErrorEnum.NotFound, 404, "Protection policy '" + id + "' was not found. GET /v1.0/admin/storage/policies lists them.")
        {
        }
    }
}
