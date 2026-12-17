namespace ScriptMatrix
{
    using System;
    using System.Linq;
    using System.Threading.Tasks;
    using Medallion.Threading.Redis;
    using StackExchange.Redis;

    /// <summary>
    /// DistributedLock.Redis: lock, reader-writer lock, and semaphore, with the owners on two connections.
    /// </summary>
    public sealed class LockChecks
    {
        private readonly IDatabase _First;
        private readonly IDatabase _Second;
        private readonly string _Prefix = "dl" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":";

        /// <summary>
        /// Checks on two connections.
        /// </summary>
        /// <param name="first">First connection.</param>
        /// <param name="second">Second connection, to the other node when there is one.</param>
        public LockChecks(ConnectionMultiplexer first, ConnectionMultiplexer second)
        {
            if (first == null) throw new ArgumentNullException(nameof(first));
            if (second == null) throw new ArgumentNullException(nameof(second));
            _First = first.GetDatabase();
            _Second = second.GetDatabase();
        }

        /// <summary>
        /// Run the checks.
        /// </summary>
        /// <param name="runner">Runner.</param>
        /// <returns>Task.</returns>
        public async Task RunAsync(CheckRunner runner)
        {
            await runner.RunAsync("DistributedLock.Redis: lock, refuse, extend, release", LockAsync).ConfigureAwait(false);
            await runner.RunAsync("DistributedLock.Redis: a counter under contention", ContentionAsync).ConfigureAwait(false);
            await runner.RunAsync("DistributedLock.Redis: reader-writer lock", ReaderWriterAsync).ConfigureAwait(false);
            await runner.RunAsync("DistributedLock.Redis: semaphore", SemaphoreAsync).ConfigureAwait(false);
        }

        private async Task LockAsync()
        {
            // A short expiry and extension cadence, so that the extension script runs while the lock is held.
            RedisDistributedLock mine = new RedisDistributedLock(_Prefix + "lock", _First, o => o.Expiry(TimeSpan.FromSeconds(3)).ExtensionCadence(TimeSpan.FromMilliseconds(500)).MinValidityTime(TimeSpan.FromSeconds(2)));
            RedisDistributedLock theirs = new RedisDistributedLock(_Prefix + "lock", _Second);
            await using (RedisDistributedLockHandle handle = await mine.AcquireAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false))
            {
                CheckRunner.Same(true, await theirs.TryAcquireAsync().ConfigureAwait(false) == null, "a held lock is refused");
                await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                CheckRunner.Same(false, handle.HandleLostToken.IsCancellationRequested, "still held after the first expiry");
                CheckRunner.Same(true, await theirs.TryAcquireAsync().ConfigureAwait(false) == null, "extended");
            }
            await using (RedisDistributedLockHandle? next = await theirs.TryAcquireAsync().ConfigureAwait(false))
            {
                CheckRunner.Same(false, next == null, "free after the release");
            }
        }

        private async Task ContentionAsync()
        {
            RedisKey key = _Prefix + "count";
            await Task.WhenAll(Enumerable.Range(0, 20).Select(i => IncrementAsync(i % 2 == 0 ? _First : _Second, key))).ConfigureAwait(false);
            CheckRunner.Same(20, (int)await _First.StringGetAsync(key).ConfigureAwait(false), "the counter");
            await _First.KeyDeleteAsync(key).ConfigureAwait(false);
        }

        private async Task IncrementAsync(IDatabase database, RedisKey key)
        {
            RedisDistributedLock guard = new RedisDistributedLock(_Prefix + "guard", database, o => o.BusyWaitSleepTime(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(50)));
            await using (await guard.AcquireAsync(TimeSpan.FromSeconds(50)).ConfigureAwait(false))
            {
                int value = (int)await database.StringGetAsync(key).ConfigureAwait(false);
                await database.StringSetAsync(key, value + 1).ConfigureAwait(false);
            }
        }

        private async Task ReaderWriterAsync()
        {
            RedisDistributedReaderWriterLock mine = new RedisDistributedReaderWriterLock(_Prefix + "rw", _First);
            RedisDistributedReaderWriterLock theirs = new RedisDistributedReaderWriterLock(_Prefix + "rw", _Second);
            await using (await mine.AcquireReadLockAsync().ConfigureAwait(false))
            await using (RedisDistributedReaderWriterLockHandle? second = await theirs.TryAcquireReadLockAsync().ConfigureAwait(false))
            {
                CheckRunner.Same(false, second == null, "two readers");
                CheckRunner.Same(true, await theirs.TryAcquireWriteLockAsync().ConfigureAwait(false) == null, "no writer beside readers");
            }
            await using (await theirs.AcquireWriteLockAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false))
            {
                CheckRunner.Same(true, await mine.TryAcquireReadLockAsync().ConfigureAwait(false) == null, "no reader beside a writer");
            }
        }

        private async Task SemaphoreAsync()
        {
            RedisDistributedSemaphore mine = new RedisDistributedSemaphore(_Prefix + "sem", 2, _First);
            RedisDistributedSemaphore theirs = new RedisDistributedSemaphore(_Prefix + "sem", 2, _Second);
            await using (await mine.AcquireAsync().ConfigureAwait(false))
            {
                await using (RedisDistributedSemaphoreHandle? second = await theirs.TryAcquireAsync().ConfigureAwait(false))
                {
                    CheckRunner.Same(false, second == null, "two tickets");
                    CheckRunner.Same(true, await theirs.TryAcquireAsync().ConfigureAwait(false) == null, "no third ticket");
                }
                await using (RedisDistributedSemaphoreHandle? third = await theirs.TryAcquireAsync().ConfigureAwait(false))
                {
                    CheckRunner.Same(false, third == null, "free after the release");
                }
            }
        }
    }
}
