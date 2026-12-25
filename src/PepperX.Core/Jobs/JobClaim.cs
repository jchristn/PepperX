namespace PepperX.Core.Jobs
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;

    /// <summary>
    /// What lasts from a controller's claim of a job until it lets go of it.
    /// </summary>
    internal sealed class JobClaim : IAsyncDisposable
    {
        #region Internal-Members

        internal object? State { get; set; } = null;

        internal Func<long, long?, long, CancellationToken, Task>? Report { get; }

        internal Func<JobStepSave, CancellationToken, Task>? Save { get; }

        internal Func<JobStepContext, string, Task>? Checkpoint { get; }

        #endregion

        #region Constructors-and-Factories

        internal JobClaim(Func<long, long?, long, CancellationToken, Task>? report, Func<JobStepSave, CancellationToken, Task>? save, Func<JobStepContext, string, Task>? checkpoint)
        {
            Report = report;
            Save = save;
            Checkpoint = checkpoint;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Dispose the handler's state, if it can be.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            object? state = State;
            State = null;
            if (state is IAsyncDisposable asynchronous) await asynchronous.DisposeAsync().ConfigureAwait(false);
            else if (state is IDisposable disposable) disposable.Dispose();
        }

        #endregion
    }
}
