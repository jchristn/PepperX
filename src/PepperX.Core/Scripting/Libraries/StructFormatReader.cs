namespace PepperX.Core.Scripting.Libraries
{
    using PepperX.Core.Scripting.Lua;

    /// <summary>
    /// Reads a format of the Lua library <c>struct</c> option by option, and keeps the byte order and alignment that the
    /// format has chosen. A NUL ends the format. Not thread safe.
    /// </summary>
    internal sealed class StructFormatReader
    {
        #region Internal-Members

        /// <summary>The option read last.</summary>
        internal char Option { get; private set; } = '\0';

        /// <summary>Size of the option's data in bytes. 0 for options without data and for <c>s</c> and <c>c0</c>.</summary>
        internal int Size { get; private set; } = 0;

        /// <summary>Whether numbers have their most significant byte first. Default false.</summary>
        internal bool BigEndian { get; private set; } = false;

        #endregion

        #region Private-Members

        private const int _MaxIntegerSize = 32;
        private const int _DefaultAlignment = 8;

        private readonly LuaState _State;
        private readonly string _Format;
        private int _Position = 0;
        private int _Alignment = 1;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="state">Running Lua state.</param>
        /// <param name="format">Format.</param>
        internal StructFormatReader(LuaState state, string format)
        {
            _State = state;
            _Format = format;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read the next option and its size.
        /// </summary>
        /// <returns>False at the end of the format.</returns>
        /// <exception cref="LuaRuntimeException">A size is too large.</exception>
        internal bool Read()
        {
            if (_Position >= _Format.Length || _Format[_Position] == '\0') return false;
            _State.Budget.Spend(1);
            Option = _Format[_Position++];
            switch (Option)
            {
                case 'b':
                case 'B':
                case 'x':
                    Size = 1;
                    break;
                case 'h':
                case 'H':
                    Size = 2;
                    break;
                case 'f':
                    Size = 4;
                    break;
                case 'l':
                case 'L':
                case 'T':
                case 'd':
                    Size = 8;
                    break;
                case 'c':
                    Size = ReadNumber(1);
                    break;
                case 'i':
                case 'I':
                    Size = ReadNumber(4);
                    if (Size > _MaxIntegerSize) throw new LuaRuntimeException(_State, "integral size " + Size + " is larger than limit of " + _MaxIntegerSize);
                    break;
                default:
                    Size = 0;
                    break;
            }
            return true;
        }

        /// <summary>
        /// Padding that the alignment puts before the current option.
        /// </summary>
        /// <param name="offset">Offset of the option's data without padding.</param>
        /// <returns>Number of bytes. Sizes that are no power of 2 get the padding that Redis gives them.</returns>
        internal int Padding(long offset)
        {
            if (Option == 'c') return 0;
            int alignment = Size > _Alignment ? _Alignment : Size;
            return alignment > 1 ? (alignment - (int)(offset & (alignment - 1))) & (alignment - 1) : 0;
        }

        /// <summary>
        /// Apply an option that has no data: a byte order, an alignment, or a space.
        /// </summary>
        /// <exception cref="LuaRuntimeException">The option is unknown, or the alignment is invalid.</exception>
        internal void Control()
        {
            switch (Option)
            {
                case ' ':
                    break;
                case '<':
                    BigEndian = false;
                    break;
                case '>':
                    BigEndian = true;
                    break;
                case '!':
                    int alignment = ReadNumber(_DefaultAlignment);
                    if (alignment == 0 || (alignment & (alignment - 1)) != 0) throw new LuaRuntimeException(_State, "alignment " + alignment + " is not a power of 2");
                    _Alignment = alignment;
                    break;
                default:
                    LuaRuntimeException.BadArgument(_State, 1, "invalid format option '" + Option + "'");
                    break;
            }
        }

        #endregion

        #region Private-Methods

        private int ReadNumber(int defaultValue)
        {
            if (_Position >= _Format.Length || _Format[_Position] < '0' || _Format[_Position] > '9') return defaultValue;
            int start = _Position;
            long number = 0;
            while (_Position < _Format.Length && _Format[_Position] >= '0' && _Format[_Position] <= '9')
            {
                number = (number * 10) + (_Format[_Position++] - '0');
                if (number > int.MaxValue) throw new LuaRuntimeException(_State, "integral size overflow");
            }
            _State.Budget.SpendLength(_Position - start);
            return (int)number;
        }

        #endregion
    }
}
