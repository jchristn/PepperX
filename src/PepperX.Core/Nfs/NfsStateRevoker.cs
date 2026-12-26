namespace PepperX.Core.Nfs
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Reflection;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;

    /// <summary>
    /// Takes an open or a lock away from an NFSv4 client in the memory of an OpenNFS 0.3.1 server (FILE_PROTOCOLS_PLAN.md FP16.6).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The library keeps the opens and locks of NFSv4 clients in two state managers, one for v4.0 and one for v4.1 and v4.2, and has no
    /// public way to revoke one. This class finds the managers of an application and does what the library's own code does: v4.1
    /// state is marked NFS4ERR_ADMIN_REVOKED (RFC 8881 8.5), and v4.0 state is removed, so the client gets NFS4ERR_BAD_STATEID.
    /// With a library version that no longer has the members, <see cref="Find"/> says which is missing, and only this feature is off.
    /// </para>
    /// <para>Locks of NFSv3 clients (NLM) are only in the state store. Safe for concurrent use.</para>
    /// </remarks>
    public sealed class NfsStateRevoker
    {
        #region Private-Members

        private const BindingFlags _Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private const string _LibraryPrefix = "OpenNFS.";
        private const string _V40Manager = "OpenNFS.Protocol.V40.State.Nfs40StateManager";
        private const string _V41Manager = "OpenNFS.Server.Internal.V41.Nfs41StateManager";
        private const string _V40Client = "nfs4:";
        private const string _V41Client = "nfs41:";
        private const string _AdminRevoked = "NFS4ERR_ADMIN_REVOKED";
        // The library puts the client's number before the owner in a lock owner's handle.
        private const int _OwnerSkip = 8;
        private const int _MaxObjects = 20000;
        private readonly List<object> _V40 = new List<object>();
        private readonly List<object> _V41 = new List<object>();

        #endregion

        #region Constructors-and-Factories

        private NfsStateRevoker()
        {
        }

        /// <summary>
        /// Find the state managers of a started application.
        /// </summary>
        /// <param name="application">Application.</param>
        /// <param name="v40">Whether it serves NFSv4.0.</param>
        /// <param name="v41">Whether it serves NFSv4.1 or v4.2.</param>
        /// <param name="missing">What the library does not have, or null.</param>
        /// <returns>Revoker, or null when something is missing.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="application"/> is null.</exception>
        public static NfsStateRevoker? Find(OpenNfsServerApplication application, bool v40, bool v41, out string? missing)
        {
            ArgumentNullException.ThrowIfNull(application);
            NfsStateRevoker revoker = new NfsStateRevoker();
            try
            {
                revoker.Search(application);
                if (v40 && revoker._V40.Count == 0) throw new MissingMemberException(_V40Manager);
                if (v41 && revoker._V41.Count == 0) throw new MissingMemberException(_V41Manager);
                foreach (object manager in revoker._V40) RevokeV40(manager, String.Empty, null, null, null, new List<KeyValuePair<string, string>>());
                foreach (object manager in revoker._V41) RevokeV41(manager, String.Empty, null, null, null, new List<KeyValuePair<string, string>>());
                missing = null;
                return revoker;
            }
            catch (Exception ex) when (ex is MissingMemberException || ex is TypeLoadException || ex is InvalidCastException || ex is NullReferenceException || ex is TargetInvocationException || ex is TargetException || ex is ArgumentException)
            {
                missing = ex.Message;
                return null;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a client's state is in the server's memory too, and not only in the store.
        /// </summary>
        /// <param name="hold">What the client holds, with the client's key as this server names it.</param>
        /// <returns>True for a client of NFSv4.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="hold"/> is null.</exception>
        public static bool IsInMemory(FileHoldRecord hold)
        {
            ArgumentNullException.ThrowIfNull(hold);
            if (hold.Protocol != FileStateProtocolEnum.Nfs) return false;
            return hold.Kind == FileHoldKindEnum.Open || IsV4Client(hold.ClientKey);
        }

        /// <summary>
        /// Take an open and the locks taken through it away.
        /// </summary>
        /// <param name="openKey">The open's key in the state store, as this server named it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The locks that went with it, each as its owner (<see cref="OwnerOf"/>) and its file's key. The library does not tell the state store about
        /// those locks, because a client cannot close a file it has locked: the caller has to release them there.</returns>
        public async Task<List<KeyValuePair<string, string>>> RevokeOpenAsync(string openKey, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrEmpty(openKey);
            string stateId = openKey.Substring(openKey.LastIndexOf('|') + 1);
            List<KeyValuePair<string, string>> locksGone = new List<KeyValuePair<string, string>>();
            await RevokeAsync(String.Empty, stateId, null, null, locksGone, token).ConfigureAwait(false);
            return locksGone;
        }

        /// <summary>
        /// Take the locks of a lock owner on a file away.
        /// </summary>
        /// <param name="clientKey">The client's key in the state store, as this server named it.</param>
        /// <param name="ownerHandle">The lock owner's handle.</param>
        /// <param name="fileKey">The file's key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the owner has none.</returns>
        public Task<bool> RevokeLocksAsync(string clientKey, ReadOnlyMemory<byte> ownerHandle, string fileKey, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrEmpty(clientKey);
            ArgumentException.ThrowIfNullOrEmpty(fileKey);
            return RevokeAsync(clientKey, null, OwnerOf(ownerHandle), fileKey, new List<KeyValuePair<string, string>>(), token);
        }

        /// <summary>
        /// The name the library gives an NFSv4 lock owner inside its client.
        /// </summary>
        /// <param name="ownerHandle">The lock owner's handle in the state store.</param>
        /// <returns>Owner key.</returns>
        public static string OwnerOf(ReadOnlyMemory<byte> ownerHandle)
        {
            return Convert.ToHexString(ownerHandle.Length > _OwnerSkip ? ownerHandle.Slice(_OwnerSkip).Span : ownerHandle.Span);
        }

        /// <summary>
        /// Whether a lock in the state store is one of those that went with an open.
        /// </summary>
        /// <param name="locksGone">What <see cref="RevokeOpenAsync"/> returned.</param>
        /// <param name="ownerHandle">The lock owner's handle.</param>
        /// <param name="fileKey">The locked file's key.</param>
        /// <returns>True when it is.</returns>
        public static bool WentWith(List<KeyValuePair<string, string>> locksGone, ReadOnlyMemory<byte> ownerHandle, string? fileKey)
        {
            ArgumentNullException.ThrowIfNull(locksGone);
            string owner = OwnerOf(ownerHandle);
            foreach (KeyValuePair<string, string> gone in locksGone)
            {
                if (String.Equals(gone.Key, owner, StringComparison.Ordinal) && SameFile(gone.Value, fileKey)) return true;
            }
            return false;
        }

        #endregion

        #region Private-Methods

        private static bool IsV4Client(string clientKey)
        {
            string name = clientKey.Substring(clientKey.LastIndexOf('|') + 1);
            return name.StartsWith(_V40Client, StringComparison.Ordinal) || name.StartsWith(_V41Client, StringComparison.Ordinal);
        }

        private async Task<bool> RevokeAsync(string clientKey, string? stateId, string? owner, string? fileKey, List<KeyValuePair<string, string>> locksGone, CancellationToken token)
        {
            bool found = false;
            foreach (object manager in _V40)
            {
                if (!RevokeV40(manager, clientKey, stateId, owner, fileKey, locksGone)) continue;
                found = true;
                await FlushAsync(manager, token).ConfigureAwait(false);
            }
            foreach (object manager in _V41)
            {
                if (!RevokeV41(manager, clientKey, stateId, owner, fileKey, locksGone)) continue;
                found = true;
                await FlushAsync(manager, token).ConfigureAwait(false);
            }
            return found;
        }

        // Every member is read before anything matches, so a call that matches nothing shows whether the library has them.
        private static bool RevokeV40(object manager, string clientKey, string? stateId, string? owner, string? fileKey, List<KeyValuePair<string, string>> locksGone)
        {
            Type type = manager.GetType();
            IDictionary opens = (IDictionary)Field(type, "_statesByToken").GetValue(manager)!;
            IDictionary locks = (IDictionary)Field(type, "_lockStatesByToken").GetValue(manager)!;
            MethodInfo removeLock = Method(type, "RemoveLockStateUnlocked", typeof(string));
            MethodInfo removeDelegation = Method(type, "RemoveDelegationStateUnlocked", typeof(string));
            Type openType = opens.GetType().GetGenericArguments()[1];
            Type lockType = locks.GetType().GetGenericArguments()[1];
            MethodInfo removeOpen = Method(type, "RemoveOpenStateUnlocked", openType);
            PropertyInfo openLocks = Property(openType, "LockStateKeys");
            PropertyInfo openDelegations = Property(openType, "DelegationStateKeys");
            PropertyInfo ownerOf = Property(lockType, "Owner");
            PropertyInfo ownerKey = Property(ownerOf.PropertyType, "OwnerKey");
            PropertyInfo clientOf = Property(ownerOf.PropertyType, "Client");
            PropertyInfo storeKey = Property(clientOf.PropertyType, "StoreKey");
            PropertyInfo fileOf = Property(lockType, "FileKey");
            Method(type, "FlushStoreAsync", typeof(CancellationToken));

            lock (Field(type, "_syncRoot").GetValue(manager)!)
            {
                if (stateId != null)
                {
                    object? open = opens[stateId];
                    if (open == null) return false;
                    foreach (string key in new List<string>((IEnumerable<string>)openLocks.GetValue(open)!))
                    {
                        if (locks[key] is object held) locksGone.Add(new KeyValuePair<string, string>((string)ownerKey.GetValue(ownerOf.GetValue(held)!)!, (string)fileOf.GetValue(held)!));
                        removeLock.Invoke(manager, new object[] { key });
                    }
                    foreach (string key in new List<string>((IEnumerable<string>)openDelegations.GetValue(open)!)) removeDelegation.Invoke(manager, new object[] { key });
                    removeOpen.Invoke(manager, new object[] { open });
                    return true;
                }

                List<string> matching = new List<string>();
                foreach (DictionaryEntry entry in locks)
                {
                    object by = ownerOf.GetValue(entry.Value)!;
                    if (owner != null && String.Equals((string?)ownerKey.GetValue(by), owner, StringComparison.Ordinal)
                        && String.Equals((string?)storeKey.GetValue(clientOf.GetValue(by)), clientKey, StringComparison.Ordinal)
                        && SameFile((string?)fileOf.GetValue(entry.Value), fileKey)) matching.Add((string)entry.Key);
                }
                foreach (string key in matching) removeLock.Invoke(manager, new object[] { key });
                return matching.Count > 0;
            }
        }

        private static bool RevokeV41(object manager, string clientKey, string? stateId, string? owner, string? fileKey, List<KeyValuePair<string, string>> locksGone)
        {
            Type type = manager.GetType();
            IDictionary clients = (IDictionary)Field(type, "_ClientsById").GetValue(manager)!;
            Type clientType = clients.GetType().GetGenericArguments()[1];
            PropertyInfo storeKey = Property(clientType, "StoreKey");
            PropertyInfo statesOf = Property(clientType, "States");
            Type openType = Required(type.Assembly, "OpenNFS.Server.Internal.V41.Nfs41OpenStateRecord");
            Type lockType = Required(type.Assembly, "OpenNFS.Server.Internal.V41.Nfs41LockStateRecord");
            PropertyInfo revoked = Property(openType.BaseType!, "RevokedStatus");
            object adminRevoked = Enum.Parse(revoked.PropertyType, _AdminRevoked);
            object fine = Enum.ToObject(revoked.PropertyType, 0);
            PropertyInfo lockStates = Property(openType, "LockStates");
            PropertyInfo ranges = Property(lockType, "Locks");
            PropertyInfo ownerOf = Property(lockType, "Owner");
            PropertyInfo ownerKey = Property(ownerOf.PropertyType, "Key");
            PropertyInfo openOf = Property(lockType, "OpenState");
            PropertyInfo handleOf = Property(openType, "Handle");
            PropertyInfo fileOf = Property(handleOf.PropertyType, "StoreFileKey");
            MethodInfo detachOpen = Method(type, "DetachOpenFromFileUnlocked", openType);
            MethodInfo detachLock = Method(type, "DetachLockFromFileUnlocked", lockType);
            Method(type, "FlushStoreAsync", typeof(CancellationToken));

            lock (Field(type, "_Gate").GetValue(manager)!)
            {
                foreach (object client in clients.Values)
                {
                    IDictionary states = (IDictionary)statesOf.GetValue(client)!;
                    List<object> gone = new List<object>();
                    if (stateId != null)
                    {
                        object? open = states[stateId];
                        if (open == null || open.GetType() != openType || !revoked.GetValue(open)!.Equals(fine)) continue;
                        foreach (object held in (IEnumerable)lockStates.GetValue(open)!) gone.Add(held);
                        gone.Add(open);
                    }
                    else if (owner != null && String.Equals((string?)storeKey.GetValue(client), clientKey, StringComparison.Ordinal))
                    {
                        foreach (object state in states.Values)
                        {
                            if (state.GetType() != lockType || !String.Equals((string?)ownerKey.GetValue(ownerOf.GetValue(state)), owner, StringComparison.Ordinal)) continue;
                            if (SameFile((string?)fileOf.GetValue(handleOf.GetValue(openOf.GetValue(state))), fileKey)) gone.Add(state);
                        }
                    }

                    bool any = false;
                    foreach (object state in gone)
                    {
                        if (!revoked.GetValue(state)!.Equals(fine)) continue;
                        any = true;
                        revoked.SetValue(state, adminRevoked);
                        if (state.GetType() == openType)
                        {
                            detachOpen.Invoke(manager, new object[] { state });
                            continue;
                        }
                        locksGone.Add(new KeyValuePair<string, string>((string)ownerKey.GetValue(ownerOf.GetValue(state)!)!, (string)fileOf.GetValue(handleOf.GetValue(openOf.GetValue(state)!)!)!));
                        ((IList)ranges.GetValue(state)!).Clear();
                        // A client that locks the file again must not be given the revoked state again. It stays with the client, so
                        // that a use of it is answered with ADMIN_REVOKED, until the client frees it.
                        ((IList)lockStates.GetValue(openOf.GetValue(state)!)!).Remove(state);
                        detachLock.Invoke(manager, new object[] { state });
                    }
                    // SEQ4_STATUS_ADMIN_STATE_REVOKED (RFC 8881 18.46.3) is not raised. It stays up until the client frees the state, and a
                    // Linux client that sees it recovers at every call, frees nothing, and drops locks it was just given. Without it Linux
                    // frees the state when a use of it is refused.
                    if (any) return true;
                }
                return false;
            }
        }

        private static bool SameFile(string? a, string? b)
        {
            return a != null && b != null && String.Equals(FileStateSql.Match(a), FileStateSql.Match(b), StringComparison.Ordinal);
        }

        private static async Task FlushAsync(object manager, CancellationToken token)
        {
            await ((Task)Method(manager.GetType(), "FlushStoreAsync", typeof(CancellationToken)).Invoke(manager, new object[] { token })!).ConfigureAwait(false);
        }

        // The managers are behind the listeners' request handlers. Only the library's own objects are followed.
        private void Search(object start)
        {
            HashSet<object> seen = new HashSet<object>(ReferenceEqualityComparer.Instance) { start };
            Queue<object> next = new Queue<object>();
            next.Enqueue(start);
            while (next.Count > 0 && seen.Count < _MaxObjects)
            {
                object current = next.Dequeue();
                string? name = current.GetType().FullName;
                if (String.Equals(name, _V40Manager, StringComparison.Ordinal))
                {
                    _V40.Add(current);
                    continue;
                }
                if (String.Equals(name, _V41Manager, StringComparison.Ordinal))
                {
                    _V41.Add(current);
                    continue;
                }
                if (current is Delegate handler)
                {
                    foreach (Delegate one in handler.GetInvocationList()) Follow(one.Target, seen, next);
                    continue;
                }
                if (current is IEnumerable items && !IsLibrary(current.GetType()))
                {
                    foreach (object? item in items) Follow(item, seen, next);
                    continue;
                }
                for (Type? type = current.GetType(); type != null && IsLibrary(type); type = type.BaseType)
                {
                    foreach (FieldInfo field in type.GetFields(_Members))
                    {
                        if (!field.FieldType.IsValueType) Follow(field.GetValue(current), seen, next);
                    }
                }
            }
        }

        private static void Follow(object? value, HashSet<object> seen, Queue<object> next)
        {
            if (value == null || value is string) return;
            Type type = value.GetType();
            if (type.IsValueType || (type.IsArray && type.GetElementType()!.IsValueType)) return;
            bool list = value is IList && !IsLibrary(type);
            if (!(value is Delegate) && !list && !IsLibrary(type)) return;
            if (seen.Add(value)) next.Enqueue(value);
        }

        private static bool IsLibrary(Type type)
        {
            return type.Assembly.GetName().Name?.StartsWith(_LibraryPrefix, StringComparison.Ordinal) == true;
        }

        private static Type Required(Assembly assembly, string name)
        {
            return assembly.GetType(name) ?? throw new MissingMemberException(name);
        }

        private static FieldInfo Field(Type type, string name)
        {
            return type.GetField(name, _Members) ?? throw new MissingFieldException(type.FullName, name);
        }

        private static PropertyInfo Property(Type type, string name)
        {
            for (Type? at = type; at != null; at = at.BaseType)
            {
                PropertyInfo? property = at.GetProperty(name, _Members);
                if (property != null) return property;
            }
            throw new MissingMemberException(type.FullName, name);
        }

        private static MethodInfo Method(Type type, string name, Type argument)
        {
            return type.GetMethod(name, _Members, new Type[] { argument }) ?? throw new MissingMethodException(type.FullName, name);
        }

        #endregion
    }
}
