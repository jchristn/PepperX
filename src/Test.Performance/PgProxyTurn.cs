namespace Test.Performance
{
    using System.Threading;

    /// <summary>
    /// Whose turn it is on a proxied connection. A round trip begins when the client sends something after the server
    /// has answered, or when it sends for the first time. Thread-safe.
    /// </summary>
    public sealed class PgProxyTurn
    {
        #region Private-Members

        private int _Client = 1;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. The client has the first turn.
        /// </summary>
        public PgProxyTurn()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The client sends.
        /// </summary>
        /// <returns>True when this begins a round trip.</returns>
        public bool Take()
        {
            return Interlocked.Exchange(ref _Client, 0) == 1;
        }

        /// <summary>
        /// The server answers.
        /// </summary>
        public void Give()
        {
            Volatile.Write(ref _Client, 1);
        }

        #endregion
    }
}
