namespace Test.Performance
{
    using System;

    /// <summary>
    /// One performance target of archive/EVAL_SUPPORT_PLAN.md and what the benchmark found.
    /// </summary>
    public sealed class ScriptTargetResult
    {
        #region Public-Members

        /// <summary>The target, in the words of the plan.</summary>
        public string Target { get; set; } = String.Empty;

        /// <summary>What was compared to judge it.</summary>
        public string Evidence { get; set; } = String.Empty;

        /// <summary>The measured value, with its interval where it has one.</summary>
        public string Measured { get; set; } = String.Empty;

        /// <summary><c>met</c>, <c>missed</c>, <c>not decided</c>, <c>not measured</c>, or <c>not valid</c> (the whole pass is not).</summary>
        public string Verdict { get; set; } = "not measured";

        /// <summary>Rounds behind the value.</summary>
        public int Rounds { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ScriptTargetResult()
        {
        }

        #endregion
    }
}
