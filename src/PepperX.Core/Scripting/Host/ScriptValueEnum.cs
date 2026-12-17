namespace PepperX.Core.Scripting.Host
{
    /// <summary>
    /// What <see cref="ScriptSharingAnalyzer"/> knows of the value of an expression.
    /// </summary>
    internal enum ScriptValueEnum
    {
        /// <summary>Any one value that is none of the others.</summary>
        Value,

        /// <summary>An element of <c>KEYS</c>, or nil.</summary>
        Key,

        /// <summary>Any number of elements of <c>KEYS</c>, or nil.</summary>
        Keys,

        /// <summary>Any number of values.</summary>
        Many,

        /// <summary>A library function that calls no function and runs no longer than its arguments need.</summary>
        Function,

        /// <summary><c>redis.call</c> or <c>redis.pcall</c>.</summary>
        Call,

        /// <summary>A value that is certainly no text, such as a number: to calculate and compare with it takes no time.</summary>
        NoText,

        /// <summary>A text that stands in the script.</summary>
        Literal
    }
}
