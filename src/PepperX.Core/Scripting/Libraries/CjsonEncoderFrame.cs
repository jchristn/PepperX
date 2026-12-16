namespace PepperX.Core.Scripting.Libraries
{
    using PepperX.Core.Scripting.Lua;

    /// <summary>
    /// A table that <see cref="CjsonEncoder"/> has not finished.
    /// </summary>
    internal struct CjsonEncoderFrame
    {
        #region Internal-Members

        /// <summary>Table.</summary>
        internal LuaTable Table;

        /// <summary>Whether the table is written as an array.</summary>
        internal bool IsArray;

        /// <summary>Number of elements written.</summary>
        internal int Index;

        /// <summary>Length of an array.</summary>
        internal int Length;

        /// <summary>The key of an object that was written last.</summary>
        internal LuaValue Key;

        #endregion
    }
}
