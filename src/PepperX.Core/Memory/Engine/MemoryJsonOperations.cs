namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Memory-mode JSON (<see cref="IJsonEngine"/>, D28): every command runs <see cref="JsonOperations"/> over the
    /// live document trees of its keys (<see cref="MemoryJsonValue.Document"/>) under their stripes. A write reserves
    /// an estimate of its growth first (so a full store evicts or refuses before anything changes, as Redis refuses
    /// a <c>denyoom</c> command), then stores each changed document with its exact §3.3 size, keeps the key's expiry,
    /// and publishes <c>Modified</c> with the <c>json.*</c> event name (<c>Deleted</c> when the document is removed).
    /// A document larger than <see cref="MemoryEngineCore.MaxJsonDocumentBytes"/> after a write is refused and the
    /// document restored. When the operation fails part way, the documents it changed in place are kept and
    /// re-accounted without an event, as RedisJSON keeps them.
    /// </summary>
    internal sealed class MemoryJsonOperations
    {
        #region Private-Members

        private const long _GrowthPerMatch = 32;

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryJsonOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Run one JSON command.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request (its keys are locked).</param>
        /// <param name="write">Whether the command may change documents.</param>
        /// <param name="operation">The <see cref="JsonOperations"/> call.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<JsonCommandResult> RunAsync(DataTypeContext context, DataTypeRequest request, bool write, Func<IJsonDocumentStore, JsonCommandResult> operation, CancellationToken token)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (request == null) throw new ArgumentNullException(nameof(request));
            IReadOnlyList<string> keys = request.GetKeys();
            MemoryContainer? container = write ? _Core.EnsureContainer(context.Container) : _Core.FindContainer(context.Container);
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, keys, token).ConfigureAwait(false))
            {
                DocumentStore store = new DocumentStore(_Core, context, container, write);
                if (!write) return operation(store);

                MemoryContainer target = container!;
                long argumentBytes = JsonEngineSupport.ArgumentBytes(request);
                try
                {
                    // In a versioned container every document the command may change is cloned first (D10, V24): the
                    // operation changes documents in place. Settling a changed document keeps its pre-image as a
                    // version; the finally releases the pre-images of documents left unchanged.
                    Dictionary<string, JsonValue> backups = Backups(target, store, keys, argumentBytes);

                    // Commands that add content (Redis flags them denyoom) reserve the text they bring, twice, as the
                    // estimate counts text; the exact size is settled after the write.
                    bool addsContent = argumentBytes > 0 && !(request is JsonNumberRequest);
                    long reserved = addsContent ? _Core.Reserve(argumentBytes * 2 + _GrowthPerMatch) : 0;
                    JsonCommandResult result;
                    try
                    {
                        result = operation(store);
                    }
                    catch (CommandException)
                    {
                        KeepPartial(target, store, reserved);
                        throw;
                    }

                    Apply(target, store, result, backups, reserved);
                    return result;
                }
                finally
                {
                    foreach (MemoryEntry prepared in store.Prepared) _Core.DiscardChange(target, prepared);
                }
            }
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Deep copies of the documents a write could push past the cap, so a refused write can be undone. A document
        /// is copied only when its size plus a bound on the growth (argument bytes plus a constant, per node it could
        /// touch) could exceed the cap, which leaves small documents and small writes without a copy.
        /// </summary>
        private Dictionary<string, JsonValue> Backups(MemoryContainer container, DocumentStore store, IReadOnlyList<string> keys, long argumentBytes)
        {
            Dictionary<string, JsonValue> backups = new Dictionary<string, JsonValue>(StringComparer.Ordinal);
            long cap = _Core.MaxJsonDocumentBytes;
            foreach (string key in keys)
            {
                if (backups.ContainsKey(key)) continue;
                MemoryEntry? entry = _Core.Lookup(container, key);
                MemoryJsonValue? json = entry?.Value as MemoryJsonValue;
                if (json == null || json.Document == null) continue;
                store.Prepare(entry!);
                long bound = json.TextLength + (argumentBytes + _GrowthPerMatch) * (json.MemberCount + 1);
                if (bound > cap) backups[key] = ((JsonValue)json.Document).DeepClone();
            }
            return backups;
        }

        private void Apply(MemoryContainer container, DocumentStore store, JsonCommandResult result, Dictionary<string, JsonValue> backups, long reserved)
        {
            if (result.Changes.Count == 0)
            {
                _Core.Store.ReleaseBytes(reserved);
                return;
            }

            List<JsonDocumentChange> final = JsonEngineSupport.FinalChanges(result.Changes);
            long[] lengths = new long[final.Count];
            for (int i = 0; i < final.Count; i++)
            {
                JsonValue? root = final[i].Root;
                if (root == null) continue;
                lengths[i] = Encoding.UTF8.GetByteCount(JsonFormatter.SerializeCanonical(root));
                if (lengths[i] > _Core.MaxJsonDocumentBytes)
                {
                    foreach (KeyValuePair<string, JsonValue> backup in backups)
                    {
                        MemoryEntry? entry = store.Entry(backup.Key);
                        MemoryJsonValue? json = entry?.Value as MemoryJsonValue;
                        if (json != null) json.Document = backup.Value;
                    }
                    KeepPartial(container, store, reserved);
                    throw new CommandException(JsonEngineSupport.DocumentTooLargeError);
                }
            }

            long remaining = reserved;
            for (int i = 0; i < final.Count; i++)
            {
                JsonDocumentChange change = final[i];
                MemoryEntry? entry = store.Entry(change.Key);
                if (change.Root == null)
                {
                    if (entry != null && !entry.Removed && _Core.Remove(container, entry)) _Core.PublishDeleted(container, entry, change.Event);
                    continue;
                }

                if (entry != null && !entry.Removed)
                {
                    MemoryJsonValue json = MemoryEngineCore.As<MemoryJsonValue>(entry);
                    json.Document = change.Root;
                    json.SetSize(lengths[i], change.Root.NodeCount());
                    _Core.Settle(container, entry, remaining, true);
                    remaining = 0;
                    _Core.Touched(entry);
                    _Core.PublishModified(container, entry, change.Event);
                    continue;
                }

                MemoryJsonValue created = new MemoryJsonValue();
                created.Document = change.Root;
                created.SetSize(lengths[i], change.Root.NodeCount());
                MemoryEntry inserted = _Core.Insert(container, change.Key, created, _Core.DefaultExpiry(container), remaining);
                remaining = 0;
                store.Remember(change.Key, inserted);
                _Core.PublishModified(container, inserted, change.Event);
            }

            if (remaining > 0) _Core.Store.ReleaseBytes(remaining);
        }

        /// <summary>
        /// After a failed write: re-account every document the operation was given (it may have changed some in
        /// place), with no event.
        /// </summary>
        private void KeepPartial(MemoryContainer container, DocumentStore store, long reserved)
        {
            long remaining = reserved;
            foreach (MemoryEntry entry in store.Entries())
            {
                if (entry.Removed) continue;
                MemoryJsonValue? json = entry.Value as MemoryJsonValue;
                if (json == null || json.Document == null) continue;
                JsonValue root = (JsonValue)json.Document;
                long length = Encoding.UTF8.GetByteCount(JsonFormatter.SerializeCanonical(root));
                long nodes = root.NodeCount();
                if (length == json.TextLength && nodes == json.MemberCount) continue;
                json.SetSize(length, nodes);
                _Core.Settle(container, entry, remaining, true);
                remaining = 0;
            }
            if (remaining > 0) _Core.Store.ReleaseBytes(remaining);
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// The <see cref="IJsonDocumentStore"/> over the live entries of one command's keys (the caller holds their
        /// stripes). Each key is looked up once (lazy expiry applies) and its entry remembered.
        /// </summary>
        private sealed class DocumentStore : IJsonDocumentStore
        {
            private readonly MemoryEngineCore _Core;
            private readonly DataTypeContext _Context;
            private readonly MemoryContainer? _Container;
            private readonly bool _Write;
            private readonly Dictionary<string, MemoryEntry?> _Seen = new Dictionary<string, MemoryEntry?>(StringComparer.Ordinal);

            internal DocumentStore(MemoryEngineCore core, DataTypeContext context, MemoryContainer? container, bool write)
            {
                _Core = core;
                _Context = context;
                _Container = container;
                _Write = write;
            }

            public JsonDocumentStateEnum TryGet(string key, out JsonValue? root)
            {
                root = null;
                MemoryEntry? entry;
                if (!_Seen.TryGetValue(key, out entry))
                {
                    entry = _Core.Lookup(_Container, key);
                    _Seen[key] = entry;
                    if (!_Write) _Core.Accessed(_Context, entry);
                }
                if (_Write && entry != null && !entry.Removed && entry.Value is MemoryJsonValue) Prepare(entry);
                if (entry == null || entry.Removed) return JsonDocumentStateEnum.Missing;
                MemoryJsonValue? json = entry.Value as MemoryJsonValue;
                if (json == null) return JsonDocumentStateEnum.WrongType;
                root = (JsonValue?)json.Document;
                return root == null ? JsonDocumentStateEnum.Missing : JsonDocumentStateEnum.Json;
            }

            /// <summary>
            /// Entries whose pre-image this command prepared (write mode).
            /// </summary>
            internal List<MemoryEntry> Prepared { get; } = new List<MemoryEntry>();

            /// <summary>
            /// Prepare a content change of a JSON entry once (D10, V24).
            /// </summary>
            /// <param name="entry">Entry.</param>
            internal void Prepare(MemoryEntry entry)
            {
                if (_Container == null || Prepared.Contains(entry)) return;
                _Core.PrepareChange(_Container, entry);
                Prepared.Add(entry);
            }

            internal MemoryEntry? Entry(string key)
            {
                MemoryEntry? entry;
                return _Seen.TryGetValue(key, out entry) ? entry : null;
            }

            internal void Remember(string key, MemoryEntry entry)
            {
                _Seen[key] = entry;
            }

            internal IEnumerable<MemoryEntry> Entries()
            {
                foreach (KeyValuePair<string, MemoryEntry?> pair in _Seen)
                {
                    if (pair.Value != null) yield return pair.Value;
                }
            }
        }

        #endregion
    }
}
