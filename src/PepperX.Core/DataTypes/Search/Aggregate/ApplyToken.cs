namespace PepperX.Core.DataTypes.Search.Aggregate
{
    /// <summary>
    /// A lexer token. <see cref="Text"/> mirrors the C lexer's reused token buffer: operators keep the text of the
    /// last literal token (which is what Redis prints in "near '...'"), with their own offset.
    /// </summary>
    internal sealed class ApplyToken
    {
        #region Internal-Members

        internal const string Number = "NUMBER";
        internal const string Property = "PROPERTY";
        internal const string Symbol = "SYMBOL";
        internal const string StringLit = "STRING";
        internal const string End = "EOF";

        internal string Type { get; set; } = End;

        internal string Text { get; set; } = "";

        internal int Position { get; set; } = 0;

        internal double NumberValue { get; set; } = 0;

        #endregion
    }
}
