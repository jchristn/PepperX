namespace PepperX.Core.Scripting.Host
{
    using System;

    /// <summary>
    /// A message between the nodes of a cluster, see <see cref="ScriptCluster"/>.
    /// </summary>
    internal sealed class ScriptClusterMessage
    {
        #region Public-Members

        /// <summary><see cref="Kind"/>: the scripts of a scope are gone.</summary>
        public const string Flush = "flush";

        /// <summary><see cref="Kind"/>: stop scripts.</summary>
        public const string Kill = "kill";

        /// <summary><see cref="Kind"/>: the answer to <see cref="Kill"/>.</summary>
        public const string Answer = "answer";

        /// <summary>What the message says.</summary>
        public string Kind { get; set; } = String.Empty;

        /// <summary>The node that sent it.</summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>Connects an answer with its question.</summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>Script scope.</summary>
        public string Scope { get; set; } = String.Empty;

        /// <summary>Container whose scripts to stop.</summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>Whether to stop functions instead of scripts.</summary>
        public bool Functions { get; set; } = false;

        /// <summary>What the answering node did.</summary>
        public ScriptKillResultEnum Result { get; set; } = ScriptKillResultEnum.None;

        #endregion
    }
}
