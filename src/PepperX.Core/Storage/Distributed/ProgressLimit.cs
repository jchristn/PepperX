namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Threading;

    /// <summary>
    /// Cancels work that makes no progress for a while, however long the work takes as a whole.
    /// </summary>
    internal sealed class ProgressLimit : IDisposable
    {
        internal CancellationToken Token => _Source.Token;

        private readonly CancellationTokenSource _Source;
        private readonly int _TimeoutMs;

        internal ProgressLimit(int timeoutMs, CancellationToken token)
        {
            _TimeoutMs = timeoutMs;
            _Source = CancellationTokenSource.CreateLinkedTokenSource(token);
            _Source.CancelAfter(timeoutMs);
        }

        internal void Progressed()
        {
            _Source.CancelAfter(_TimeoutMs);
        }

        public void Dispose()
        {
            _Source.Dispose();
        }
    }
}
