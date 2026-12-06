namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using Test.Shared.Suites.EngineContract;

    /// <summary>
    /// The workers of a contention case (<see cref="RespFamilyCases.Contention"/>): two Durable engines over one
    /// container, or RESP3 connections to the Memory shared server. Worker <c>i</c> runs on node <c>i % 2</c> or on
    /// connection <c>i % count</c>. Keys are named through <see cref="Key"/> so Memory runs stay in their prefix.
    /// </summary>
    internal sealed class ContentionNodes
    {
        #region Internal-Members

        /// <summary>
        /// True when the workers are two Durable nodes.
        /// </summary>
        internal bool TwoNodes => _Engine1 != null;

        #endregion

        #region Private-Members

        private readonly IDataTypeEngine? _Engine1;
        private readonly IDataTypeEngine? _Engine2;
        private readonly DataTypeContext? _Context;
        private readonly List<RawResp>? _Clients;
        private readonly SemaphoreSlim[]? _Gates;
        private readonly string _Prefix;

        // Two Durable nodes share one PostgreSQL server: at most 16 engine calls at once keeps the pools small.
        private readonly SemaphoreSlim _EngineGate = new SemaphoreSlim(16, 16);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Two Durable nodes.
        /// </summary>
        internal ContentionNodes(IDataTypeEngine engine1, IDataTypeEngine engine2, DataTypeContext context)
        {
            _Engine1 = engine1;
            _Engine2 = engine2;
            _Context = context;
            _Prefix = "c:";
        }

        /// <summary>
        /// RESP3 connections to one server.
        /// </summary>
        internal ContentionNodes(string prefix, List<RawResp> clients)
        {
            _Prefix = prefix;
            _Clients = clients;
            _Gates = new SemaphoreSlim[clients.Count];
            for (int i = 0; i < clients.Count; i++) _Gates[i] = new SemaphoreSlim(1, 1);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A key name for this run.
        /// </summary>
        internal string Key(string name)
        {
            return _Prefix + name;
        }

        /// <summary>
        /// Run a command for worker <paramref name="i"/> and return its RESP3 reply.
        /// </summary>
        internal async Task<string> Run(int i, CancellationToken ct, params string[] args)
        {
            if (_Engine1 != null && _Engine2 != null && _Context != null)
            {
                await _EngineGate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    return await EngineScript.ExecuteAsync(i % 2 == 0 ? _Engine1 : _Engine2, _Context, args, ct).ConfigureAwait(false);
                }
                finally
                {
                    _EngineGate.Release();
                }
            }
            if (_Clients == null || _Gates == null) throw new InvalidOperationException("No workers.");
            int slot = i % _Clients.Count;
            await _Gates[slot].WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await _Clients[slot].CommandAsync(args).ConfigureAwait(false);
            }
            finally
            {
                _Gates[slot].Release();
            }
        }

        #endregion
    }
}
