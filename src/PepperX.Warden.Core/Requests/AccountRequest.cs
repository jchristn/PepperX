namespace PepperX.Warden.Core.Requests
{
    /// <summary>
    /// Body of <c>PUT /v1.0/accounts</c> (create) and <c>PUT /v1.0/accounts/{accountGuid}</c> (update). On update a
    /// null field keeps its value.
    /// </summary>
    public class AccountRequest
    {
        /// <summary>
        /// Name; required on create.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Active flag; null keeps it (true on create).
        /// </summary>
        public bool? Active { get; set; } = null;
    }
}
