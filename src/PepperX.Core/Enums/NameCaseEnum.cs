namespace PepperX.Core.Enums
{
    /// <summary>
    /// How a container compares names (F14), chosen when the container is created and fixed afterwards. Persisted by name.
    /// </summary>
    public enum NameCaseEnum
    {
        /// <summary>
        /// The default (POSIX): names that differ only in case are different names.
        /// </summary>
        Sensitive,

        /// <summary>
        /// Case-insensitive and case-preserving (for Windows-first shares): two names that differ only in case cannot
        /// coexist in one directory, and a name keeps the case it was created with.
        /// </summary>
        Insensitive
    }
}
