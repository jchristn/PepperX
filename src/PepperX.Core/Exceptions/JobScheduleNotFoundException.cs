namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// No schedule has the identifier or name. Maps to HTTP 404.
    /// </summary>
    public class JobScheduleNotFoundException : PepperXException
    {
        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="id">Identifier or name that was not found.</param>
        public JobScheduleNotFoundException(string id)
            : base(ApiErrorEnum.NotFound, 404, "Schedule '" + id + "' was not found. GET /v1.0/admin/jobs/schedules lists them.")
        {
        }
    }
}
