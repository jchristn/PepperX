namespace PepperX.Core.Analytics
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using PepperX.Core.Enums;

    /// <summary>
    /// Resolves the analytics series handle of every operation once (M25.2, M25.3): REST route templates (cached
    /// per matched route, normalized with <see cref="RestRouteNormalizer"/> otherwise), S3, WebSocket, and MCP
    /// operation names, and RESP commands, which get an <c>AnalyticsOperationId</c> when the command table is
    /// built so a RESP command resolves its handle with an array read. Also knows, per RESP command, whether it is
    /// <c>@blocking</c> (left out of latency percentiles by default) and its command family (the data-type ACL
    /// category, derived at query time). Thread-safe.
    /// </summary>
    public sealed class AnalyticsOperationRegistry
    {
        #region Public-Members

        /// <summary>
        /// The recorder the handles belong to.
        /// </summary>
        public AnalyticsRecorder Recorder { get; }

        /// <summary>
        /// The handle of RESP commands that are not in the command table: <c>(unknown)</c>.
        /// </summary>
        public AnalyticsSeriesHandle RespUnknown { get; }

        #endregion

        #region Private-Members

        private static readonly HashSet<string> _GenericCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "@read", "@write", "@fast", "@slow", "@dangerous", "@blocking", "@all"
        };

        private readonly object _Lock = new object();
        private readonly ConcurrentDictionary<object, AnalyticsSeriesHandle> _RestByRoute = new ConcurrentDictionary<object, AnalyticsSeriesHandle>(ReferenceEqualityComparer.Instance);
        private readonly ConcurrentDictionary<string, AnalyticsSeriesHandle> _RestByPath = new ConcurrentDictionary<string, AnalyticsSeriesHandle>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, AnalyticsSeriesHandle>[] _Named = new ConcurrentDictionary<string, AnalyticsSeriesHandle>[(int)AnalyticsProtocolEnum.Smb + 1];
        private readonly ConcurrentDictionary<string, int> _RespIds = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, bool> _RespBlocking = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, string> _RespFamilies = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private AnalyticsSeriesHandle?[] _RespHandles = new AnalyticsSeriesHandle?[256];
        private string[] _RespNames = new string[256];
        private int _RespCount = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="recorder">Recorder.</param>
        public AnalyticsOperationRegistry(AnalyticsRecorder recorder)
        {
            Recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
            for (int i = 0; i < _Named.Length; i++) _Named[i] = new ConcurrentDictionary<string, AnalyticsSeriesHandle>(StringComparer.Ordinal);
            RespUnknown = recorder.GetSeries(AnalyticsProtocolEnum.Resp, AnalyticsRecorder.UnknownOperation);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The handle of a REST request. With a matched route object (Watson's <c>HttpContextBase.Route</c>) the
        /// handle is cached per route and method; otherwise the raw path is normalized.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="route">Matched route object, or null.</param>
        /// <param name="template">The matched route's path template, or null.</param>
        /// <param name="rawPath">Raw path without query string.</param>
        /// <returns>Handle.</returns>
        public AnalyticsSeriesHandle Rest(string method, object? route, string? template, string? rawPath)
        {
            AnalyticsSeriesHandle? handle;
            if (route != null && !String.IsNullOrEmpty(template))
            {
                if (_RestByRoute.TryGetValue(route, out handle) && handle.Operation.StartsWith(method, StringComparison.Ordinal)) return handle;
                handle = Recorder.GetSeries(AnalyticsProtocolEnum.Rest, RestRouteNormalizer.OperationName(method, template));
                _RestByRoute[route] = handle;
                return handle;
            }

            string path = rawPath ?? "/";
            string key = method + " " + path;
            if (_RestByPath.TryGetValue(key, out handle)) return handle;
            handle = Recorder.GetSeries(AnalyticsProtocolEnum.Rest, RestRouteNormalizer.OperationName(method, RestRouteNormalizer.Normalize(path)));
            if (_RestByPath.Count < 10000) _RestByPath[key] = handle;
            return handle;
        }

        /// <summary>
        /// The handle of a named operation of a protocol (S3, WebSockets, MCP, NFS, SMB), cached.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="operation">Operation name.</param>
        /// <returns>Handle.</returns>
        public AnalyticsSeriesHandle Get(AnalyticsProtocolEnum protocol, string? operation)
        {
            string name = String.IsNullOrEmpty(operation) ? AnalyticsRecorder.UnknownOperation : operation;
            ConcurrentDictionary<string, AnalyticsSeriesHandle> map = _Named[(int)protocol];
            AnalyticsSeriesHandle? handle;
            if (map.TryGetValue(name, out handle)) return handle;
            handle = Recorder.GetSeries(protocol, name);
            map[name] = handle;
            return handle;
        }

        /// <summary>
        /// Register a RESP command (or subcommand) of the command table and return its operation id. The operation
        /// name is the command name in upper case with subcommands as <c>commandstats</c> writes them
        /// (<c>CONFIG|GET</c>). Registering the same name again returns the same id.
        /// </summary>
        /// <param name="name">Command name.</param>
        /// <param name="aclCategories">ACL categories (<c>@blocking</c>, <c>@string</c>, ...).</param>
        /// <returns>Operation id.</returns>
        public int RegisterRespCommand(string name, IReadOnlyList<string>? aclCategories)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            string upper = name.ToUpperInvariant();
            lock (_Lock)
            {
                int existing;
                if (_RespIds.TryGetValue(upper, out existing)) return existing;
                int id = _RespCount;
                if (id == _RespHandles.Length)
                {
                    AnalyticsSeriesHandle?[] grown = new AnalyticsSeriesHandle?[_RespHandles.Length * 2];
                    Array.Copy(_RespHandles, grown, _RespHandles.Length);
                    string[] names = new string[_RespNames.Length * 2];
                    Array.Copy(_RespNames, names, _RespNames.Length);
                    _RespNames = names;
                    Volatile.Write(ref _RespHandles, grown);
                }
                _RespNames[id] = upper;
                _RespIds[upper] = id;
                bool blocking = false;
                string family = "@other";
                if (aclCategories != null)
                {
                    foreach (string category in aclCategories)
                    {
                        if (String.Equals(category, "@blocking", StringComparison.OrdinalIgnoreCase)) blocking = true;
                        else if (family == "@other" && !_GenericCategories.Contains(category)) family = category.ToLowerInvariant();
                    }
                }
                _RespBlocking[upper] = blocking;
                _RespFamilies[upper] = family;
                Volatile.Write(ref _RespCount, id + 1);
                return id;
            }
        }

        /// <summary>
        /// The handle of a RESP command by operation id, resolved on first use. An unknown id gives
        /// <see cref="RespUnknown"/>.
        /// </summary>
        /// <param name="operationId">Operation id from <see cref="RegisterRespCommand"/>.</param>
        /// <returns>Handle.</returns>
        public AnalyticsSeriesHandle Resp(int operationId)
        {
            AnalyticsSeriesHandle?[] handles = Volatile.Read(ref _RespHandles);
            if ((uint)operationId >= (uint)Volatile.Read(ref _RespCount) || (uint)operationId >= (uint)handles.Length) return RespUnknown;
            AnalyticsSeriesHandle? handle = Volatile.Read(ref handles[operationId]);
            if (handle != null) return handle;
            handle = Recorder.GetSeries(AnalyticsProtocolEnum.Resp, _RespNames[operationId]);
            Volatile.Write(ref handles[operationId], handle);
            return handle;
        }

        /// <summary>
        /// Whether an operation is a blocking RESP command (<c>@blocking</c>), whose time includes its wait.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="operation">Operation name.</param>
        /// <returns>True for a blocking RESP command.</returns>
        public bool IsBlocking(AnalyticsProtocolEnum protocol, string? operation)
        {
            if (protocol != AnalyticsProtocolEnum.Resp || String.IsNullOrEmpty(operation)) return false;
            bool blocking;
            return _RespBlocking.TryGetValue(operation, out blocking) && blocking;
        }

        /// <summary>
        /// The command family of a RESP operation: its data-type ACL category (<c>@string</c>, <c>@hash</c>, ...),
        /// or <c>@other</c>.
        /// </summary>
        /// <param name="operation">Operation name.</param>
        /// <returns>Family.</returns>
        public string CommandFamily(string? operation)
        {
            if (String.IsNullOrEmpty(operation)) return "@other";
            string? family;
            return _RespFamilies.TryGetValue(operation, out family) ? family : "@other";
        }

        #endregion
    }
}
