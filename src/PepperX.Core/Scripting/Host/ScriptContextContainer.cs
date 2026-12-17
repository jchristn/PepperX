namespace PepperX.Core.Scripting.Host
{
    /// <summary>
    /// A container in a <see cref="ScriptContextDocument"/>.
    /// </summary>
    internal sealed class ScriptContextContainer
    {
        #region Public-Members

        /// <summary>
        /// Container name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// The database number that the caller's scripts use for it, or null when it has none.
        /// </summary>
        public int? Database { get; set; } = null;

        /// <summary>
        /// Position of its commands in <see cref="ScriptContextDocument.CommandSets"/>.
        /// </summary>
        public int Commands { get; set; } = 0;

        #endregion
    }
}
