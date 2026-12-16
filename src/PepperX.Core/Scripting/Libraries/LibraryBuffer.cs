namespace PepperX.Core.Scripting.Libraries
{
    using System;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.Runtime;

    /// <summary>
    /// A growing byte string, one character for each byte. The budget is charged before the buffer grows.
    /// Dispose it, also after an error, or its size keeps counting toward the script's memory. Not thread safe.
    /// </summary>
    internal sealed class LibraryBuffer : IDisposable
    {
        #region Private-Members

        private readonly LuaBudget _Budget;
        private char[] _Characters = Array.Empty<char>();
        private int _Length = 0;
        private long _Held = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="budget">Budget of the running script.</param>
        internal LibraryBuffer(LuaBudget budget)
        {
            _Budget = budget;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Append one byte.
        /// </summary>
        /// <param name="value">Byte as a character.</param>
        internal void Append(char value)
        {
            if (_Length == _Characters.Length) Grow(1);
            _Characters[_Length++] = value;
        }

        /// <summary>
        /// Append text.
        /// </summary>
        /// <param name="text">One character for each byte.</param>
        internal void Append(ReadOnlySpan<char> text)
        {
            _Budget.SpendLength(text.Length);
            if (text.Length > _Characters.Length - _Length) Grow(text.Length);
            text.CopyTo(_Characters.AsSpan(_Length));
            _Length += text.Length;
        }

        /// <summary>
        /// Append an integer.
        /// </summary>
        /// <param name="value">Integer. Bytes beyond its 8 are written as zero.</param>
        /// <param name="size">Number of bytes to write.</param>
        /// <param name="bigEndian">Whether the most significant byte comes first.</param>
        internal void AppendInteger(ulong value, int size, bool bigEndian)
        {
            for (int i = 0; i < size; i++)
            {
                int index = bigEndian ? size - 1 - i : i;
                Append(index < 8 ? (char)((value >> (index * 8)) & 0xFF) : '\0');
            }
        }

        /// <summary>
        /// The text so far as a new string.
        /// </summary>
        /// <returns>Byte string.</returns>
        internal string Build()
        {
            _Budget.ChargeString(_Length);
            return new string(_Characters, 0, _Length);
        }

        /// <summary>
        /// Give the buffer's memory back to the budget.
        /// </summary>
        public void Dispose()
        {
            _Budget.Release(_Held);
            _Held = 0;
            _Characters = Array.Empty<char>();
            _Length = 0;
        }

        #endregion

        #region Private-Methods

        private void Grow(int extra)
        {
            long needed = (long)_Length + extra;
            if (needed > Array.MaxLength) throw new LuaRuntimeException(null, "resulting string too large");
            long size = Math.Max(Math.Max(needed, 64), Math.Min(_Characters.Length * 2L, Array.MaxLength));
            // The old buffer is garbage afterwards, so only the new one stays held.
            _Budget.Release(_Held);
            _Held = size * sizeof(char);
            _Budget.Hold(_Held);
            Array.Resize(ref _Characters, (int)size);
        }

        #endregion
    }
}
