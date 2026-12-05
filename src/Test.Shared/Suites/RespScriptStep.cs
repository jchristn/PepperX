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

        public bool Accepts(string reply)
        {
            if (!Approximate) return reply == Expected;
            if (!reply.StartsWith("i:", StringComparison.Ordinal)) return false;
            long actual = long.Parse(reply.Substring(2), CultureInfo.InvariantCulture);
            return Math.Abs(actual - _Value) <= _Tolerance;
        }
    }
}
