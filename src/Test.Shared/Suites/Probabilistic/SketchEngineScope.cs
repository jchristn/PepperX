namespace Test.Shared.Suites.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;

    /// <summary>
    /// One test case's view of a real data-type engine for the probabilistic suites: the Memory engine over a fresh
    /// store, or the Durable engine over a fresh container of the suite's database, with a context, a subscription
    /// to the engine's events, and helpers that run commands through <see cref="DataTypeCommandParser"/>.
    /// </summary>
    internal sealed class SketchEngineScope : IDisposable
    {
        #region Internal-Members

        internal TestTargetEnum Target { get; }

        internal IDataTypeEngine Engine { get; }

        internal DataTypeContext Context { get; }

        /// <summary>The store (Memory target only).</summary>
        internal MemoryStore? Store { get; }

        /// <summary>The metadata driver (Durable target only).</summary>
        internal IMetadataDatabaseDriver? Driver { get; }

        /// <summary>The service stack (Durable target only).</summary>
        internal ServiceStack? Stack { get; }

        #endregion

        #region Private-Members

        private readonly ObjectEventSubscription _Events;
        private readonly ObjectEventBus? _OwnedBus;
        private readonly EngineHarness? _Harness;

        #endregion

        #region Constructors-and-Factories

        private SketchEngineScope(TestTargetEnum target, IDataTypeEngine engine, DataTypeContext context, ObjectEventBus bus, ObjectEventBus? ownedBus, EngineHarness? harness, MemoryStore? store, ServiceStack? stack)
        {
            Target = target;
            Engine = engine;
            Context = context;
            Context.ReplyProtocol = ReplyProtocolEnum.Resp3;
            _OwnedBus = ownedBus;
            _Harness = harness;
            Store = store;
            Stack = stack;
            Driver = stack?.Db;
            _Events = bus.Subscribe(new ObjectEventFilter { Containers = new List<string> { context.Container.Name } });
        }

        /// <summary>
        /// A Memory engine over a fresh store.
        /// </summary>
        /// <returns>Scope.</returns>
        internal static SketchEngineScope Memory()
        {
            ObjectEventBus bus = new ObjectEventBus(new PepperX.Core.Settings.NotificationSettings(), "sketch-test");
            MemoryStore store = TestTarget.NewStore();
            EngineHarness harness = new EngineHarness(store, bus);
            return new SketchEngineScope(TestTargetEnum.Memory, harness.Engine, harness.Context, bus, bus, harness, store, null);
        }

        /// <summary>
        /// A Durable engine over a fresh container of a service stack.
        /// </summary>
        /// <param name="stack">Stack.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Scope.</returns>
        internal static async Task<SketchEngineScope> DurableAsync(ServiceStack stack, CancellationToken token)
        {
            ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, token).ConfigureAwait(false);
            return Existing(stack, new DataTypeContainer(c.Id, c.Name, 0));
        }

        /// <summary>
        /// A Durable engine over an existing container of a service stack.
        /// </summary>
        /// <param name="stack">Stack.</param>
        /// <param name="container">Container.</param>
        /// <returns>Scope.</returns>
        internal static SketchEngineScope Existing(ServiceStack stack, DataTypeContainer container)
        {
            return new SketchEngineScope(TestTargetEnum.Durable, stack.CreateEngine(), new DataTypeContext(container), stack.Events, null, null, null, stack);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Run a command given as text (UTF-8 arguments) and return its wire text in the context's protocol.
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Wire text; an error is <c>-message\r\n</c>.</returns>
        internal Task<string> RunAsync(params string[] args)
        {
            return ExecuteAsync(Engine, Bytes(args), CancellationToken.None);
        }

        /// <summary>
        /// Run a command given as byte arguments.
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Wire text.</returns>
        internal Task<string> RunBytesAsync(byte[][] args, CancellationToken token)
        {
            return ExecuteAsync(Engine, args, token);
        }

        private static byte[][] Bytes(string[] args)
        {
            byte[][] bytes = new byte[args.Length][];
            for (int i = 0; i < args.Length; i++) bytes[i] = Encoding.UTF8.GetBytes(args[i]);
            return bytes;
        }

        private async Task<string> ExecuteAsync(IDataTypeEngine engine, byte[][] args, CancellationToken token)
        {
            List<ReadOnlyMemory<byte>> list = new List<ReadOnlyMemory<byte>>(args.Length);
            foreach (byte[] a in args) list.Add(a);
            try
            {
                DataTypeCommand command = DataTypeCommandParser.Parse(list);
                CommandReply reply = await command.ExecuteAsync(engine, Context, token).ConfigureAwait(false);
                return CommandReplyWire.Render(reply, Context.ReplyProtocol);
            }
            catch (CommandException e)
            {
                return "-" + e.Message + "\r\n";
            }
        }

        /// <summary>
        /// Run a command on a second Durable engine over the same database (nothing cached), or on this engine in
        /// Memory mode.
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Wire text.</returns>
        internal async Task<string> RunFreshAsync(params string[] args)
        {
            if (Stack == null) return await RunAsync(args).ConfigureAwait(false);
            using (IDataTypeEngine fresh = Stack.CreateEngine())
            {
                return await ExecuteAsync(fresh, Bytes(args), CancellationToken.None).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The extent id of a key, or null.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>Extent id.</returns>
        internal async Task<string?> ExtentIdAsync(string key)
        {
            ValueReadResult r = await Engine.ValueReadAsync(Context, new ValueReadRequest { Key = key }, CancellationToken.None).ConfigureAwait(false);
            return r.Exists ? r.ExtentId : null;
        }

        /// <summary>
        /// Run a command that must not fail.
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Wire text.</returns>
        internal async Task<string> OkAsync(params string[] args)
        {
            string reply = await RunAsync(args).ConfigureAwait(false);
            if (reply.StartsWith("-", StringComparison.Ordinal)) throw new InvalidOperationException(String.Join(" ", args) + " failed on " + Target + ": " + reply.TrimEnd());
            return reply;
        }

        /// <summary>
        /// Events published since the last call.
        /// </summary>
        /// <returns>Events in order.</returns>
        internal List<ObjectEvent> DrainEvents()
        {
            List<ObjectEvent> events = new List<ObjectEvent>();
            ObjectEvent? evt;
            while (_Events.Reader.TryRead(out evt)) events.Add(evt);
            return events;
        }

        /// <summary>
        /// The Memory entry of a key (Memory target only).
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>Entry or null.</returns>
        internal MemoryEntry? Entry(string key)
        {
            return _Harness?.Entry(key);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Events.Dispose();
            _Harness?.Dispose();
            if (Target == TestTargetEnum.Durable) Engine.Dispose();
            _OwnedBus?.Dispose();
        }

        #endregion
    }
}
