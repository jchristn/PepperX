namespace PepperX.Core.Scripting
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// <c>EVAL</c>, <c>EVALSHA</c>, and their read-only forms. It is a data-type command so that a script in <c>MULTI</c> runs
    /// inside the transaction, as its other commands do.
    /// </summary>
    public sealed class ScriptCommand : DataTypeCommand
    {
        #region Public-Members

        /// <summary>
        /// The arguments.
        /// </summary>
        public ScriptCommandRequest Script { get; }

        /// <summary>
        /// Whether <see cref="ScriptCommandRequest.Script"/> is a SHA-1.
        /// </summary>
        public bool IsSha { get; }

        /// <summary>
        /// Whether the caller used a read-only form, whose scripts may not write.
        /// </summary>
        public bool IsReadOnly { get; }

        /// <inheritdoc />
        public override bool IsContainerWide => !IsShared;

        /// <inheritdoc />
        public override bool MayWrite => true;

        /// <inheritdoc />
        public override bool ReachesOtherDatabases => Prepared != null && Prepared.Code.ReachReason != null;

        #endregion

        #region Internal-Members

        /// <summary>The whole command, for <c>FUNCTION STATS</c>.</summary>
        internal IReadOnlyList<byte[]> Command { get; }

        /// <summary>
        /// The compiled script of a command in a transaction, which holds its slot and compiles its scripts before it takes locks.
        /// Null for a command on its own.
        /// </summary>
        internal ScriptDefinition? Prepared { get; set; } = null;

        /// <summary>
        /// Why the script runs alone in its container in Memory mode, or null when it holds only the keys it declares.
        /// </summary>
        internal string? ExclusiveReason { get; set; } = "it is not prepared";

        /// <summary>
        /// Whether the script holds only the keys it declares.
        /// </summary>
        internal bool IsShared => ExclusiveReason == null;

        /// <summary>The transaction that the script is part of, or null.</summary>
        internal ScriptBatch? Batch { get; set; } = null;

        /// <summary>Stops the script and the transaction that it is part of, or null when each run has its own.</summary>
        internal ScriptControl? Control { get; set; } = null;

        /// <summary>Why a command in a transaction has no script to run, or null. Running the command throws it.</summary>
        internal CommandException? PreparationError { get; set; } = null;

        /// <summary>Whether the command calls a function (<c>FCALL</c>) and not a script.</summary>
        internal bool IsFunction { get; set; } = false;

        /// <summary>What is wrong with the arguments, or null. Redis looks for the function first.</summary>
        internal CommandException? ArgumentError { get; set; } = null;

        /// <summary>Whether a transaction with this script waits for memory, see <see cref="ScriptExecutionRequest.WaitsForMemory"/>.</summary>
        internal bool WaitsForMemory => PreparationError == null && !IsReadOnly && (Prepared == null || (Prepared.NeedsMemory && (Prepared.Flags & (ScriptFlagsEnum.NoWrites | ScriptFlagsEnum.AllowOom)) == 0));

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="spec">Table entry.</param>
        /// <param name="request">Arguments.</param>
        /// <param name="command">The whole command.</param>
        /// <param name="isSha">Whether the script is given by its SHA-1.</param>
        /// <param name="isReadOnly">Whether the script may not write.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        internal ScriptCommand(DataTypeCommandSpec spec, ScriptCommandRequest request, IReadOnlyList<byte[]> command, bool isSha, bool isReadOnly) : base(spec, request)
        {
            Script = request;
            Command = command ?? throw new ArgumentNullException(nameof(command));
            IsSha = isSha;
            IsReadOnly = isReadOnly;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override Task<CommandReply> ExecuteAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(engine);
            ArgumentNullException.ThrowIfNull(context);
            if (PreparationError != null) throw PreparationError;
            if (context.Scripts == null) throw new CommandException("ERR scripts cannot run here");
            return context.Scripts.Service.RunAsync(engine, context, this, token);
        }

        #endregion
    }
}
