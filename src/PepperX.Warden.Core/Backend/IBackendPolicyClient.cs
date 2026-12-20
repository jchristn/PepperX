namespace PepperX.Warden.Core.Backend
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;

    /// <summary>
    /// Reads the protection policies of PepperX.
    /// </summary>
    public interface IBackendPolicyClient
    {
        /// <summary>
        /// Every protection policy.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The policies. Never null.</returns>
        /// <exception cref="BackendUnavailableException">PepperX did not answer, or not with a list.</exception>
        Task<List<ProtectionPolicy>> ListPoliciesAsync(CancellationToken token = default);
    }
}
