namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// A script of RESP commands that <see cref="RedisParityRunner"/> runs against the pinned Redis and a PepperX
    /// target, under RESP2 and RESP3, requiring identical replies. Generalized from the expiry suite's
    /// <c>RespScriptStep</c> list (M20-03). The reference Redis is the oracle, so a script lists commands only.
    /// <para>
    /// Text form, one command per line: arguments separated by spaces; double quotes for arguments with spaces,
    /// with <c>\"</c>, <c>\\</c>, <c>\r</c>, <c>\n</c>, <c>\t</c>, and <c>\xHH</c> escapes; single quotes taken
    /// literally; <c>{p}</c> anywhere becomes the run's unique key prefix; blank lines and lines starting with
    /// <c>#</c> are ignored. Leading directives change the comparison: <c>@unordered</c>, <c>@pairs</c>,
    /// <c>@near=N</c>, <c>@type</c>, <c>@len</c>, <c>@ignore</c>, <c>@jsonmembers</c>, <c>@mask=field,...</c> (mask the
    /// values of named fields, such as a memory size, before comparing), and <c>@resp2</c> or <c>@resp3</c> to run a line
    /// under one protocol only.
    /// </para>
    /// </summary>
    public sealed class RedisScript
    {
        #region Public-Members

        /// <summary>
        /// Name for messages.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Steps.
        /// </summary>
        public IReadOnlyList<RedisScriptStep> Steps => _Steps;

        /// <summary>
        /// The database the script runs in on both servers, or null for <see cref="RedisParityRunner.Database"/>.
        /// </summary>
        public int? Database { get; set; } = null;

        /// <summary>
        /// Whether the script uses the empty key <c>""</c>, which the run's key prefix cannot isolate. Such a script
        /// runs in <see cref="RedisParityRunner.EmptyKeyDatabase"/> (unless <see cref="Database"/> says otherwise) under
        /// a lock shared by every run against the same reference Redis, and <c>""</c> is deleted before and after.
        /// </summary>
        public bool EmptyKey { get; set; } = false;

        /// <summary>
        /// Whether the script covers what only Memory mode does as Redis: the Durable target does not run it.
        /// </summary>
        public bool MemoryOnly { get; set; } = false;

        /// <summary>
        /// Why the script is a known incompatibility with Redis, or null when it is compared. A script that names a key
        /// PepperX refuses on purpose (since 0.7.0 every key is a file path, archive/FILE_PROTOCOLS_PLAN.md F15) gets the reason
        /// from <see cref="RedisParityRunner.KnownIncompatibilityReason"/>; <see cref="RedisParityRunner.Case(string, string, string, RedisScript[])"/>
        /// then reports its case as skipped with that reason instead of failing it, and
        /// <see cref="RedisParityRunner.CheckAsync"/> refuses to compare it.
        /// </summary>
        public string? KnownIncompatibility { get; set; } = null;

        /// <summary>
        /// Every script created in this process, in creation order: the parity fixtures the generic key-position test
        /// (T-BIN-93) reads its commands from.
        /// </summary>
        public static IReadOnlyCollection<RedisScript> Created => _Created.ToArray();

        #endregion

        #region Private-Members

        private static readonly ConcurrentQueue<RedisScript> _Created = new ConcurrentQueue<RedisScript>();
        private readonly List<RedisScriptStep> _Steps = new List<RedisScriptStep>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// An empty script.
        /// </summary>
        /// <param name="name">Name.</param>
        public RedisScript(string name)
        {
            Name = name ?? String.Empty;
            _Created.Enqueue(this);
        }

        /// <summary>
        /// Parse a script from its text form.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="text">Script text.</param>
        /// <returns>Script.</returns>
        public static RedisScript Parse(string name, string text)
        {
            RedisScript script = new RedisScript(name);
            script.AddText(text);
            return script;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Append the commands of a script text.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <returns>This script.</returns>
        public RedisScript AddText(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                AddLine(line);
            }
            return this;
        }

        /// <summary>
        /// Append one command line.
        /// </summary>
        /// <param name="line">Line.</param>
        /// <returns>This script.</returns>
        public RedisScript AddLine(string line)
        {
            List<byte[]> tokens = Tokenize(line);
            RedisCompareModeEnum mode = RedisCompareModeEnum.Exact;
            long tolerance = 0;
            int protocol = 0;
            List<string>? masks = null;
            List<byte[]> args = new List<byte[]>();
            bool inDirectives = true;
            foreach (byte[] token in tokens)
            {
                string text = Encoding.UTF8.GetString(token);
                if (inDirectives && text.StartsWith("@", StringComparison.Ordinal) && text.Length > 1)
                {
                    if (text == "@unordered") mode = RedisCompareModeEnum.Unordered;
                    else if (text == "@pairs") mode = RedisCompareModeEnum.UnorderedPairs;
                    else if (text.StartsWith("@near=", StringComparison.Ordinal))
                    {
                        mode = RedisCompareModeEnum.Near;
                        tolerance = Int64.Parse(text.Substring(6), CultureInfo.InvariantCulture);
                    }
                    else if (text == "@type") mode = RedisCompareModeEnum.Type;
                    else if (text == "@len") mode = RedisCompareModeEnum.Length;
                    else if (text == "@ignore") mode = RedisCompareModeEnum.Ignore;
                    else if (text == "@jsonmembers") mode = RedisCompareModeEnum.JsonMembers;
                    else if (text.StartsWith("@mask=", StringComparison.Ordinal))
                    {
                        if (masks == null) masks = new List<string>();
                        masks.AddRange(text.Substring(6).Split(','));
                    }
                    else if (text == "@resp2") protocol = 2;
                    else if (text == "@resp3") protocol = 3;
                    else throw new FormatException("Unknown script directive " + text + " in: " + line);
                    continue;
                }
                inDirectives = false;
                args.Add(token);
            }
            if (args.Count == 0) throw new FormatException("A script line needs a command: " + line);
            _Steps.Add(new RedisScriptStep(args, mode, tolerance, protocol, line, masks));
            return this;
        }

        /// <summary>
        /// Append a command given as arguments (no directives).
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <returns>This script.</returns>
        public RedisScript Add(params string[] args)
        {
            List<byte[]> bytes = new List<byte[]>();
            foreach (string a in args) bytes.Add(Encoding.UTF8.GetBytes(a));
            _Steps.Add(new RedisScriptStep(bytes, RedisCompareModeEnum.Exact, 0, 0, String.Join(" ", args)));
            return this;
        }

        /// <summary>
        /// Append a prepared step.
        /// </summary>
        /// <param name="step">Step.</param>
        /// <returns>This script.</returns>
        public RedisScript Add(RedisScriptStep step)
        {
            if (step == null) throw new ArgumentNullException(nameof(step));
            _Steps.Add(step);
            return this;
        }

        /// <summary>
        /// Append a command with binary arguments.
        /// </summary>
        /// <param name="mode">Comparison.</param>
        /// <param name="args">Arguments.</param>
        /// <returns>This script.</returns>
        public RedisScript AddBinary(RedisCompareModeEnum mode, params byte[][] args)
        {
            StringBuilder display = new StringBuilder();
            foreach (byte[] a in args)
            {
                if (display.Length > 0) display.Append(' ');
                display.Append(Encoding.Latin1.GetString(a));
            }
            _Steps.Add(new RedisScriptStep(args, mode, 0, 0, display.ToString()));
            return this;
        }

        #endregion

        #region Private-Methods

        private static List<byte[]> Tokenize(string line)
        {
            List<byte[]> tokens = new List<byte[]>();
            int i = 0;
            while (i < line.Length)
            {
                while (i < line.Length && line[i] == ' ') i++;
                if (i >= line.Length) break;
                List<byte> current = new List<byte>();
                if (line[i] == '"')
                {
                    i++;
                    while (i < line.Length && line[i] != '"')
                    {
                        if (line[i] == '\\' && i + 1 < line.Length)
                        {
                            char e = line[i + 1];
                            if (e == 'x' && i + 3 < line.Length)
                            {
                                current.Add(Byte.Parse(line.Substring(i + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                                i += 4;
                                continue;
                            }
                            if (e == 'r') current.Add(13);
                            else if (e == 'n') current.Add(10);
                            else if (e == 't') current.Add(9);
                            else current.AddRange(Encoding.UTF8.GetBytes(e.ToString()));
                            i += 2;
                            continue;
                        }
                        current.AddRange(Encoding.UTF8.GetBytes(line[i].ToString()));
                        i++;
                    }
                    i++;
                }
                else if (line[i] == '\'')
                {
                    i++;
                    int start = i;
                    while (i < line.Length && line[i] != '\'') i++;
                    current.AddRange(Encoding.UTF8.GetBytes(line.Substring(start, i - start)));
                    i++;
                }
                else
                {
                    int start = i;
                    while (i < line.Length && line[i] != ' ') i++;
                    current.AddRange(Encoding.UTF8.GetBytes(line.Substring(start, i - start)));
                }
                tokens.Add(current.ToArray());
            }
            return tokens;
        }

        #endregion
    }
}
