namespace PepperX.Core.Scripting.Functions
{
    /// <summary>
    /// What <c>FUNCTION RESTORE</c> does with the libraries that exist.
    /// </summary>
    internal enum FunctionRestorePolicyEnum
    {
        /// <summary>Keep them. A library with the name of an existing one is an error.</summary>
        Append = 0,

        /// <summary>Replace those of the same name.</summary>
        Replace = 1,

        /// <summary>Delete them all first.</summary>
        Flush = 2
    }
}
