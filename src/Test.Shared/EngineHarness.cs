namespace Test.Shared
{
    using System;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Memory;

    /// <summary>
    /// Runs Redis commands against a <see cref="MemoryDataTypeEngine"/> over a store, through the same parser and
    /// command objects the RESP handler dispatches (M9), for the Memory suites that need the engine.
    /// </summary>
    public sealed class EngineHarness : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The store.
        /// </summary>
        public MemoryStore Store { get; }

        /// <summary>
        /// The engine.
        /// </summary>
        public MemoryDataTypeEngine Engine { get; }

        /// <summary>
        /// The context for database 0 (container <see cref="ContainerId"/>).
        /// </summary>
        public DataTypeContext Context { get; }

        /// <summary>
        /// The container id the context addresses.
        /// </summary>
        public string ContainerId { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a store (not owned).
        /// </summary>
        /// <param name="store">Store.</param>
        /// <param name="events">Event bus, or null.</param>
        public EngineHarness(MemoryStore store, ObjectEventBus? events = null)
        {
            Store = store ?? throw new ArgumentNullException(nameof(store));
            Engine = new MemoryDataTypeEngine(store, events);
            ContainerId = "eh" + Guid.NewGuid().ToString("N").Substring(0, 12);
            Context = new DataTypeContext(new DataTypeContainer(ContainerId, ContainerId, null));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run one command.
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Reply.</returns>
        public async Task<CommandReply> RunAsync(params string[] args)
        {
            return await RunAsync(Context, CancellationToken.None, args).ConfigureAwait(false);
        }

        /// <summary>
        /// Run one command with a context.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Reply.</returns>
        public async Task<CommandReply> RunAsync(DataTypeContext context, CancellationToken token, params string[] args)
        {
            try
            {
                return await DataTypeCommandParser.Parse(args).ExecuteAsync(Engine, context, token).ConfigureAwait(false);
            }
            catch (PepperX.Core.Exceptions.CommandException ex)
            {
                return CommandReply.Error(ex.Message);
            }
        }

        /// <summary>
        /// Run a command that must succeed.
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Reply.</returns>
        public async Task<CommandReply> OkAsync(params string[] args)
        {
            CommandReply reply = await RunAsync(args).ConfigureAwait(false);
            if (reply.IsError) throw new Exception("Assertion failed: " + String.Join(" ", args) + " returned " + Text(reply));
            return reply;
        }

        /// <summary>
        /// The text of a bulk or simple reply, the error text of an error, or "(nil)".
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <returns>Text.</returns>
        public static string Text(CommandReply reply)
        {
            if (reply.IsNull) return "(nil)";
            if (reply.Kind == CommandReplyKindEnum.Integer) return reply.Integer.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return reply.Bytes == null ? String.Empty : Encoding.UTF8.GetString(reply.Bytes);
        }

        /// <summary>
        /// The live entry for a key in the harness container, or null.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>Entry.</returns>
        public MemoryEntry? Entry(string key)
        {
            MemoryContainer? container = Store.GetContainer(ContainerId);
            if (container == null) return null;
            MemoryEntry? entry = Store.GetEntryIncludingExpired(container, key);
            return entry == null || entry.Removed ? null : entry;
        }

        /// <summary>
        /// Dispose the engine (the store is the caller's).
        /// </summary>
        public void Dispose()
        {
            Engine.Dispose();
        }

        #endregion
    }
}
