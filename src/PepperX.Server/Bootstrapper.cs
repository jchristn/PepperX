namespace PepperX.Server
{
    using System;
    using System.Collections.Generic;
    using System.Data.Common;
    using System.IO;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Distributed;
    using PepperX.Server.Services;
    using SyslogLogging;

    /// <summary>
    /// Composition root and command-line dispatcher. Supports the default <c>serve</c> action and a
    /// <c>rehydrate --mode Verify|Repair|Rebuild</c> maintenance action, and <c>rehydrate --from-backup &lt;id&gt; [--clear]</c>
    /// to restore a backup (D37).
    /// </summary>
    public static class Bootstrapper
    {
        #region Public-Members

        /// <summary>
        /// The one line printed when <c>rehydrate</c> is run against Memory-mode settings (exit code 2).
        /// </summary>
        public static string RehydrateRefusedInMemoryMode
        {
            get
            {
                return "PepperX cannot rehydrate: Memory mode keeps no extent files or database to rebuild from (set Storage.Driver to Distributed and Database.Type to Postgresql for Durable mode).";
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run the requested action.
        /// </summary>
        /// <param name="args">Command-line arguments.</param>
        /// <returns>Process exit code.</returns>
        public static async Task<int> RunAsync(string[] args)
        {
            PepperXSettings settings;
            List<string> problems = new List<string>();
            string? settingsError;
            bool isKeyCheck = args.Length > 0 && String.Equals(args[0], KeyCheckCommand.Name, StringComparison.OrdinalIgnoreCase);
            try
            {
                settings = SettingsManager.Load(isKeyCheck ? KeyCheckCommand.SettingsPath(args[1..]) : null, problems);
            }
            catch (ArgumentException ex)
            {
                Console.Error.WriteLine("PepperX cannot start: " + ex.Message);
                return 2;
            }

            if (isKeyCheck)
            {
                // F20: what the 0.7.0 migration would rename, read without migrating.
                try
                {
                    return await new KeyCheckCommand(Console.Out).RunAsync(args[1..], settings).ConfigureAwait(false);
                }
                catch (Npgsql.NpgsqlException ex)
                {
                    Console.Error.WriteLine("PepperX cannot read the database: " + ex.Message);
                    return 1;
                }
            }

            if (args.Length > 0 && String.Equals(args[0], StorageConversionCommand.Name, StringComparison.OrdinalIgnoreCase))
            {
                return await ConvertStorageAsync(args, settings).ConfigureAwait(false);
            }

            if (!settings.Validate(out settingsError))
            {
                Console.Error.WriteLine("PepperX cannot start: " + settingsError);
                return 2;
            }

            LoggingModule logging = CreateLogging(settings.Logging);
            foreach (string problem in problems) logging.Warn("[Bootstrapper] " + problem);

            if (args.Length > 0 && String.Equals(args[0], "rehydrate", StringComparison.OrdinalIgnoreCase))
            {
                // D14: a Memory-mode node persists nothing, so there is nothing to rebuild from.
                if (settings.GetMode() == ServerModeEnum.Memory)
                {
                    Console.Error.WriteLine(RehydrateRefusedInMemoryMode);
                    return 2;
                }

                return await RehydrateAsync(args, settings, logging).ConfigureAwait(false);
            }

            Console.WriteLine(Constants.Logo);
            Console.WriteLine(Constants.ProductName + " v" + Constants.ProductVersion);

            string serviceInstanceId = String.IsNullOrEmpty(settings.Cluster.NodeId)
                ? Environment.MachineName
                : settings.Cluster.NodeId;
            TelemetryModule telemetry = TelemetryModule.Start(settings.Telemetry, serviceInstanceId, logging, settings.GetMode());

            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                Console.CancelKeyPress += (sender, e) =>
                {
                    e.Cancel = true;
                    cts.Cancel();
                };

                PepperXServer server = new PepperXServer(settings, logging);
                try
                {
                    await server.RunAsync(cts.Token).ConfigureAwait(false);
                    return 0;
                }
                catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is IOException || ex is PepperXException || ex is DbException || ex is SocketException)
                {
                    // These say what is wrong. The stack trace is of use only to a developer.
                    logging.Error("[Bootstrapper] stopped: " + ex.Message);
                    logging.Debug("[Bootstrapper] " + ex);
                    Console.Error.WriteLine("PepperX stopped: " + ex.Message);
                    return 1;
                }
                catch (Exception ex)
                {
                    logging.Error("[Bootstrapper] fatal error: " + ex.ToString());
                    Console.Error.WriteLine("PepperX stopped: " + ex.Message);
                    return 1;
                }
                finally
                {
                    telemetry.ForceFlush();
                    telemetry.Dispose();
                }
            }
        }

        #endregion

        #region Private-Methods

        private static async Task<int> RehydrateAsync(string[] args, PepperXSettings settings, LoggingModule logging)
        {
            RehydrationModeEnum mode = RehydrationModeEnum.Verify;
            string? fromBackup = null;
            bool clear = false;
            for (int i = 1; i < args.Length; i++)
            {
                if (String.Equals(args[i], "--clear", StringComparison.OrdinalIgnoreCase)) clear = true;
                if (i >= args.Length - 1) continue;
                if (String.Equals(args[i], "--mode", StringComparison.OrdinalIgnoreCase))
                {
                    if (!Enum.TryParse(args[i + 1], ignoreCase: true, out mode)) mode = RehydrationModeEnum.Verify;
                }
                if (String.Equals(args[i], "--from-backup", StringComparison.OrdinalIgnoreCase)) fromBackup = args[i + 1];
            }

            IMetadataDatabaseDriver db = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(settings.Database, logging).ConfigureAwait(false);
            DistributedExtentStorageDriver? storage = null;
            try
            {
                storage = await ExtentStorageDriverFactory.CreateDistributedAsync(settings.Storage, db, "rehydrate-" + Environment.MachineName, logging).ConfigureAwait(false);

                if (!String.IsNullOrEmpty(fromBackup))
                {
                    // D37: restore a backup into the containers it came from, registering it from its export when
                    // this database has never seen it (a fresh or older database).
                    BackupService backups = CreateMaintenanceBackupService(db, storage, settings, logging);
                    BackupRestoreResult restored = await backups.RestoreAsync(fromBackup, new BackupRestoreRequest { ClearTarget = clear }).ConfigureAwait(false);
                    Console.WriteLine(new PepperXSerializer().SerializeJson(restored, true));
                    return restored.Failed == 0 ? 0 : 1;
                }

                RehydrationService rehydration = new RehydrationService(db, storage, logging);
                RehydrationReport report = await rehydration.RehydrateAsync(mode).ConfigureAwait(false);

                PepperXSerializer serializer = new PepperXSerializer();
                Console.WriteLine(serializer.SerializeJson(report, true));
                return report.Success ? 0 : 1;
            }
            catch (InvalidOperationException ex) when (storage == null)
            {
                Console.Error.WriteLine("PepperX cannot rehydrate: " + ex.Message);
                return 2;
            }
            finally
            {
                if (storage != null) await storage.DisposeAsync().ConfigureAwait(false);
                await db.DisposeAsync().ConfigureAwait(false);
            }
        }

        private static async Task<int> ConvertStorageAsync(string[] args, PepperXSettings settings)
        {
            LoggingModule logging = CreateLogging(settings.Logging);
            // Its own messages say what happens. The log would come between them.
            logging.Settings.EnableConsole = false;
            StorageConversionCommand command = new StorageConversionCommand(settings, logging, Console.Out, Console.IsInputRedirected ? null : Console.In);
            string? error;
            if (!settings.Validate(out error))
            {
                Console.Error.WriteLine("PepperX cannot convert its storage: " + error);
                return 1;
            }
            using (CancellationTokenSource stop = new CancellationTokenSource())
            {
                ConsoleCancelEventHandler cancel = (sender, e) =>
                {
                    e.Cancel = true;
                    stop.Cancel();
                };
                Console.CancelKeyPress += cancel;
                try
                {
                    return await command.RunAsync(args[1..], stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    Console.Out.WriteLine();
                    Console.Out.WriteLine("Stopped. Run the same command again to go on.");
                    return 1;
                }
                catch (Exception ex) when (ex is StorageUnavailableException || ex is IOException || ex is Npgsql.NpgsqlException)
                {
                    logging.Error("[Bootstrapper] conversion stopped: " + ex);
                    Console.Error.WriteLine();
                    Console.Error.WriteLine("The conversion stopped: " + ex.Message + " What was converted stays converted. Run the same command again to go on.");
                    return 1;
                }
                finally
                {
                    Console.CancelKeyPress -= cancel;
                }
            }
        }

        /// <summary>
        /// A backup service for maintenance commands run without the server (<c>rehydrate --from-backup</c>).
        /// </summary>
        /// <param name="db">Initialized database driver.</param>
        /// <param name="storage">Initialized storage driver.</param>
        /// <param name="settings">Settings.</param>
        /// <param name="logging">Logging module.</param>
        /// <returns>The service.</returns>
        internal static BackupService CreateMaintenanceBackupService(IMetadataDatabaseDriver db, IExtentStorageDriver storage, PepperXSettings settings, LoggingModule logging)
        {
            PepperX.Core.Caching.ContainerCacheManager cache = new PepperX.Core.Caching.ContainerCacheManager(logging);
            ObjectDeleteService deletes = new ObjectDeleteService(db, storage, settings, new LocalLockRegistry(), cache, logging);
            ContainerService containers = new ContainerService(db, storage, deletes, cache) { Files = settings.Files };
            return new BackupService(db, storage, settings, containers, deletes, cache, null, null, settings.Cluster.NodeId, logging);
        }

        private static LoggingModule CreateLogging(PepperX.Core.Settings.LoggingSettings settings)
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

            // The module filters every destination (console, file, syslog, and the OTLP log bridge) by this level.
            Severity minimum;
            if (Enum.TryParse(settings.MinimumSeverity, ignoreCase: true, out minimum) && Enum.IsDefined(typeof(Severity), minimum))
            {
                logging.Settings.MinimumSeverity = minimum;
            }
            else
            {
                logging.Settings.MinimumSeverity = Severity.Info;
                logging.Warn("[Bootstrapper] unrecognized Logging.MinimumSeverity '" + settings.MinimumSeverity + "'; using Info");
            }

            return logging;
        }

        #endregion
    }
}
