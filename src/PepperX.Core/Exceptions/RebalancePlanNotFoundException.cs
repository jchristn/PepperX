namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// No rebalance plan has the identifier. Maps to HTTP 404.
    /// </summary>
    public class RebalancePlanNotFoundException : PepperXException
    {
        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="id">Identifier that was not found.</param>
        public RebalancePlanNotFoundException(string id)
            : base(ApiErrorEnum.NotFound, 404, "Rebalance plan '" + id + "' was not found. GET /v1.0/admin/storage/rebalance/plans lists them.")
        {
        }
    }
}
