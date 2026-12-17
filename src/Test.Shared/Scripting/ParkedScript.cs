namespace Test.Shared.Scripting
{
    using System;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Memory;
    using PepperX.Core.Scripting;

    /// <summary>
    /// A script in a Memory store that runs some commands, then stands still until it is told to finish, and runs some more. A real
    /// script that shares its database is too short to look at it from outside.
    /// </summary>
    internal sealed class ParkedScript
    {
        #region Internal-Members

        /// <summary>Whether it counts as a function.</summary>
        internal bool IsFunction { get; set; } = false;

        /// <summary>The run, once it started.</summary>
        internal Task? Running { get; private set; } = null;

        #endregion

        #region Private-Members

        private readonly MemoryDataTypeEngine _Engine;
        private readonly DataTypeContext _Context;
        private readonly bool _Shared;
        private readonly string[][] _Before;
        private readonly string[][] _After;
        private readonly DataTypeLockKey[] _Keys;
        private readonly TaskCompletionSource<bool> _Inside = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _Finish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Store.</param>
        /// <param name="container">Container.</param>
        /// <param name="shared">Whether it holds only its keys.</param>
        /// <param name="before">Commands before it stands still.</param>
        /// <param name="after">Commands after that.</param>
        /// <param name="keys">Declared keys.</param>
        internal ParkedScript(MemoryStore store, MemoryContainer container, bool shared, string[][] before, string[][] after, params string[] keys)
        {
            _Engine = new MemoryDataTypeEngine(store, null);
            _Context = new DataTypeContext(new DataTypeContainer(container.Id, container.GetName(), null));
            _Shared = shared;
            _Before = before;
            _After = after;
            _Keys = keys.Select(k => new DataTypeLockKey(container.Id, k)).ToArray();
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Start it, and wait until it stands still.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task StartAsync(CancellationToken token)
        {
            ScriptExecutionRequest request = new ScriptExecutionRequest(async (session, inner) =>
            {
                foreach (string[] command in _Before) await session.ExecuteAsync(DataTypeCommandParser.Parse(command), inner).ConfigureAwait(false);
                _Inside.TrySetResult(true);
                await _Finish.Task.ConfigureAwait(false);
                foreach (string[] command in _After) await session.ExecuteAsync(DataTypeCommandParser.Parse(command), inner).ConfigureAwait(false);
                return CommandReply.Int(1);
            })
            {
                Keys = _Keys,
                TouchesOnlyKeys = _Shared,
                IsFunction = IsFunction
            };
            Running = Task.Run(() => _Engine.ScriptExecuteAsync(_Context, request, token), token);
            Task first = await Task.WhenAny(_Inside.Task, Running).WaitAsync(TimeSpan.FromSeconds(60), token).ConfigureAwait(false);
            await first.ConfigureAwait(false);
        }

        /// <summary>
        /// Let it go on.
        /// </summary>
        internal void Finish()
        {
            _Finish.TrySetResult(true);
        }

        #endregion
    }
}
