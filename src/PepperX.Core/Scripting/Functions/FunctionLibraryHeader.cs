namespace PepperX.Core.Scripting.Functions
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Resp;

    /// <summary>
    /// The first line of a library, such as <c>#!lua name=mylib</c>.
    /// </summary>
    internal sealed class FunctionLibraryHeader
    {
        #region Internal-Members

        /// <summary>Text for a name that is not valid. Redis uses it for functions too.</summary>
        internal const string InvalidName = "ERR Library names can only contain letters, numbers, or underscores(_) and must be at least one character long";

        /// <summary>Longest name of a library or a function. Redis has no limit; PostgreSQL has one for what it indexes.</summary>
        internal const int MaxNameLength = 1024;

        /// <summary>Error for a longer name.</summary>
        internal const string NameTooLong = "ERR the name of a library or function may have at most 1024 characters";

        /// <summary>Library name. Letter case matters.</summary>
        internal string Name { get; }

        /// <summary>Length of the line without its line feed. The code starts there, so that line numbers stay right.</summary>
        internal int Length { get; }

        #endregion

        #region Constructors-and-Factories

        private FunctionLibraryHeader(string name, int length)
        {
            Name = name;
            Length = length;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read the first line. The checks come in Redis's order.
        /// </summary>
        /// <param name="source">Source of the library.</param>
        /// <returns>The line.</returns>
        /// <exception cref="CommandException">The line is not valid, with Redis's text.</exception>
        internal static FunctionLibraryHeader Parse(ReadOnlySpan<byte> source)
        {
            if (!source.StartsWith("#!"u8)) throw new CommandException("ERR Missing library metadata");
            int end = source.IndexOf((byte)'\n');
            if (end < 0 || !RespRequestParser.SplitArgs(source.Slice(0, end), out List<byte[]> parts) || parts.Count == 0) throw new CommandException("ERR Invalid library metadata");

            string? name = null;
            for (int i = 1; i < parts.Count; i++)
            {
                string option = Encoding.Latin1.GetString(parts[i]);
                if (!option.StartsWith("name=", StringComparison.OrdinalIgnoreCase)) throw new CommandException("ERR Invalid metadata value given: " + Encoding.UTF8.GetString(parts[i]));
                if (name != null) throw new CommandException("ERR Invalid metadata value, name argument was given multiple times");
                name = option.Substring("name=".Length);
            }
            if (name == null) throw new CommandException("ERR Library name was not given");
            if (!IsValidName(name)) throw new CommandException(InvalidName);
            if (name.Length > MaxNameLength) throw new CommandException(NameTooLong);

            string engine = Encoding.UTF8.GetString(parts[0]).Substring(2);
            if (!String.Equals(engine, "lua", StringComparison.OrdinalIgnoreCase)) throw new CommandException("ERR Engine '" + engine + "' not found");
            return new FunctionLibraryHeader(name, end);
        }

        /// <summary>
        /// Whether a name is valid for a library or a function.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>True when valid.</returns>
        internal static bool IsValidName(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            foreach (char c in name)
            {
                if (!Char.IsAsciiLetterOrDigit(c) && c != '_') return false;
            }
            return name.Length > 0;
        }

        #endregion
    }
}
