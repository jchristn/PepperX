namespace PepperX.Core.Scripting.Host
{
    /// <summary>
    /// Which arguments of a command are keys.
    /// </summary>
    internal enum ScriptKeyLayoutEnum
    {
        /// <summary>None.</summary>
        None,

        /// <summary>The first.</summary>
        First,

        /// <summary>The first two.</summary>
        FirstTwo,

        /// <summary>All.</summary>
        All,

        /// <summary>The first, the third, and so on (<c>MSET</c>).</summary>
        EverySecond
    }
}
