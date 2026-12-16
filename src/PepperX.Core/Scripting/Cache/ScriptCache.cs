namespace PepperX.Core.Scripting.Cache
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// Compiled scripts of this process, by scope and SHA-1. In Memory mode this is the only copy, so scripts from
    /// <c>SCRIPT LOAD</c> stay until a flush. In Durable mode PostgreSQL has them all and any can be dropped. Thread-safe.
    /// </summary>
    internal sealed class ScriptCache
    {
        #region Internal-Members

        /// <summary>Scripts of all scopes.</summary>
        internal int Count
        {
            get
            {
                lock (_Sync) return _Count;
            }
        }

        /// <summary>Memory of all scopes, in bytes.</summary>
        internal long Bytes
        {
            get
            {
                lock (_Sync) return _Bytes;
            }
        }

        /// <summary>Scripts dropped to make room.</summary>
        internal long Evicted
        {
            get
            {
                lock (_Sync) return _Evicted;
            }
        }

        #endregion

        #region Private-Members

        private readonly object _Sync = new object();
        private readonly Dictionary<string, ScriptCacheScope> _Scopes = new Dictionary<string, ScriptCacheScope>(StringComparer.Ordinal);
        private readonly bool _KeepLoaded;
        private int _Count = 0;
        private long _Bytes = 0;
        private long _Evicted = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="keepLoaded">Whether scripts from <c>SCRIPT LOAD</c> stay until a flush.</param>
        internal ScriptCache(bool keepLoaded)
        {
            _KeepLoaded = keepLoaded;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Find a script and mark it as used.
        /// </summary>
        /// <param name="scope">Scope.</param>
        /// <param name="sha">SHA-1, in lowercase hexadecimal.</param>
        /// <param name="storedWithin">How long ago the shared store may last have heard of the script.</param>
        /// <param name="stale">Whether that was longer ago, so that the store has to be asked.</param>
        /// <returns>The script, or null.</returns>
        internal ScriptDefinition? Find(string scope, string sha, TimeSpan storedWithin, out bool stale)
        {
            stale = false;
            lock (_Sync)
            {
                if (!_Scopes.TryGetValue(scope, out ScriptCacheScope? owner) || !owner.Scripts.TryGetValue(sha, out LinkedListNode<CachedScript>? node)) return null;
                if (node.List != null)
                {
                    owner.Unused.Remove(node);
                    owner.Unused.AddLast(node);
                }
                stale = Stopwatch.GetElapsedTime(node.Value.StoredTimestamp) > storedWithin;
                return node.Value.Definition;
            }
        }

        /// <summary>
        /// Whether a script is here, without marking it as used.
        /// </summary>
        /// <param name="scope">Scope.</param>
        /// <param name="sha">SHA-1, in lowercase hexadecimal.</param>
        /// <returns>True when it is.</returns>
        internal bool Contains(string scope, string sha)
        {
            lock (_Sync) return _Scopes.TryGetValue(scope, out ScriptCacheScope? owner) && owner.Scripts.ContainsKey(sha);
        }

        /// <summary>
        /// Add a script, or record that the shared store has it.
        /// </summary>
        /// <param name="scope">Scope.</param>
        /// <param name="definition">Script.</param>
        /// <param name="loaded">Whether it came from <c>SCRIPT LOAD</c>.</param>
        /// <param name="maxCached">Most scripts that may be dropped to keep in the scope.</param>
        /// <param name="maxBytes">Most memory of the scope.</param>
        /// <returns>False when the scope has no room for a script that has to stay; nothing changed.</returns>
        internal bool Add(string scope, ScriptDefinition definition, bool loaded, int maxCached, long maxBytes)
        {
            lock (_Sync)
            {
                if (!_Scopes.TryGetValue(scope, out ScriptCacheScope? owner)) owner = new ScriptCacheScope();
                bool keep = loaded && _KeepLoaded;
                if (!owner.Scripts.TryGetValue(definition.Sha, out LinkedListNode<CachedScript>? node))
                {
                    node = new LinkedListNode<CachedScript>(new CachedScript(definition, loaded, Stopwatch.GetTimestamp()));
                    if (keep && owner.KeptBytes + node.Value.Bytes > maxBytes) return false;
                    _Scopes[scope] = owner;
                    owner.Scripts[definition.Sha] = node;
                    owner.Bytes += node.Value.Bytes;
                    _Bytes += node.Value.Bytes;
                    _Count++;
                    if (keep) owner.KeptBytes += node.Value.Bytes;
                    else owner.Unused.AddLast(node);
                }
                else
                {
                    if (keep && node.List != null)
                    {
                        if (owner.KeptBytes + node.Value.Bytes > maxBytes) return false;
                        owner.Unused.Remove(node);
                        owner.KeptBytes += node.Value.Bytes;
                    }
                    node.Value.Loaded |= loaded;
                    node.Value.StoredTimestamp = Stopwatch.GetTimestamp();
                }

                while (owner.Unused.First != null && (owner.Unused.Count > maxCached || owner.Bytes > maxBytes))
                {
                    Remove(owner, owner.Unused.First);
                    _Evicted++;
                }
                return true;
            }
        }

        /// <summary>
        /// Drop a script that the shared store no longer has.
        /// </summary>
        /// <param name="scope">Scope.</param>
        /// <param name="sha">SHA-1, in lowercase hexadecimal.</param>
        internal void Remove(string scope, string sha)
        {
            lock (_Sync)
            {
                if (_Scopes.TryGetValue(scope, out ScriptCacheScope? owner) && owner.Scripts.TryGetValue(sha, out LinkedListNode<CachedScript>? node)) Remove(owner, node);
            }
        }

        /// <summary>
        /// Drop every script of a scope.
        /// </summary>
        /// <param name="scope">Scope.</param>
        internal void Flush(string scope)
        {
            lock (_Sync)
            {
                if (!_Scopes.Remove(scope, out ScriptCacheScope? owner)) return;
                _Count -= owner.Scripts.Count;
                _Bytes -= owner.Bytes;
            }
        }

        #endregion

        #region Private-Methods

        private void Remove(ScriptCacheScope owner, LinkedListNode<CachedScript> node)
        {
            CachedScript script = node.Value;
            owner.Scripts.Remove(script.Definition.Sha);
            if (node.List != null) owner.Unused.Remove(node);
            else owner.KeptBytes -= script.Bytes;
            owner.Bytes -= script.Bytes;
            _Bytes -= script.Bytes;
            _Count--;
        }

        #endregion
    }
}
