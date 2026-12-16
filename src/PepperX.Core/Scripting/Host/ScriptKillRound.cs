namespace PepperX.Core.Scripting.Host
{
    using System.Threading.Tasks;

    /// <summary>
    /// Collects the answers of the other nodes to one kill. Thread-safe.
    /// </summary>
    internal sealed class ScriptKillRound
    {
        #region Internal-Members

        /// <summary>Completes when every node has answered, or one has stopped a script.</summary>
        internal Task Done => _Done.Task;

        /// <summary>The most important answer so far.</summary>
        internal ScriptKillResultEnum Result
        {
            get
            {
                lock (_Sync) return _Result;
            }
        }

        #endregion

        #region Private-Members

        private readonly object _Sync = new object();
        private readonly TaskCompletionSource<bool> _Done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _Missing;
        private ScriptKillResultEnum _Result = ScriptKillResultEnum.None;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="nodes">Nodes that will answer.</param>
        internal ScriptKillRound(int nodes)
        {
            _Missing = nodes;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add an answer.
        /// </summary>
        /// <param name="result">Answer.</param>
        internal void Add(ScriptKillResultEnum result)
        {
            lock (_Sync)
            {
                if (result > _Result) _Result = result;
                _Missing--;
                if (_Missing > 0 && _Result != ScriptKillResultEnum.Killed) return;
            }
            _Done.TrySetResult(true);
        }

        #endregion
    }
}
