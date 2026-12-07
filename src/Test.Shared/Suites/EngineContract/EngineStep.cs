namespace Test.Shared.Suites.EngineContract
{
    using System;

    /// <summary>
    /// One step of a T-ENG script: a RESP-style command and the exact RESP3 wire text it must produce (a
    /// <see cref="PepperX.Core.Exceptions.CommandException"/> is rendered as <c>-&lt;message&gt;\r\n</c>).
    /// </summary>
    internal sealed class EngineStep
    {
        #region Public-Members

        /// <summary>Command and arguments.</summary>
        internal string[] Args { get; }

        /// <summary>Expected RESP3 wire text, or a regular expression over it when <see cref="IsPattern"/> is set.</summary>
        internal string Expected { get; }

        /// <summary>
        /// Compare aggregates as multisets (sets, maps, hash and set scans): their order is not part of the contract.
        /// </summary>
        internal bool Unordered { get; }

        /// <summary>
        /// <see cref="Expected"/> is a regular expression that must match the whole wire text (idle times, TTLs).
        /// </summary>
        internal bool IsPattern { get; }

        /// <summary>
        /// The expectation is hand-written and the step is never sent to the reference Redis.
        /// </summary>
        internal bool EngineOnly { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <param name="expected">Expected wire text or pattern.</param>
        /// <param name="unordered">Compare aggregates as multisets.</param>
        /// <param name="isPattern">Expected is a regular expression.</param>
        /// <param name="engineOnly">Not sent to the reference Redis.</param>
        internal EngineStep(string[] args, string expected, bool unordered, bool isPattern, bool engineOnly)
        {
            if (args == null || args.Length == 0) throw new ArgumentNullException(nameof(args));
            Args = args;
            Expected = expected ?? throw new ArgumentNullException(nameof(expected));
            Unordered = unordered;
            IsPattern = isPattern;
            EngineOnly = engineOnly;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The command as text, for messages.
        /// </summary>
        /// <returns>Text.</returns>
        public override string ToString()
        {
            return String.Join(" ", Args);
        }

        #endregion
    }
}
