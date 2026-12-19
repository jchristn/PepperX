namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Diagnostics;
    using System.Text.RegularExpressions;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// A pattern of <c>=~</c>, <c>match</c>, or <c>search</c> in a JSON path. The regular engine of .NET is the fastest one, but for
    /// some patterns it tries every way to match. Such a pattern changes to the engine whose time grows with the text only, like
    /// the one of Redis, which does not know back references and lookarounds.
    /// </summary>
    internal sealed class JsonPathRegex
    {
        #region Internal-Members

        /// <summary>
        /// Whether a text has taken too long for the first engine.
        /// </summary>
        internal bool IsSlow => _IsLast;

        #endregion

        #region Private-Members

        private const long _UnitsPerMs = 100000;

        private static readonly TimeSpan _FirstTimeout = TimeSpan.FromMilliseconds(100);
        private static readonly TimeSpan _LastTimeout = TimeSpan.FromSeconds(1);

        private readonly string _Pattern;
        private Regex _Regex;
        private bool _IsLast = false;
        // The engine without backtracking builds its states while it matches.
        private bool _IsLinear = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="pattern">Pattern.</param>
        /// <exception cref="ArgumentException">The pattern is not valid.</exception>
        internal JsonPathRegex(string pattern)
        {
            _Pattern = pattern ?? throw new ArgumentNullException(nameof(pattern));
            _Regex = new Regex(pattern, RegexOptions.CultureInvariant, _FirstTimeout);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether a text has a match. A text that takes longer than a second has none.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <param name="mayChange">Whether the pattern may change to the other engine, which needs more memory. What it uses counts toward the command.</param>
        /// <returns>True with a match.</returns>
        /// <exception cref="OperationCanceledException">The time of the script is over.</exception>
        internal bool IsMatch(string text, bool mayChange)
        {
            long start = Stopwatch.GetTimestamp();
            long allocated = _IsLinear ? GC.GetAllocatedBytesForCurrentThread() : 0;
            try
            {
                return _Regex.IsMatch(text);
            }
            catch (RegexMatchTimeoutException)
            {
                if (_IsLast) return false;
            }
            finally
            {
                // Looks at the time limit, which a match itself cannot do, and counts the states that the match has added.
                if (_IsLinear) CommandBudget.Hold(GC.GetAllocatedBytesForCurrentThread() - allocated);
                CommandBudget.Work((long)(Stopwatch.GetElapsedTime(start).TotalMilliseconds * _UnitsPerMs));
            }

            _IsLast = true;
            _Regex = new Regex(_Pattern, RegexOptions.CultureInvariant, _LastTimeout);
            if (mayChange)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                try
                {
                    _Regex = new Regex(_Pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, _LastTimeout);
                    _IsLinear = true;
                }
                catch (NotSupportedException)
                {
                    // Keeps the engine with backtracking.
                }
                CommandBudget.Hold(GC.GetAllocatedBytesForCurrentThread() - before);
            }
            return IsMatch(text, mayChange);
        }

        #endregion
    }
}
