namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Resp;

    /// <summary>
    /// The first line of a script, such as <c>#!lua flags=no-writes</c>.
    /// </summary>
    internal sealed class ScriptShebang
    {
        #region Internal-Members

        /// <summary>Flags.</summary>
        internal ScriptFlagsEnum Flags { get; private set; } = ScriptFlagsEnum.None;

        /// <summary>Length of the line without its line feed. The code starts there, so that line numbers stay right.</summary>
        internal int Length { get; private set; }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read the first line.
        /// </summary>
        /// <param name="source">Source of the script.</param>
        /// <returns>The line, or null when the script does not start with <c>#!</c>.</returns>
        /// <exception cref="CommandException">The line is not valid, with Redis's text.</exception>
        internal static ScriptShebang? Parse(ReadOnlySpan<byte> source)
        {
            if (!source.StartsWith("#!"u8)) return null;
            int end = source.IndexOf((byte)'\n');
            if (end < 0) throw new CommandException("ERR Invalid script shebang");
            if (!RespRequestParser.SplitArgs(source.Slice(0, end), out List<byte[]> parts) || parts.Count == 0) throw new CommandException("ERR Invalid engine in script shebang");

            string engine = Encoding.UTF8.GetString(parts[0]);
            if (!String.Equals(engine, "#!lua", StringComparison.Ordinal)) throw new CommandException("ERR Unexpected engine in script shebang: " + engine);

            ScriptShebang shebang = new ScriptShebang { Length = end };
            for (int i = 1; i < parts.Count; i++)
            {
                string option = Encoding.UTF8.GetString(parts[i]);
                if (!option.StartsWith("flags=", StringComparison.Ordinal)) throw new CommandException("ERR Unknown lua shebang option: " + option);
                string flags = option.Substring("flags=".Length);
                if (flags.Length == 0) continue;
                foreach (string name in flags.Split(','))
                {
                    if (!TryParseFlag(name, out ScriptFlagsEnum flag)) throw new CommandException("ERR Unexpected flag in script shebang: " + name);
                    shebang.Flags |= flag;
                }
            }
            return shebang;
        }

        /// <summary>
        /// Read the name of a flag.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="flag">The flag.</param>
        /// <returns>False when there is no such flag.</returns>
        internal static bool TryParseFlag(string name, out ScriptFlagsEnum flag)
        {
            switch (name)
            {
                case "no-writes":
                    flag = ScriptFlagsEnum.NoWrites;
                    return true;
                case "allow-oom":
                    flag = ScriptFlagsEnum.AllowOom;
                    return true;
                case "allow-stale":
                    flag = ScriptFlagsEnum.AllowStale;
                    return true;
                case "no-cluster":
                    flag = ScriptFlagsEnum.NoCluster;
                    return true;
                case "allow-cross-slot-keys":
                    flag = ScriptFlagsEnum.AllowCrossSlotKeys;
                    return true;
                default:
                    flag = ScriptFlagsEnum.None;
                    return false;
            }
        }

        #endregion
    }
}
