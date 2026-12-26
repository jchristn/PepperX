namespace Test.Shared
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;

    /// <summary>
    /// Stops a controller's job host dead at a named point of a step, as a killed process stops: nothing after the point runs, no
    /// cleanup, no renewal. <see cref="Revive"/> then lets the frozen step go on, as a process that was only paused does, so that a
    /// test can show it changes nothing after another controller took the job over.
    /// </summary>
    public sealed class JobKiller
    {
        #region Public-Members

        /// <summary>
        /// The job in hand when the host died.
        /// </summary>
        public Job? Job { get; private set; } = null;

        #endregion

        #region Private-Members

        private readonly JobHostService _Host;
        private readonly string _Point;
        private readonly int _Occurrence;
        private readonly TaskCompletionSource _Dead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _Revived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _Seen = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate, and arm the host.
        /// </summary>
        /// <param name="host">Job host to kill.</param>
        /// <param name="point">Checkpoint name.</param>
        /// <param name="occurrence">Which time the point is reached, from 1.</param>
        public JobKiller(JobHostService host, string point, int occurrence = 1)
        {
            _Host = host ?? throw new ArgumentNullException(nameof(host));
            _Point = point ?? throw new ArgumentNullException(nameof(point));
            _Occurrence = occurrence;
            _Host.Checkpoint = OnCheckpointAsync;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Wait until the host is dead.
        /// </summary>
        /// <param name="work">The call whose job dies; when it ends first, the point was never reached.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task WaitDeadAsync(Task work, CancellationToken token)
        {
            await Task.WhenAny(_Dead.Task, work).WaitAsync(token).ConfigureAwait(false);
            if (_Dead.Task.IsCompleted) return;
            await work.ConfigureAwait(false);
            throw new InvalidOperationException("The job ended without reaching '" + _Point + "' " + _Occurrence + " time(s).");
        }

        /// <summary>
        /// Let the frozen step go on.
        /// </summary>
        public void Revive()
        {
            _Revived.TrySetResult();
        }

        #endregion

        #region Private-Methods

        private async Task OnCheckpointAsync(JobStepContext context, string point)
        {
            if (!String.Equals(point, _Point, StringComparison.Ordinal) || Interlocked.Increment(ref _Seen) != _Occurrence) return;
            Job = context.Job;
            _Host.Kill();
            _Dead.TrySetResult();
            await _Revived.Task.ConfigureAwait(false);
        }

        #endregion
    }
}
