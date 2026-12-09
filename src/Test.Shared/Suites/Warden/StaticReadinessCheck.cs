namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// A readiness check with a fixed behavior: pass, fail, throw, or hang.
    /// </summary>
    public sealed class StaticReadinessCheck : IReadinessCheck
    {
        /// <summary>
        /// Name of the check.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// What the check does: <c>pass</c>, <c>fail</c>, <c>throw</c>, or <c>hang</c>.
        /// </summary>
        public string Behavior { get; }

        /// <summary>
        /// Instantiate the check.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="behavior">Behavior.</param>
        public StaticReadinessCheck(string name, string behavior)
        {
            Name = name;
            Behavior = behavior;
        }

        /// <summary>
        /// Run the check.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result.</returns>
        public async Task<ReadinessCheckResult> CheckAsync(CancellationToken token)
        {
            if (Behavior == "throw") throw new InvalidOperationException("boom");
            if (Behavior == "hang") await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            return new ReadinessCheckResult(Name, Behavior == "pass", Behavior);
        }
    }
}
