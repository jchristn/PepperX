namespace Test.Performance
{
    using System;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// One Lua script of the script workloads: its source, its hash, and the library that offers the same body as a
    /// function. Immutable, so it is safe to share between threads.
    /// </summary>
    public sealed class BenchScript
    {
        #region Public-Members

        /// <summary>
        /// Name, also the name of the function and (with a prefix) of its library.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Source, as EVAL sends it.
        /// </summary>
        public string Source { get; }

        /// <summary>
        /// SHA-1 of the source in lowercase hexadecimal, as EVALSHA expects it.
        /// </summary>
        public string Sha { get; }

        /// <summary>
        /// Source of the library whose only function has the script as its body.
        /// </summary>
        public string Library { get; }

        #endregion

        #region Private-Members

        private readonly byte[] _SourceBytes;
        private readonly byte[] _ShaBytes;
        private readonly byte[] _NameBytes;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Name: letters, digits, and underscores.</param>
        /// <param name="source">Source.</param>
        public BenchScript(string name, string source)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            ArgumentException.ThrowIfNullOrEmpty(source);
            Name = name;
            Source = source;
            _SourceBytes = Encoding.UTF8.GetBytes(source);
            Sha = Convert.ToHexStringLower(SHA1.HashData(_SourceBytes));
            _ShaBytes = Encoding.ASCII.GetBytes(Sha);
            _NameBytes = Encoding.ASCII.GetBytes(name);
            Library = "#!lua name=lib_" + name + "\nredis.register_function('" + name + "', function(KEYS, ARGV)\n" + source + "\nend)";
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Load the script and its library on a server.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="InvalidOperationException">The server refused the script or answered another hash.</exception>
        public async Task LoadAsync(RespBenchConnection connection, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(connection);
            token.ThrowIfCancellationRequested();
            RespBenchReply script = await connection.CommandAsync("SCRIPT", "LOAD", Source).ConfigureAwait(false);
            if (script.IsError || script.Text != Sha) throw new InvalidOperationException("SCRIPT LOAD of " + Name + " answered " + script + ", expected " + Sha + ".");
            RespBenchReply library = await connection.CommandAsync("FUNCTION", "LOAD", "REPLACE", Library).ConfigureAwait(false);
            if (library.IsError) throw new InvalidOperationException("FUNCTION LOAD of " + Name + ": " + library.Text);
        }

        /// <summary>
        /// Begin a call. The caller appends the keys and then the arguments.
        /// </summary>
        /// <param name="builder">Command builder.</param>
        /// <param name="invocation">How to call the script.</param>
        /// <param name="keys">Number of keys.</param>
        /// <param name="arguments">Number of arguments after the keys.</param>
        /// <returns>The builder.</returns>
        public RespCommandBuilder Begin(RespCommandBuilder builder, ScriptInvocationEnum invocation, int keys, int arguments)
        {
            ArgumentNullException.ThrowIfNull(builder);
            builder.Begin(3 + keys + arguments);
            switch (invocation)
            {
                case ScriptInvocationEnum.EvalSha: builder.Arg("EVALSHA").Arg(_ShaBytes); break;
                case ScriptInvocationEnum.Eval: builder.Arg("EVAL").Arg(_SourceBytes); break;
                default: builder.Arg("FCALL").Arg(_NameBytes); break;
            }
            return builder.Arg(keys);
        }

        #endregion
    }
}
