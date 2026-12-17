namespace PepperX.Core.Scripting
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// The table entries of the commands that run scripts. They are apart from <see cref="DataTypeCommandParser.Specs"/>, because
    /// REST, WebSockets, and MCP parse with that table and do not run scripts.
    /// </summary>
    public static class ScriptCommandParser
    {
        #region Public-Members

        /// <summary>
        /// Commands that run a script. They have no read or write flag, since what they do depends on the script.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("EVAL", -3, DataTypeFamilyEnum.Script, DataTypeCommandFlagsEnum.MovableKeys, (args, spec) => Parse(args, spec, false, false)),
            new DataTypeCommandSpec("EVAL_RO", -3, DataTypeFamilyEnum.Script, DataTypeCommandFlagsEnum.MovableKeys, (args, spec) => Parse(args, spec, false, true)),
            new DataTypeCommandSpec("EVALSHA", -3, DataTypeFamilyEnum.Script, DataTypeCommandFlagsEnum.MovableKeys, (args, spec) => Parse(args, spec, true, false)),
            new DataTypeCommandSpec("EVALSHA_RO", -3, DataTypeFamilyEnum.Script, DataTypeCommandFlagsEnum.MovableKeys, (args, spec) => Parse(args, spec, true, true)),
            new DataTypeCommandSpec("FCALL", -3, DataTypeFamilyEnum.Script, DataTypeCommandFlagsEnum.MovableKeys, (args, spec) => ParseFunction(args, spec, false)),
            new DataTypeCommandSpec("FCALL_RO", -3, DataTypeFamilyEnum.Script, DataTypeCommandFlagsEnum.MovableKeys, (args, spec) => ParseFunction(args, spec, true))
        };

        #endregion

        #region Private-Methods

        private static DataTypeCommand Parse(CommandArguments args, DataTypeCommandSpec spec, bool isSha, bool isReadOnly)
        {
            return Build(args, spec, isSha, isReadOnly, args.Long(2));
        }

        private static DataTypeCommand ParseFunction(CommandArguments args, DataTypeCommandSpec spec, bool isReadOnly)
        {
            CommandException error;
            try
            {
                ScriptCommand command = Build(args, spec, false, isReadOnly, args.Long(2));
                command.IsFunction = true;
                return command;
            }
            catch (CommandException e)
            {
                error = e.Message == RedisErrors.NotInteger ? new CommandException("ERR Bad number of keys provided") : e;
            }
            byte[][] words = new byte[args.Count][];
            for (int i = 0; i < words.Length; i++) words[i] = args.Take(i);
            return new ScriptCommand(spec, new ScriptCommandRequest(words[1], Array.Empty<byte[]>(), Array.Empty<byte[]>()), words, false, isReadOnly) { IsFunction = true, ArgumentError = error };
        }

        private static ScriptCommand Build(CommandArguments args, DataTypeCommandSpec spec, bool isSha, bool isReadOnly, long count)
        {
            if (count > args.Count - 3) throw new CommandException("ERR Number of keys can't be greater than number of args");
            if (count < 0) throw new CommandException("ERR Number of keys can't be negative");

            byte[][] command = new byte[args.Count][];
            for (int i = 0; i < command.Length; i++) command[i] = args.Take(i);
            int keys = (int)count;
            ScriptCommandRequest request = new ScriptCommandRequest(command[1], new ArraySegment<byte[]>(command, 3, keys), new ArraySegment<byte[]>(command, 3 + keys, command.Length - 3 - keys));
            return new ScriptCommand(spec, request, command, isSha, isReadOnly);
        }

        #endregion
    }
}
