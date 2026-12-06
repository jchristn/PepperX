namespace Test.Shared.Suites.EngineContract
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// One T-ENG case: the <see cref="IDataTypeEngine"/> operation it covers and either a script of
    /// <see cref="EngineStep"/>s or a typed body that calls the engine directly. Keys are
    /// <c>teng:&lt;nnn&gt;:&lt;name&gt;</c> so the reference Redis run can delete exactly this case's keys.
    /// </summary>
    internal sealed class EngineCase
    {
        #region Public-Members

        /// <summary>Case id, <c>T-ENG-nnn</c>.</summary>
        internal string Id { get; }

        /// <summary>Name of the <see cref="IDataTypeEngine"/> method the case covers.</summary>
        internal string Method { get; }

        /// <summary>What the case checks.</summary>
        internal string Check { get; }

        /// <summary>Display name, <c>&lt;Method&gt;: &lt;what it checks&gt;</c>.</summary>
        internal string Name => Method + ": " + Check;

        /// <summary>Why the case is not compared with the reference Redis, or null when it is.</summary>
        internal string? EngineOnlyReason { get; }

        /// <summary>Script steps, in order.</summary>
        internal List<EngineStep> Steps { get; } = new List<EngineStep>();

        /// <summary>Typed body run against the engine before any steps, or null.</summary>
        internal Func<IDataTypeEngine, DataTypeContext, CancellationToken, Task>? TypedBody { get; set; } = null;

        /// <summary>Key prefix of this case, <c>teng:&lt;nnn&gt;:</c>.</summary>
        internal string Prefix { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="id">Case id, <c>T-ENG-nnn</c>.</param>
        /// <param name="method">Engine method name.</param>
        /// <param name="check">What the case checks.</param>
        /// <param name="engineOnlyReason">Why the case is engine-only, or null.</param>
        internal EngineCase(string id, string method, string check, string? engineOnlyReason = null)
        {
            if (String.IsNullOrEmpty(id) || !id.StartsWith("T-ENG-", StringComparison.Ordinal)) throw new ArgumentException("Bad case id " + id, nameof(id));
            Id = id;
            Method = method ?? throw new ArgumentNullException(nameof(method));
            Check = check ?? throw new ArgumentNullException(nameof(check));
            EngineOnlyReason = engineOnlyReason;
            Prefix = "teng:" + id.Substring(6) + ":";
        }

        #endregion

        #region Public-Methods

        /// <summary>A step whose exact reply was captured from the reference Redis.</summary>
        internal void Reply(string expected, params string[] args)
        {
            Steps.Add(new EngineStep(args, expected, false, false, false));
        }

        /// <summary>A step whose reply was captured from the reference Redis, compared without aggregate order.</summary>
        internal void Unordered(string expected, params string[] args)
        {
            Steps.Add(new EngineStep(args, expected, true, false, false));
        }

        /// <summary>A step whose reply must match a pattern, checked against the reference Redis too.</summary>
        internal void Pattern(string pattern, params string[] args)
        {
            Steps.Add(new EngineStep(args, pattern, false, true, false));
        }

        /// <summary>An engine-only step with a hand-written exact reply.</summary>
        internal void EngineReply(string expected, params string[] args)
        {
            Steps.Add(new EngineStep(args, expected, false, false, true));
        }

        /// <summary>An engine-only step with a hand-written reply, compared without aggregate order.</summary>
        internal void EngineUnordered(string expected, params string[] args)
        {
            Steps.Add(new EngineStep(args, expected, true, false, true));
        }

        /// <summary>An engine-only step whose reply must match a hand-written pattern.</summary>
        internal void EnginePattern(string pattern, params string[] args)
        {
            Steps.Add(new EngineStep(args, pattern, false, true, true));
        }

        /// <summary>
        /// Every argument under this case's prefix, in first-use order: the keys to delete on the reference Redis.
        /// </summary>
        /// <returns>Keys.</returns>
        internal List<string> GetKeys()
        {
            List<string> keys = new List<string>();
            foreach (EngineStep step in Steps)
            {
                foreach (string a in step.Args)
                {
                    if (a.StartsWith(Prefix, StringComparison.Ordinal) && !keys.Contains(a)) keys.Add(a);
                }
            }
            return keys;
        }

        /// <summary>
        /// Whether T-ENG-000b replays this case against the reference Redis.
        /// </summary>
        /// <returns>True when Redis-validated.</returns>
        internal bool IsRedisValidated()
        {
            if (EngineOnlyReason != null || TypedBody != null) return false;
            foreach (EngineStep step in Steps)
            {
                if (!step.EngineOnly) return true;
            }
            return false;
        }

        #endregion
    }
}
