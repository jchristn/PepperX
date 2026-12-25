namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// No job has the identifier. Maps to HTTP 404.
    /// </summary>
    public class JobNotFoundException : PepperXException
    {
        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="id">Identifier that was not found.</param>
        public JobNotFoundException(string id)
            : base(ApiErrorEnum.NotFound, 404, "Job '" + id + "' was not found. GET /v1.0/admin/jobs lists them; a finished job is kept for Jobs.RetentionHours.")
        {
        }
    }
}
