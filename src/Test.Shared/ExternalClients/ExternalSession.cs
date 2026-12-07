namespace Test.Shared.ExternalClients
{
    using System;
    using System.Diagnostics;
    using System.Text;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;

    /// <summary>
    /// A running external tool driven line by line: lines are written to its standard input and read from its
    /// standard output as they arrive. Disposing the session kills the tool (and removes its container).
    /// </summary>
    public sealed class ExternalSession : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// The command line, for messages. It holds no credentials.
        /// </summary>
        public string CommandLine { get; }

        /// <summary>
        /// Standard error received so far.
        /// </summary>
        public string Error
        {
            get
            {
                lock (_Error)
                {
                    return _Error.ToString();
                }
            }
        }

        #endregion

        #region Private-Members

        private readonly Process _Process;
        private readonly string? _ContainerName;
        private readonly Channel<string> _Lines = Channel.CreateUnbounded<string>();
        private readonly StringBuilder _Error = new StringBuilder();
        private readonly Task _Reader;
        private readonly Task _ErrorReader;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// A session over a started process.
        /// </summary>
        /// <param name="process">Started process with redirected streams.</param>
        /// <param name="containerName">Its container, or null for a local process.</param>
        /// <param name="commandLine">Command line.</param>
        internal ExternalSession(Process process, string? containerName, string commandLine)
        {
            _Process = process ?? throw new ArgumentNullException(nameof(process));
            _ContainerName = containerName;
            CommandLine = commandLine ?? String.Empty;
            _Reader = Task.Run(ReadLinesAsync);
            _ErrorReader = Task.Run(ReadErrorsAsync);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Write a line (with a newline) to the tool's standard input.
        /// </summary>
        /// <param name="line">Line.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task WriteLineAsync(string line, CancellationToken token)
        {
            if (line == null) throw new ArgumentNullException(nameof(line));
            byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
            await _Process.StandardInput.BaseStream.WriteAsync(bytes, token).ConfigureAwait(false);
            await _Process.StandardInput.BaseStream.FlushAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// The next line of standard output, or null when none arrives within the timeout or the tool has ended.
        /// </summary>
        /// <param name="timeout">How long to wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Line or null.</returns>
        public async Task<string?> ReadLineAsync(TimeSpan timeout, CancellationToken token)
        {
            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                cts.CancelAfter(timeout);
                try
                {
                    return await _Lines.Reader.ReadAsync(cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    return null;
                }
                catch (ChannelClosedException)
                {
                    return null;
                }
            }
        }

        /// <summary>
        /// Read lines until one satisfies a predicate, or the timeout passes.
        /// </summary>
        /// <param name="predicate">Predicate.</param>
        /// <param name="timeout">Overall timeout.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The matching line, or null.</returns>
        public async Task<string?> ReadUntilAsync(Func<string, bool> predicate, TimeSpan timeout, CancellationToken token)
        {
            if (predicate == null) throw new ArgumentNullException(nameof(predicate));
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.Elapsed < timeout)
            {
                string? line = await ReadLineAsync(timeout - sw.Elapsed, token).ConfigureAwait(false);
                if (line == null) return null;
                if (predicate(line)) return line;
            }
            return null;
        }

        /// <summary>
        /// Close standard input (the tool sees end of input).
        /// </summary>
        public void CloseInput()
        {
            try
            {
                _Process.StandardInput.Close();
            }
            catch (Exception)
            {
                // Already closed or the tool has ended.
            }
        }

        /// <summary>
        /// Kill the tool and remove its container.
        /// </summary>
        /// <returns>Value task.</returns>
        public async ValueTask DisposeAsync()
        {
            if (_Disposed) return;
            _Disposed = true;
            CloseInput();
            ExternalTool.Kill(_Process, _ContainerName);
            try
            {
                await Task.WhenAll(_Reader, _ErrorReader).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The readers end with the process; a stuck one is abandoned.
            }
            _Process.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task ReadLinesAsync()
        {
            try
            {
                while (true)
                {
                    string? line = await _Process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                    if (line == null) break;
                    _Lines.Writer.TryWrite(line);
                }
            }
            catch (Exception)
            {
                // The process ended.
            }
            finally
            {
                _Lines.Writer.TryComplete();
            }
        }

        private async Task ReadErrorsAsync()
        {
            try
            {
                while (true)
                {
                    string? line = await _Process.StandardError.ReadLineAsync().ConfigureAwait(false);
                    if (line == null) break;
                    lock (_Error)
                    {
                        _Error.AppendLine(line);
                    }
                }
            }
            catch (Exception)
            {
                // The process ended.
            }
        }

        #endregion
    }
}
