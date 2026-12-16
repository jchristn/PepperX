namespace PepperX.Core.Scripting.Libraries
{
    using PepperX.Core.Scripting.Lua;

    /// <summary>
    /// An array or object that <see cref="CjsonDecoder"/> has not finished.
    /// </summary>
    internal struct CjsonDecoderFrame
    {
        #region Internal-Members

        /// <summary>Table to fill.</summary>
        internal LuaTable Table;

        /// <summary>Key of the current field of an object. Null for an array.</summary>
        internal string? Key;

        /// <summary>Number of array elements stored.</summary>
        internal int Index;

        #endregion
    }
}
