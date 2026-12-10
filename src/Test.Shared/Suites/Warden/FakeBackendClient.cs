namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// An in-memory PepperX node for the namespace flows: a set of container names, call counters, and knobs that make
    /// the next calls conflict, fail, or go unanswered (optionally after taking effect).
    /// </summary>
    public sealed class FakeBackendClient : IBackendContainerClient
    {
        /// <summary>
        /// Containers on the fake node, by name.
        /// </summary>
        public ConcurrentDictionary<string, DateTime> Containers { get; } = new ConcurrentDictionary<string, DateTime>(StringComparer.Ordinal);

        /// <summary>
        /// Objects written with <see cref="PutObjectAsync"/>, keyed by backend name, a slash, and the key; the value is
        /// the content type, a newline, and the UTF-8 body.
        /// </summary>
        public ConcurrentDictionary<string, string> Objects { get; } = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// When true, every object write is unanswered and changes nothing (containers still work).
        /// </summary>
        public bool ObjectsUnreachable { get; set; } = false;

        /// <summary>
        /// Containers that refuse a delete without force (not empty).
        /// </summary>
        public ConcurrentDictionary<string, bool> NotEmpty { get; } = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);

        /// <summary>
        /// Outcomes forced on the next create calls, in order. <see cref="BackendOutcomeEnum.Unavailable"/> here means
        /// "created, but the answer was lost"; use <see cref="Unreachable"/> for a node that does nothing.
        /// </summary>
        public ConcurrentQueue<BackendOutcomeEnum> NextCreate { get; } = new ConcurrentQueue<BackendOutcomeEnum>();

        /// <summary>
        /// Outcomes forced on the next delete calls, in order (<see cref="BackendOutcomeEnum.Unavailable"/>: deleted, but
        /// the answer was lost).
        /// </summary>
        public ConcurrentQueue<BackendOutcomeEnum> NextDelete { get; } = new ConcurrentQueue<BackendOutcomeEnum>();

        /// <summary>
        /// When true, every call is unanswered and changes nothing.
        /// </summary>
        public bool Unreachable { get; set; } = false;

        /// <summary>
        /// Delay added to each create, so concurrent creates overlap.
        /// </summary>
        public TimeSpan CreateDelay { get; set; } = TimeSpan.Zero;

        /// <summary>
        /// Body of the last create.
        /// </summary>
        public string? LastCreateBody { get; private set; } = null;

        /// <summary>
        /// Create calls received.
        /// </summary>
        public int CreateCalls
        {
            get
            {
                return _CreateCalls;
            }
        }

        /// <summary>
        /// Delete calls received.
        /// </summary>
        public int DeleteCalls
        {
            get
            {
                return _DeleteCalls;
            }
        }

        private int _CreateCalls = 0;
        private int _DeleteCalls = 0;

        /// <inheritdoc />
        public async Task<BackendResult> CreateAsync(string backendName, string? body, CancellationToken token = default)
        {
            Interlocked.Increment(ref _CreateCalls);
            if (CreateDelay > TimeSpan.Zero) await Task.Delay(CreateDelay, token).ConfigureAwait(false);
            if (Unreachable) return BackendResult.Unreachable("unreachable");
            LastCreateBody = RestBackendContainerClient.BuildCreateBody(backendName, body);
            BackendOutcomeEnum forced;
            if (NextCreate.TryDequeue(out forced))
            {
                if (forced == BackendOutcomeEnum.Conflict) return new BackendResult(BackendOutcomeEnum.Conflict, 409, "{\"Error\":\"Conflict\"}");
                if (forced == BackendOutcomeEnum.Rejected) return new BackendResult(BackendOutcomeEnum.Rejected, 400, "{\"Error\":\"BadRequest\"}");
                if (forced == BackendOutcomeEnum.Unavailable)
                {
                    Containers.TryAdd(backendName, DateTime.UtcNow);
                    return BackendResult.Unreachable("answer lost");
                }
            }

            if (!Containers.TryAdd(backendName, DateTime.UtcNow)) return new BackendResult(BackendOutcomeEnum.Conflict, 409, "{\"Error\":\"Conflict\"}");
            return new BackendResult(BackendOutcomeEnum.Success, 201, "{\"Name\":\"" + backendName + "\"}");
        }

        /// <inheritdoc />
        public Task<BackendResult> DeleteAsync(string backendName, bool force, CancellationToken token = default)
        {
            Interlocked.Increment(ref _DeleteCalls);
            if (Unreachable) return Task.FromResult(BackendResult.Unreachable("unreachable"));
            if (!Containers.ContainsKey(backendName)) return Task.FromResult(new BackendResult(BackendOutcomeEnum.NotFound, 404));
            if (!force && NotEmpty.ContainsKey(backendName)) return Task.FromResult(new BackendResult(BackendOutcomeEnum.Conflict, 409, "{\"Error\":\"NotEmpty\"}"));
            BackendOutcomeEnum forced;
            bool lost = NextDelete.TryDequeue(out forced) && forced == BackendOutcomeEnum.Unavailable;
            Containers.TryRemove(backendName, out _);
            NotEmpty.TryRemove(backendName, out _);
            return Task.FromResult(lost ? BackendResult.Unreachable("answer lost") : new BackendResult(BackendOutcomeEnum.Success, 204));
        }

        /// <inheritdoc />
        public Task<BackendResult> ExistsAsync(string backendName, CancellationToken token = default)
        {
            if (Unreachable) return Task.FromResult(BackendResult.Unreachable("unreachable"));
            return Task.FromResult(Containers.ContainsKey(backendName) ? new BackendResult(BackendOutcomeEnum.Success, 200) : new BackendResult(BackendOutcomeEnum.NotFound, 404));
        }

        /// <inheritdoc />
        public Task<BackendResult> PutObjectAsync(string backendName, string key, string contentType, byte[] data, CancellationToken token = default)
        {
            if (Unreachable || ObjectsUnreachable) return Task.FromResult(BackendResult.Unreachable("unreachable"));
            if (!Containers.ContainsKey(backendName)) return Task.FromResult(new BackendResult(BackendOutcomeEnum.NotFound, 404));
            Objects[backendName + "/" + key] = contentType + "\n" + System.Text.Encoding.UTF8.GetString(data);
            return Task.FromResult(new BackendResult(BackendOutcomeEnum.Success, 201));
        }

        /// <inheritdoc />
        public Task<List<BackendContainer>> ListAsync(string prefix, CancellationToken token = default)
        {
            if (Unreachable) throw new BackendUnavailableException("unreachable");
            List<BackendContainer> list = new List<BackendContainer>();
            foreach (KeyValuePair<string, DateTime> pair in Containers)
            {
                if (!String.IsNullOrEmpty(prefix) && !pair.Key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                BackendContainer container = new BackendContainer();
                container.Name = pair.Key;
                container.CreatedUtc = pair.Value;
                list.Add(container);
            }

            return Task.FromResult(list);
        }
    }
}
