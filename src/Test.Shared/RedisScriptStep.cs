namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// One command of a <see cref="RedisScript"/>: its arguments (with the <c>{p}</c> key-prefix placeholder), how
    /// its reply is compared between servers, and the script line it came from.
    /// </summary>
    public sealed class RedisScriptStep
    {
        #region Public-Members

        /// <summary>
        /// Arguments as bytes, before the prefix is substituted.
        /// </summary>
        public IReadOnlyList<byte[]> Args { get; }

        /// <summary>
        /// How replies are compared.
        /// </summary>
        public RedisCompareModeEnum Mode { get; }

        /// <summary>
        /// For <see cref="RedisCompareModeEnum.Near"/>: the allowed integer difference.
        /// </summary>
        public long Tolerance { get; }

        /// <summary>
        /// Run only under this protocol (2 or 3), or 0 for both.
        /// </summary>
        public int OnlyProtocol { get; }

        /// <summary>
        /// Field names whose values are masked before comparing (<c>@mask=a,b</c>): in a map or a field and value
        /// array, the element after a string equal to one of them is replaced on both sides, so an implementation
        /// detail (a memory size, a random level, a global counter) does not fail the step.
        /// </summary>
        public IReadOnlyList<string> MaskFields { get; }

        /// <summary>
        /// Fields masked like <see cref="MaskFields"/> only when the target is Durable (recorded Durable deviations,
        /// such as <c>TS.INFO</c> chunk fields computed from the samples).
        /// </summary>
        public IReadOnlyList<string> DurableMaskFields { get; set; } = Array.Empty<string>();

        /// <summary>
        /// The script line, for messages.
        /// </summary>
        public string Line { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="mode">Comparison.</param>
        /// <param name="tolerance">Tolerance for <see cref="RedisCompareModeEnum.Near"/>.</param>
        /// <param name="onlyProtocol">2, 3, or 0 for both.</param>
        /// <param name="line">Source line.</param>
        public RedisScriptStep(IReadOnlyList<byte[]> args, RedisCompareModeEnum mode, long tolerance, int onlyProtocol, string line)
            : this(args, mode, tolerance, onlyProtocol, line, null)
        {
        }

        /// <summary>
        /// Instantiate with masked fields.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="mode">Comparison.</param>
        /// <param name="tolerance">Tolerance for <see cref="RedisCompareModeEnum.Near"/>.</param>
        /// <param name="onlyProtocol">2, 3, or 0 for both.</param>
        /// <param name="line">Source line.</param>
        /// <param name="maskFields">Field names whose values are masked, or null.</param>
        public RedisScriptStep(IReadOnlyList<byte[]> args, RedisCompareModeEnum mode, long tolerance, int onlyProtocol, string line, IReadOnlyList<string>? maskFields)
        {
            MaskFields = maskFields ?? Array.Empty<string>();
            Args = args ?? throw new ArgumentNullException(nameof(args));
            Mode = mode;
            Tolerance = tolerance;
            OnlyProtocol = onlyProtocol;
            Line = line ?? String.Empty;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The arguments with <c>{p}</c> replaced by a prefix.
        /// </summary>
        /// <param name="prefix">Key prefix.</param>
        /// <returns>Arguments.</returns>
        public byte[][] Resolve(string prefix)
        {
            byte[] placeholder = Encoding.ASCII.GetBytes("{p}");
            byte[] replacement = Encoding.UTF8.GetBytes(prefix);
            byte[][] resolved = new byte[Args.Count][];
            for (int i = 0; i < Args.Count; i++) resolved[i] = Replace(Args[i], placeholder, replacement);
            return resolved;
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return Line;
        }

        #endregion

        #region Private-Methods

        private static byte[] Replace(byte[] source, byte[] find, byte[] with)
        {
            List<byte> output = new List<byte>(source.Length + 16);
            int i = 0;
            while (i < source.Length)
            {
                bool match = i + find.Length <= source.Length;
                for (int j = 0; match && j < find.Length; j++) match = source[i + j] == find[j];
                if (match)
                {
                    output.AddRange(with);
                    i += find.Length;
                }
                else
                {
                    output.Add(source[i]);
                    i++;
                }
            }
            return output.ToArray();
        }

        #endregion
    }
}
