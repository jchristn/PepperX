namespace PepperX.Core.Scripting.Libraries
{
    /// <summary>
    /// Parts of a JSON text.
    /// </summary>
    internal enum CjsonTokenEnum
    {
        /// <summary><c>{</c></summary>
        ObjectBegin,

        /// <summary><c>}</c></summary>
        ObjectEnd,

        /// <summary><c>[</c></summary>
        ArrayBegin,

        /// <summary><c>]</c></summary>
        ArrayEnd,

        /// <summary>A string.</summary>
        String,

        /// <summary>A number.</summary>
        Number,

        /// <summary><c>true</c> or <c>false</c></summary>
        Boolean,

        /// <summary><c>null</c></summary>
        Null,

        /// <summary><c>:</c></summary>
        Colon,

        /// <summary><c>,</c></summary>
        Comma,

        /// <summary>The end of the text, or a NUL.</summary>
        End,

        /// <summary>Text that is none of the others.</summary>
        Error
    }
}
