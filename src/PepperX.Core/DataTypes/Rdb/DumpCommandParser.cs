namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses <c>DUMP</c> and <c>RESTORE</c> into requests with Redis's errors. Not yet listed in
    /// <see cref="DataTypeCommandParser"/> (M11F-02 registers <see cref="Specs"/>); until then use <see cref="TryParse(CommandArguments, out DataTypeCommand?)"/>.
    /// The commands run against an engine implementing <see cref="IDumpEngine"/>.
    /// </summary>
    public static class DumpCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The command table entries (Redis: <c>DUMP</c> arity 2, readonly; <c>RESTORE</c> arity -4, write denyoom).
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("DUMP", 2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly, ParseDump),
            new DataTypeCommandSpec("RESTORE", -4, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseRestore)
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse <c>DUMP</c> or <c>RESTORE</c>, checking arity as <see cref="DataTypeCommandParser.Parse(CommandArguments)"/> does.
        /// </summary>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <param name="command">The parsed command, or null when the name is neither.</param>
        /// <returns>True when the command is <c>DUMP</c> or <c>RESTORE</c>.</returns>
        /// <exception cref="CommandException">Wrong arity or invalid options, with Redis's text.</exception>
        public static bool TryParse(CommandArguments args, out DataTypeCommand? command)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            command = null;
            if (args.Count == 0) return false;
            string name = args.Name;
            foreach (DataTypeCommandSpec spec in Specs)
            {
                if (!String.Equals(spec.Name, name, StringComparison.Ordinal)) continue;
                if (!spec.AcceptsArgumentCount(args.Count)) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
                command = spec.Parse(args);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Parse <c>DUMP</c> or <c>RESTORE</c> given as text arguments (UTF-8).
        /// </summary>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <param name="command">The parsed command, or null.</param>
        /// <returns>True when the command is <c>DUMP</c> or <c>RESTORE</c>.</returns>
        public static bool TryParse(string[] args, out DataTypeCommand? command)
        {
            return TryParse(CommandArguments.FromStrings(args), out command);
        }

        #endregion

        #region Private-Methods

        private static IDumpEngine AsDumpEngine(IDataTypeEngine engine)
        {
            IDumpEngine? dump = engine as IDumpEngine;
            if (dump == null) throw new NotSupportedException("The engine does not implement DUMP and RESTORE.");
            return dump;
        }

        private static DataTypeCommand ParseDump(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, DumpResult>(spec, request,
                (e, c, r, t) => AsDumpEngine(e).DumpAsync(c, r, t), DumpReplies.Dump);
        }

        private static DataTypeCommand ParseRestore(CommandArguments args, DataTypeCommandSpec spec)
        {
            RestoreRequest request = new RestoreRequest
            {
                Key = args.Key(1),
                Payload = args.Bytes(3)
            };
            for (int j = 4; j < args.Count; j++)
            {
                int additional = args.Count - j - 1;
                if (args.Is(j, "REPLACE"))
                {
                    request.Replace = true;
                }
                else if (args.Is(j, "ABSTTL"))
                {
                    request.AbsoluteTtl = true;
                }
                else if (args.Is(j, "IDLETIME") && additional >= 1 && !request.Frequency.HasValue)
                {
                    long idle = args.Long(j + 1);
                    if (idle < 0) throw new CommandException(RestoreRequest.InvalidIdleTimeError);
                    request.IdleTimeSeconds = idle;
                    j++;
                }
                else if (args.Is(j, "FREQ") && additional >= 1 && !request.IdleTimeSeconds.HasValue)
                {
                    long freq = args.Long(j + 1);
                    if (freq < 0 || freq > 255) throw new CommandException(RestoreRequest.InvalidFrequencyError);
                    request.Frequency = (int)freq;
                    j++;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }

            long ttl;
            if (!CommandArguments.TryParseLong(args.Span(2), out ttl)) request.TtlError = RedisErrors.NotInteger;
            else if (ttl < 0) request.TtlError = RestoreRequest.InvalidTtlError;
            else request.Ttl = ttl;

            return new DataTypeCommand<RestoreRequest, OkResult>(spec, request,
                (e, c, r, t) => AsDumpEngine(e).RestoreAsync(c, r, t), DumpReplies.Restore);
        }

        #endregion
    }
}
