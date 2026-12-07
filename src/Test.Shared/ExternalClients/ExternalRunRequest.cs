namespace Test.Shared.ExternalClients
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One run of an external tool: its arguments, the environment it needs (credentials go here and nowhere
    /// else, so they never appear on a command line or in a log), its standard input, a timeout, and a work
    /// directory. File arguments are relative to the work directory, which is the current directory of a local
    /// run and is mounted at <c>/work</c> (and made current) for a Docker run.
    /// </summary>
    public sealed class ExternalRunRequest
    {
        #region Public-Members

        /// <summary>
        /// Arguments after the executable (or the image's command).
        /// </summary>
        public List<string> Arguments { get; } = new List<string>();

        /// <summary>
        /// Environment variables for the tool. Values are passed through the process environment (and to a container
        /// with <c>-e NAME</c>, by name only) and are never logged.
        /// </summary>
        public Dictionary<string, string> Environment { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// Bytes written to standard input before it is closed, or null for an empty standard input.
        /// </summary>
        public byte[]? Input { get; set; } = null;

        /// <summary>
        /// How long the run may take before it is killed. Default 120 seconds.
        /// </summary>
        public TimeSpan Timeout
        {
            get
            {
                return _Timeout;
            }
            set
            {
                if (value <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(Timeout));
                _Timeout = value;
            }
        }

        /// <summary>
        /// The work directory, or null for none.
        /// </summary>
        public string? WorkDirectory { get; set; } = null;

        #endregion

        #region Private-Members

        private TimeSpan _Timeout = TimeSpan.FromSeconds(120);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// A request with arguments.
        /// </summary>
        /// <param name="arguments">Arguments.</param>
        public ExternalRunRequest(params string[] arguments)
        {
            if (arguments != null) Arguments.AddRange(arguments);
        }

        #endregion
    }
}
