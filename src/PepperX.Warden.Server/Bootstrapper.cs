namespace PepperX.Warden.Server
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Sockets;
    using System.Runtime.InteropServices;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core;
    using PepperX.Warden.Server.Routes;
    using PepperX.Warden.Server.Security;
    using PepperX.Warden.Server.Settings;
    using SyslogLogging;

    /// <summary>
    /// Composition root: loads settings, creates logging, and runs the server until SIGINT or SIGTERM.
    /// </summary>
    public static class Bootstrapper
    {
        /// <summary>
        /// Run Warden.
        /// </summary>
        /// <param name="args">Command-line arguments (none are defined yet).</param>
        /// <returns>Process exit code: 0 on a clean stop, 1 on a fatal error, 2 on invalid configuration, 3 after a restart requested through <c>POST /v1.0/restart</c> (the supervisor restarts the process).</returns>
        public static async Task<int> Run(string[] args)
        {
            WardenSettings settings;
            List<string> keyWarnings;
            try
            {
                settings = WardenSettingsManager.Load();
                keyWarnings = WardenSettingsManager.ValidateKeys(settings);
                ListenerCertificates.Validate(settings);
                SettingsFieldError? files = WardenSettingsManager.FileListenerProblem(settings);
                if (files != null) throw new WardenConfigurationException(files.Message);
            }
            catch (WardenConfigurationException ex)
            {
                Console.Error.WriteLine(Constants.ProductName + " cannot start: " + ex.Message);
                return 2;
            }

            LoggingModule logging = CreateLogging(settings.Logging);
            Console.WriteLine(Constants.ProductName + " v" + Constants.ProductVersion);

            foreach (string warning in keyWarnings) logging.Warn("[Bootstrapper] " + warning);
            if (settings.OverriddenFields.Count > 0) logging.Info("[Bootstrapper] set from the environment: " + String.Join(", ", settings.OverriddenFields));
            logging.Info("[Bootstrapper] database provider: " + settings.Database.Type);
            logging.Debug("[Bootstrapper] configuration: " + SettingsRedactor.ToSafeJson(settings, false));

            using (CancellationTokenSource cts = new CancellationTokenSource())
            using (PosixSignalRegistration sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => StopOnSignal(context, cts)))
            using (PosixSignalRegistration sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => StopOnSignal(context, cts)))
            {
                return await RunServerAsync(settings, logging, WardenSettingsManager.ResolveSettingsPath(), cts.Token, keyWarnings).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Run one server until <paramref name="token"/> is cancelled, then dispose it. A failure while starting or
        /// running (for example a management port already in use) is logged and answers 1; a failure while disposing
        /// is logged and never escapes, so the process exits with the code rather than aborting.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <param name="logging">Logging.</param>
        /// <param name="settingsFilePath">Settings file path for <c>PUT /v1.0/settings</c>, or null.</param>
        /// <param name="token">Cancelled to begin shutdown.</param>
        /// <param name="startupWarnings">Warnings already logged (key warnings), audited at start as
        /// <c>ConfigurationWarning</c>; null for none.</param>
        /// <returns>0 on a clean stop, 1 on a fatal error, 3 after a requested restart.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> or <paramref name="logging"/> is null.</exception>
        public static async Task<int> RunServerAsync(WardenSettings settings, LoggingModule logging, string? settingsFilePath, CancellationToken token, IEnumerable<string>? startupWarnings = null)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(logging);
            int exitCode;
            WardenServer server = new WardenServer(settings, logging);
            try
            {
                server.SettingsFilePath = settingsFilePath;
                if (startupWarnings != null) server.StartupWarnings.AddRange(startupWarnings);
                await server.RunAsync(token).ConfigureAwait(false);
                exitCode = server.RestartRequested ? SettingsRoutes.RestartExitCode : 0;
            }
            catch (Exception ex)
            {
                logging.Error("[Bootstrapper] fatal error: " + ex.ToString());
                exitCode = 1;
            }

            try
            {
                server.Dispose();
            }
            catch (Exception ex)
            {
                logging.Error("[Bootstrapper] error while stopping: " + ex.GetType().Name + ": " + ex.Message);
                if (exitCode == 0) exitCode = 1;
            }

            return exitCode;
        }

        private static void StopOnSignal(PosixSignalContext context, CancellationTokenSource cts)
        {
            // Keep the process alive until RunAsync has drained (W1.7); the runtime would otherwise exit at once.
            context.Cancel = true;
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private static LoggingModule CreateLogging(WardenLoggingSettings settings)
        {
            LoggingModule logging;
            if (settings.FileLogging)
            {
                if (!Directory.Exists(settings.LogDirectory)) Directory.CreateDirectory(settings.LogDirectory);
                string path = Path.Combine(settings.LogDirectory, settings.LogFilename);
                logging = new LoggingModule(path, FileLoggingMode.SingleLogFile, settings.ConsoleLogging);
            }
            else
            {
                logging = new LoggingModule();
            }

            // Turning the console on probes for a terminal by default (Console.WindowHeight), which fails in a
            // container, so docker logs would show nothing. Skip the probe: ConsoleLogging decides on its own.
            logging.Settings.DetectConsole = false;
            logging.Settings.EnableConsole = settings.ConsoleLogging;

            List<SyslogServer> servers = new List<SyslogServer>();
            List<string> unresolved = new List<string>();
            foreach (string entry in settings.SyslogServers)
            {
                string host;
                int port;
                if (!WardenLoggingSettings.TryParseSyslogServer(entry, out host, out port)) continue;
                try
                {
                    servers.Add(new SyslogServer(host, port));
                }
                catch (SocketException)
                {
                    unresolved.Add(entry);
                }
            }

            logging.Servers = servers;
            foreach (string entry in unresolved) logging.Warn("[Bootstrapper] syslog server " + entry + " could not be resolved and is skipped");

            Severity minimum;
            if (Enum.TryParse(settings.MinimumSeverity, true, out minimum) && Enum.IsDefined(typeof(Severity), minimum))
            {
                logging.Settings.MinimumSeverity = minimum;
            }

            return logging;
        }
    }
}
