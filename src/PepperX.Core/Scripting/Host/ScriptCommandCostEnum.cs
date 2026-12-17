namespace PepperX.Core.Scripting.Host
{
    /// <summary>
    /// How the time of a command depends on what its keys hold.
    /// </summary>
    internal enum ScriptCommandCostEnum
    {
        /// <summary>Not at all, or with the logarithm of the size. Allowed in loops.</summary>
        Constant,

        /// <summary>Little, but more with a search index or with many subscribers.</summary>
        Small,

        /// <summary>With the length of one string, field, or member.</summary>
        Element,

        /// <summary>With the whole value, or with a range of it.</summary>
        Value
    }
}
