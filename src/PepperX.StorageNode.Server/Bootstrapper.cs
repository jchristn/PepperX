namespace PepperX.StorageNode.Server
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Runtime.InteropServices;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core.Settings;
    using PepperX.StorageNode.Server.Services;
    using PepperX.StorageNode.Server.Settings;
    using SyslogLogging;

    /// <summary>
    /// Loads the settings, creates the logging, and runs the server until SIGINT or SIGTERM.
    /// </summary>
    public static class Bootstrapper
    {
        private const string _Header = "[Bootstrapper] ";

        /// <summary>
        /// Run a storage node.
        /// </summary>
        /// <returns>0 after a clean stop, 1 after a fatal error, 2 when the settings are invalid.</returns>
        public static async Task<int> RunAsync()
        {
            StorageNodeSettings settings;
            List<string> problems = new List<string>();
            try
            {
                settings = StorageNodeSettingsManager.Load(null, Environment.GetEnvironmentVariable, problems);
            }
            catch (Exception e) when (e is InvalidDataException || e is IOException || e is UnauthorizedAccessException)
            {
                Console.Error.WriteLine("PepperX storage node cannot start: " + e.Message);
                return 2;
            }

            using (LoggingModule logging = CreateLogging(settings.Logging))
            using (CancellationTokenSource stop = new CancellationTokenSource())
            using (PosixSignalRegistration.Create(PosixSignal.SIGINT, context => Stop(context, stop)))
            using (PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => Stop(context, stop)))
            {
                foreach (string problem in problems) logging.Warn(_Header + problem);
                if (String.IsNullOrWhiteSpace(settings.FailureDomain.Host) && File.Exists("/.dockerenv"))
                    logging.Warn(_Header + "FailureDomain.Host is not set. The host name of a container is its own, so two storage nodes on one machine count as two hosts. Set PEPPERX_STORAGE_NODE_HOST to the name of the machine.");
                try
                {
                    using (StorageNodeServer server = new StorageNodeServer(settings, logging))
                    using (TelemetryExporter.Start(settings.Telemetry, server.Service.StorageNodeId, logging))
                    {
                        server.Start();
                        logging.Info(_Header + "storage node " + server.Service.StorageNodeId + " listens on " + (settings.Rest.Ssl ? "https://" : "http://") + settings.Rest.Hostname + ":" + settings.Rest.Port);
                        try
                        {
                            await Task.Delay(Timeout.Infinite, stop.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            logging.Info(_Header + "stopping");
                        }
                    }
                    return 0;
                }
                catch (Exception e) when (ReasonOf(e, settings) != null)
                {
                    logging.Alert(_Header + "cannot start: " + ReasonOf(e, settings));
                    logging.Debug(_Header + e);
                    Console.Error.WriteLine("PepperX storage node cannot start: " + ReasonOf(e, settings));
                    return 2;
                }
                catch (Exception e)
                {
                    logging.Alert(_Header + "fatal error: " + e);
                    Console.Error.WriteLine("PepperX storage node stopped: " + e.Message);
                    return 1;
                }
            }
        }

        private static string? ReasonOf(Exception e, StorageNodeSettings settings)
        {
            if (e is CryptographicException) return "Rest.PfxCertificateFile '" + settings.Rest.PfxCertificateFile + "' cannot be read. Check the file and Rest.PfxCertificatePassword (PEPPERX_STORAGE_NODE_PFX_CERTIFICATE_PASSWORD): " + e.Message;
            if (e is SocketException || e.InnerException is SocketException || e is HttpListenerException)
                return "cannot listen on " + settings.Rest.Hostname + ":" + settings.Rest.Port + ". Check Rest.Hostname and Rest.Port (PEPPERX_STORAGE_NODE_PORT): " + e.Message;
            return e is InvalidOperationException || e is InvalidDataException || e is IOException || e is UnauthorizedAccessException ? e.Message : null;
        }

        private static void Stop(PosixSignalContext context, CancellationTokenSource stop)
        {
            context.Cancel = true;
            stop.Cancel();
        }

        private static LoggingModule CreateLogging(StorageNodeLoggingSettings settings)
        {
            LoggingModule logging;
            if (settings.FileLogging)
            {
                Directory.CreateDirectory(settings.LogDirectory);
                logging = new LoggingModule(Path.Combine(settings.LogDirectory, settings.LogFilename), FileLoggingMode.SingleLogFile, settings.ConsoleLogging);
            }
            else
            {
                logging = new LoggingModule();
            }
            // The probe for a terminal fails in a container, and docker logs would show nothing.
            logging.Settings.DetectConsole = false;
            logging.Settings.EnableConsole = settings.ConsoleLogging;
            if (Enum.TryParse(settings.MinimumSeverity, true, out Severity minimum) && Enum.IsDefined(minimum)) logging.Settings.MinimumSeverity = minimum;
            return logging;
        }
    }
}
