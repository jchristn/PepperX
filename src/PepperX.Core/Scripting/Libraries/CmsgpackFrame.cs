namespace PepperX.Core.Scripting.Libraries
{
    using PepperX.Core.Scripting.Lua;

    /// <summary>
    /// An array or map that <see cref="CmsgpackDecoder"/> has not finished.
    /// </summary>
    internal struct CmsgpackFrame
    {
        #region Internal-Members

        /// <summary>Table to fill.</summary>
        internal LuaTable Table;

        /// <summary>Whether the table is a map.</summary>
        internal bool IsMap;

        /// <summary>Whether <see cref="Key"/> waits for its value.</summary>
        internal bool HasKey;

        /// <summary>Key of the next value of a map.</summary>
        internal LuaValue Key;

        /// <summary>Number of elements or pairs to come.</summary>
        internal uint Remaining;

        /// <summary>Number of array elements stored.</summary>
        internal uint Index;

        /// <summary>Lua stack slots that Redis uses below this table.</summary>
        internal int Slots;

        #endregion
    }
}
