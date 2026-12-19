namespace PepperX.Core.Helpers
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Joins the small database statements of concurrent callers. What arrives while a batch runs goes out together in the next one,
    /// so a single caller waits for nothing and many callers share round trips.
    /// </summary>
    /// <typeparam name="TItem">One request.</typeparam>
    /// <typeparam name="TResult">Its answer.</typeparam>
    internal sealed class BatchQueue<TItem, TResult>
    {
        private readonly Func<IReadOnlyList<TItem>, Task<IReadOnlyList<TResult>>> _Run;
        private readonly int _MaxItems;
        private readonly int _MaxRunners;
        private readonly Queue<KeyValuePair<TItem, TaskCompletionSource<TResult>>> _Waiting = new Queue<KeyValuePair<TItem, TaskCompletionSource<TResult>>>();
        private int _Runners = 0;

        internal BatchQueue(Func<IReadOnlyList<TItem>, Task<IReadOnlyList<TResult>>> run, int maxItems, int maxRunners)
        {
            _Run = run;
            _MaxItems = maxItems;
            _MaxRunners = maxRunners;
        }

        internal Task<TResult> AddAsync(TItem item)
        {
            TaskCompletionSource<TResult> done = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_Waiting)
            {
                _Waiting.Enqueue(new KeyValuePair<TItem, TaskCompletionSource<TResult>>(item, done));
                if (_Runners >= _MaxRunners) return done.Task;
                _Runners++;
            }
            // A batch serves several callers, so it runs outside the trace and the locals of the one that started it.
            using (ExecutionContext.SuppressFlow())
            {
                _ = Task.Run(RunAsync);
            }
            return done.Task;
        }

        private async Task RunAsync()
        {
            while (true)
            {
                List<KeyValuePair<TItem, TaskCompletionSource<TResult>>> batch = new List<KeyValuePair<TItem, TaskCompletionSource<TResult>>>();
                lock (_Waiting)
                {
                    while (batch.Count < _MaxItems && _Waiting.Count > 0) batch.Add(_Waiting.Dequeue());
                    if (batch.Count == 0)
                    {
                        _Runners--;
                        return;
                    }
                }
                if (!await TryRunAsync(batch, batch.Count == 1).ConfigureAwait(false))
                {
                    // One of them may be the reason. The others must not fail with it.
                    foreach (KeyValuePair<TItem, TaskCompletionSource<TResult>> item in batch)
                    {
                        await TryRunAsync(new List<KeyValuePair<TItem, TaskCompletionSource<TResult>>> { item }, true).ConfigureAwait(false);
                    }
                }
            }
        }

        private async Task<bool> TryRunAsync(List<KeyValuePair<TItem, TaskCompletionSource<TResult>>> batch, bool final)
        {
            try
            {
                IReadOnlyList<TResult> results = await _Run(batch.ConvertAll(item => item.Key)).ConfigureAwait(false);
                for (int i = 0; i < batch.Count; i++) batch[i].Value.TrySetResult(results[i]);
                return true;
            }
            catch (Exception ex)
            {
                if (!final) return false;
                foreach (KeyValuePair<TItem, TaskCompletionSource<TResult>> item in batch) item.Value.TrySetException(ex);
                return true;
            }
        }
    }
}
