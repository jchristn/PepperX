namespace PepperX.Core.Smb
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Reflection;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Server;

    /// <summary>
    /// Closes an open of an SMB client on the server's side, in the memory of OpenCIFS.Server 0.4.0 (archive/FILE_PROTOCOLS_PLAN.md FP16.6).
    /// </summary>
    /// <remarks>
    /// The library closes opens itself when a client asserts an application instance (MS-SMB2 3.3.5.9.13) and when a detached durable
    /// open is broken, but has no public way to. This class calls the same members: a running request on the handle ends first, buffered
    /// writes are committed as at any close, the locks go with the open, and the client gets STATUS_FILE_CLOSED at its next request.
    /// With a library version that no longer has the members, <see cref="Missing"/> says which. Safe for concurrent use.
    /// </remarks>
    public sealed class SmbOpenCloser
    {
        #region Public-Members

        /// <summary>
        /// What the library does not have, or null when opens can be closed.
        /// </summary>
        public static string? Missing
        {
            get
            {
                return _Missing;
            }
        }

        #endregion

        #region Private-Members

        private const BindingFlags _Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        // An open can go from one connection to the detached ones, or back, while it is looked for.
        private const int _Attempts = 3;
        private static readonly FieldInfo? _Sessions = null;
        private static readonly PropertyInfo? _Opens = null;
        private static readonly PropertyInfo? _OpenId = null;
        private static readonly MethodInfo? _Close = null;
        private static readonly FieldInfo? _State = null;
        private static readonly PropertyInfo? _Hosts = null;
        private static readonly PropertyInfo? _Detached = null;
        private static readonly PropertyInfo? _DetachedId = null;
        private static readonly PropertyInfo? _PersistentId = null;
        private static readonly MethodInfo? _Take = null;
        private static readonly MethodInfo? _Release = null;
        private static readonly string? _Missing = null;

        #endregion

        #region Constructors-and-Factories

        static SmbOpenCloser()
        {
            try
            {
                Type host = typeof(OpenCifsServerHost);
                Type state = typeof(OpenCifsServerSharedState);
                _Sessions = host.GetField("_Sessions", _Members) ?? throw new MissingFieldException(host.FullName, "_Sessions");
                _State = host.GetField("_SharedState", _Members) ?? throw new MissingFieldException(host.FullName, "_SharedState");
                Type session = _Sessions.FieldType.GetGenericArguments()[1];
                _Opens = Property(session, "Opens");
                Type open = _Opens.PropertyType.GetGenericArguments()[1];
                _OpenId = Property(open, "SharedOpenId");
                _Close = Method(host, "CloseOpenRecordAsync", session, typeof(ulong), typeof(CancellationToken), typeof(bool));
                _Hosts = Property(state, "Hosts");
                _Detached = Property(state, "DetachedDurableOpensSnapshot");
                Type durable = _Detached.PropertyType.GetElementType() ?? throw new MissingMemberException(state.FullName, "DetachedDurableOpensSnapshot");
                _DetachedId = Property(durable, "SharedOpenId");
                _PersistentId = Property(durable, "PersistentFileId");
                _Take = Method(state, "TryTakeDetachedDurableOpen", typeof(ulong), durable.MakeByRefType());
                _Release = Method(host, "ReleaseDetachedDurableOpenAsync", durable, typeof(CancellationToken));
            }
            catch (Exception ex) when (ex is MissingMemberException || ex is IndexOutOfRangeException || ex is AmbiguousMatchException)
            {
                _Missing = ex.Message;
            }
        }

        private SmbOpenCloser()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Close an open, wherever it is: on a connection, or kept for a client whose connection was lost.
        /// </summary>
        /// <param name="host">A host of the server that has the open.</param>
        /// <param name="openId">The open's ID in the shared state store.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the server does not have it.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        /// <exception cref="NotSupportedException"><see cref="Missing"/> is not null.</exception>
        public static async Task<bool> CloseAsync(OpenCifsServerHost host, string openId, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(host);
            ArgumentException.ThrowIfNullOrEmpty(openId);
            if (_Missing != null) throw new NotSupportedException(_Missing);
            object state = _State!.GetValue(host)!;
            for (int attempt = 0; attempt < _Attempts; attempt++)
            {
                foreach (object connected in HostsOf(state, host))
                {
                    foreach (object session in Values(_Sessions!.GetValue(connected)!))
                    {
                        foreach (DictionaryEntry entry in Entries(_Opens!.GetValue(session)!))
                        {
                            if (!String.Equals((string?)_OpenId!.GetValue(entry.Value), openId, StringComparison.Ordinal)) continue;
                            await ((Task)_Close!.Invoke(connected, new object[] { session, entry.Key, token, false })!).ConfigureAwait(false);
                            return true;
                        }
                    }
                }
                foreach (object durable in (Array)_Detached!.GetValue(state)!)
                {
                    if (!String.Equals((string?)_DetachedId!.GetValue(durable), openId, StringComparison.Ordinal)) continue;
                    object?[] arguments = new object?[] { _PersistentId!.GetValue(durable), null };
                    if (!(bool)_Take!.Invoke(state, arguments)! || arguments[1] == null) break;
                    await ((Task)_Release!.Invoke(host, new object[] { arguments[1]!, token })!).ConfigureAwait(false);
                    return true;
                }
            }
            return false;
        }

        #endregion

        #region Private-Methods

        private static List<object> HostsOf(object state, OpenCifsServerHost self)
        {
            List<object> hosts = new List<object> { self };
            foreach (object host in (IEnumerable)_Hosts!.GetValue(state)!)
            {
                if (!ReferenceEquals(host, self)) hosts.Add(host);
            }
            return hosts;
        }

        private static List<object> Values(object dictionary)
        {
            List<object> values = new List<object>();
            foreach (object value in ((IDictionary)dictionary).Values) values.Add(value);
            return values;
        }

        private static List<DictionaryEntry> Entries(object dictionary)
        {
            List<DictionaryEntry> entries = new List<DictionaryEntry>();
            IDictionaryEnumerator all = ((IDictionary)dictionary).GetEnumerator();
            while (all.MoveNext()) entries.Add(all.Entry);
            return entries;
        }

        private static PropertyInfo Property(Type type, string name)
        {
            return type.GetProperty(name, _Members) ?? throw new MissingMemberException(type.FullName, name);
        }

        private static MethodInfo Method(Type type, string name, params Type[] arguments)
        {
            return type.GetMethod(name, _Members, arguments) ?? throw new MissingMethodException(type.FullName, name);
        }

        #endregion
    }
}
