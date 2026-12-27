namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using OpenNFS.Server.State;

    /// <summary>
    /// The delegations given out on this controller, by object, for the question every write of a file asks. One is noted before its
    /// client hears of it, so a write is never told that there is none while a client has one. One that ended elsewhere stays until
    /// the next recall of its object looks.
    /// </summary>
    internal sealed class DelegationsHere
    {
        private readonly object _Lock = new object();
        private readonly Dictionary<string, long> _Objects = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<long, HashSet<string>> _Keys = new Dictionary<long, HashSet<string>>();
        private int _Count = 0;

        internal bool Holds(long objectId)
        {
            if (Volatile.Read(ref _Count) == 0) return false;
            lock (_Lock) return _Keys.ContainsKey(objectId);
        }

        internal void Add(string key, long objectId)
        {
            lock (_Lock)
            {
                _Objects[key] = objectId;
                if (!_Keys.TryGetValue(objectId, out HashSet<string>? keys)) _Keys[objectId] = keys = new HashSet<string>(StringComparer.Ordinal);
                keys.Add(key);
                Volatile.Write(ref _Count, _Objects.Count);
            }
        }

        internal void Remove(string key)
        {
            lock (_Lock)
            {
                if (!_Objects.Remove(key, out long objectId)) return;
                HashSet<string> keys = _Keys[objectId];
                keys.Remove(key);
                if (keys.Count == 0) _Keys.Remove(objectId);
                Volatile.Write(ref _Count, _Objects.Count);
            }
        }

        internal string[] KeysOf(long objectId)
        {
            lock (_Lock)
            {
                if (!_Keys.TryGetValue(objectId, out HashSet<string>? keys)) return Array.Empty<string>();
                string[] result = new string[keys.Count];
                keys.CopyTo(result);
                return result;
            }
        }

        // Forget those of an object that were known before the store was read, and are not in what it returned.
        internal void Reconcile(string[] known, IReadOnlyCollection<NfsStateDelegation> stored)
        {
            HashSet<string> left = new HashSet<string>(StringComparer.Ordinal);
            foreach (NfsStateDelegation delegation in stored) left.Add(delegation.DelegationKey);
            foreach (string key in known)
            {
                if (!left.Contains(key)) Remove(key);
            }
        }
    }
}
