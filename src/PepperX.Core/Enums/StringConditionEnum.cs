namespace PepperX.Core.Enums
{
    /// <summary>
    /// The condition on a string write or delete (<c>SET</c>, <c>MSETEX</c>, <c>DELEX</c>).
    /// </summary>
    public enum StringConditionEnum
    {
        /// <summary>
        /// Unconditional.
        /// </summary>
        Always,

        /// <summary>
        /// Only when the key does not exist (<c>NX</c>, <c>SETNX</c>, <c>MSETNX</c>).
        /// </summary>
        IfNotExists,

        /// <summary>
        /// Only when the key exists (<c>XX</c>).
        /// </summary>
        IfExists,

        /// <summary>
        /// Only when the current string equals the comparand (<c>IFEQ</c>).
        /// </summary>
        IfEqual,

        /// <summary>
        /// Only when the key is missing or the current string differs from the comparand (<c>IFNE</c>).
        /// </summary>
        IfNotEqual,

        /// <summary>
        /// Only when the XXH3 digest of the current string equals the comparand (<c>IFDEQ</c>).
        /// </summary>
        IfDigestEqual,

        /// <summary>
        /// Only when the key is missing or the digest differs (<c>IFDNE</c>).
        /// </summary>
        IfDigestNotEqual
    }
}
