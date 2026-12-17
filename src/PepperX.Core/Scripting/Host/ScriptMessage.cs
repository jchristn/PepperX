namespace PepperX.Core.Scripting.Host
{
    /// <summary>
    /// A message of <c>redis.log</c> that waits to be written.
    /// </summary>
    internal sealed class ScriptMessage
    {
        #region Internal-Members

        /// <summary>Redis level, 0 (debug) to 3 (warning).</summary>
        internal int Level { get; }

        /// <summary>SHA-1 of the script, or the name of the function.</summary>
        internal string Label { get; }

        /// <summary>Text.</summary>
        internal string Text { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="level">Level.</param>
        /// <param name="label">SHA-1 or function name.</param>
        /// <param name="text">Text.</param>
        internal ScriptMessage(int level, string label, string text)
        {
            Level = level;
            Label = label;
            Text = text;
        }

        #endregion
    }
}
