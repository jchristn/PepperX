namespace Test.Shared.ExternalClients
{
    using System;
    using System.Text;

    /// <summary>
    /// What an external tool run produced.
    /// </summary>
    public sealed class ExternalRunResult
    {
        #region Public-Members

        /// <summary>
        /// The exit code, or -1 when the run timed out.
        /// </summary>
        public int ExitCode { get; }

        /// <summary>
        /// Standard output, byte for byte.
        /// </summary>
        public byte[] OutputBytes { get; }

        /// <summary>
        /// Standard output as UTF-8.
        /// </summary>
        public string Output
        {
            get
            {
                return Encoding.UTF8.GetString(OutputBytes);
            }
        }

        /// <summary>
        /// Standard error as UTF-8.
        /// </summary>
        public string Error { get; }

        /// <summary>
        /// Whether the run was killed at its timeout.
        /// </summary>
        public bool TimedOut { get; }

        /// <summary>
        /// The command line, for messages. It holds no credentials: those travel in the environment.
        /// </summary>
        public string CommandLine { get; }

        /// <summary>
        /// How long the run took.
        /// </summary>
        public TimeSpan Elapsed { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// A result.
        /// </summary>
        /// <param name="exitCode">Exit code.</param>
        /// <param name="outputBytes">Standard output.</param>
        /// <param name="error">Standard error.</param>
        /// <param name="timedOut">Whether the run timed out.</param>
        /// <param name="commandLine">Command line.</param>
        /// <param name="elapsed">Elapsed time.</param>
        public ExternalRunResult(int exitCode, byte[] outputBytes, string error, bool timedOut, string commandLine, TimeSpan elapsed)
        {
            ExitCode = exitCode;
            OutputBytes = outputBytes ?? throw new ArgumentNullException(nameof(outputBytes));
            Error = error ?? String.Empty;
            TimedOut = timedOut;
            CommandLine = commandLine ?? String.Empty;
            Elapsed = elapsed;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// A one-paragraph description for assertion messages: the command, the exit code, and the start of
        /// standard output and standard error.
        /// </summary>
        /// <returns>Description.</returns>
        public string Describe()
        {
            return CommandLine + " => " + (TimedOut ? "timed out" : "exit " + ExitCode) + "; stdout: " + Clip(Output) + "; stderr: " + Clip(Error);
        }

        #endregion

        #region Private-Methods

        private static string Clip(string text)
        {
            return text.Length > 1500 ? text.Substring(0, 1500) + "..." : text;
        }

        #endregion
    }
}
