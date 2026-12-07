namespace Test.Shared.Suites
{
    using System;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// One command of the RESP parity script and the reply Redis gives to it.
    /// </summary>
    internal sealed class RespScriptStep
    {
        public string[] Args { get; }

        public string Expected { get; }

        public bool Approximate { get; }

        /// <summary>
        /// The reply becomes true eventually rather than at once (an expiry evaluated against another clock,
        /// such as PostgreSQL's in Durable mode): the runner repeats the command until the reply is accepted
        /// or a deadline passes. Use only for read-only commands.
        /// </summary>
        public bool Eventual { get; private set; }

        private readonly long _Value;
        private readonly long _Tolerance;

        public RespScriptStep(string expected, params string[] args)
        {
            Expected = expected;
            Args = args;
        }

        private RespScriptStep(long value, long tolerance, string[] args)
        {
            Args = args;
            Approximate = true;
            _Value = value;
            _Tolerance = tolerance;
            Expected = "i:" + value + " (+/- " + tolerance + ")";
        }

        public string Display
        {
            get
            {
                StringBuilder sb = new StringBuilder();
                foreach (string arg in Args)
                {
                    if (sb.Length > 0) sb.Append(' ');
                    sb.Append(arg.Contains(':') ? arg.Substring(arg.IndexOf(':') + 1) : arg);
                }
                return sb.ToString();
            }
        }

        public static RespScriptStep Near(long value, long tolerance, params string[] args)
        {
            return new RespScriptStep(value, tolerance, args);
        }

        /// <summary>
        /// A step whose expected reply must hold eventually (see <see cref="Eventual"/>).
        /// </summary>
        public static RespScriptStep EventuallyStep(string expected, params string[] args)
        {
            RespScriptStep step = new RespScriptStep(expected, args);
            step.Eventual = true;
            return step;
        }

        public bool Accepts(string reply)
        {
            return Accepts(reply, TimeSpan.Zero);
        }

        /// <summary>
        /// Whether a reply is acceptable. For an approximate (time-to-live) step, <paramref name="elapsed"/> is
        /// how long the script had been running when the reply arrived: its whole seconds widen the tolerance,
        /// since a TTL read that long after the expiry was set may have decreased that much. On an unloaded
        /// machine the script runs in well under a second and the tolerance is unchanged.
        /// </summary>
        public bool Accepts(string reply, TimeSpan elapsed)
        {
            if (!Approximate) return reply == Expected;
            if (!reply.StartsWith("i:", StringComparison.Ordinal)) return false;
            long actual = long.Parse(reply.Substring(2), CultureInfo.InvariantCulture);
            long slack = (long)Math.Floor(Math.Max(0, elapsed.TotalSeconds));
            if (Args.Length > 0 && Args[0].StartsWith("P", StringComparison.OrdinalIgnoreCase)) slack *= 1000;
            return Math.Abs(actual - _Value) <= _Tolerance + slack;
        }
    }
}
