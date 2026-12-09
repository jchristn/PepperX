namespace PepperX.Warden.Core.Services
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// One condition Warden must meet before it accepts traffic: a reachable database, a healthy node, a reachable
    /// shared state store. Implementations must be thread-safe and must not throw; a failure is a result with
    /// <see cref="ReadinessCheckResult.Ready"/> false.
    /// </summary>
    public interface IReadinessCheck
    {
        /// <summary>
        /// Short, stable name of the check, reported in the readiness response (for example <c>nodes</c>).
        /// </summary>
        string Name { get; }

        /// <summary>
        /// Run the check.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result. Never null.</returns>
        Task<ReadinessCheckResult> CheckAsync(CancellationToken token);
    }
}
