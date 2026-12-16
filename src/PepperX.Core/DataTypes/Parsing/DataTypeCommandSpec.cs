namespace PepperX.Core.DataTypes.Parsing
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// One data-type command in the shared command table: its name, Redis arity and flags, family, and parser.
    /// The table (<see cref="DataTypeCommandParser.Specs"/>) is the single source the RESP command table (M9),
    /// <c>COMMAND INFO</c>, and the command endpoints' allow list build on. Immutable.
    /// </summary>
    public sealed class DataTypeCommandSpec
    {
        #region Public-Members

        /// <summary>
        /// Upper-case command name (<c>HSET</c>); for a subcommand, Redis's full name in upper case
        /// (<c>XGROUP|CREATE</c>).
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// The command name in lower case (the telemetry attribute <c>pepperx.command</c>), computed once.
        /// </summary>
        public string LowerName { get; }

        /// <summary>
        /// Redis arity, counting the command name: positive means exactly, negative means at least the absolute
        /// value. Checked by <see cref="DataTypeCommandParser.Parse(IReadOnlyList{ReadOnlyMemory{byte}})"/>
        /// before the family parser runs.
        /// </summary>
        public int Arity { get; }

        /// <summary>
        /// Family.
        /// </summary>
        public DataTypeFamilyEnum Family { get; }

        /// <summary>
        /// Flags.
        /// </summary>
        public DataTypeCommandFlagsEnum Flags { get; }

        /// <summary>
        /// Subcommands of a container command (<c>XGROUP</c>, <c>XINFO</c>, <c>OBJECT</c>, <c>MEMORY</c>), each with
        /// its own arity and flags; empty otherwise. The parent's parser dispatches to them.
        /// </summary>
        public IReadOnlyList<DataTypeCommandSpec> Subcommands { get; }

        /// <summary>
        /// Whether the command may block.
        /// </summary>
        public bool IsBlocking => (Flags & DataTypeCommandFlagsEnum.Blocking) != 0;

        /// <summary>
        /// Whether the command may write.
        /// </summary>
        public bool IsWrite => (Flags & DataTypeCommandFlagsEnum.Write) != 0;

        /// <summary>
        /// True when the command is declared never to modify data. Not the opposite of <see cref="IsWrite"/>: a command may
        /// declare neither.
        /// </summary>
        public bool IsReadOnly => (Flags & DataTypeCommandFlagsEnum.ReadOnly) != 0 && !IsWrite;

        /// <summary>
        /// Whether the command works on the whole container (D9 container gate, write side).
        /// </summary>
        public bool IsContainerWide => (Flags & DataTypeCommandFlagsEnum.ContainerWide) != 0;

        #endregion

        #region Private-Members

        private readonly Func<CommandArguments, DataTypeCommandSpec, DataTypeCommand> _Parser;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Upper-case name.</param>
        /// <param name="arity">Redis arity.</param>
        /// <param name="family">Family.</param>
        /// <param name="flags">Flags.</param>
        /// <param name="parser">Parser: receives the arguments (index 0 is the command name) and this spec.</param>
        /// <param name="subcommands">Subcommands, or null.</param>
        public DataTypeCommandSpec(string name, int arity, DataTypeFamilyEnum family, DataTypeCommandFlagsEnum flags, Func<CommandArguments, DataTypeCommandSpec, DataTypeCommand> parser, IReadOnlyList<DataTypeCommandSpec>? subcommands = null)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            if (arity == 0) throw new ArgumentOutOfRangeException(nameof(arity));
            Name = name.ToUpperInvariant();
            LowerName = name.ToLowerInvariant();
            Arity = arity;
            Family = family;
            Flags = flags;
            _Parser = parser ?? throw new ArgumentNullException(nameof(parser));
            Subcommands = subcommands ?? Array.Empty<DataTypeCommandSpec>();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether an argument count (including the command name) satisfies the arity.
        /// </summary>
        /// <param name="count">Argument count.</param>
        /// <returns>True when acceptable.</returns>
        public bool AcceptsArgumentCount(int count)
        {
            return Arity > 0 ? count == Arity : count >= -Arity;
        }

        /// <summary>
        /// Run the parser (arity already checked).
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <returns>Parsed command.</returns>
        public DataTypeCommand Parse(CommandArguments args)
        {
            return _Parser(args, this);
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return Name;
        }

        #endregion
    }
}
