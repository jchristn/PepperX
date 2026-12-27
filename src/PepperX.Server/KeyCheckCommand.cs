namespace PepperX.Server
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;

    /// <summary>
    /// <c>pepperx check-keys [--container NAME] [--format text|csv] [--settings FILE]</c>: prints what the 0.7.0 migration
    /// would rename because a key cannot be a file path (archive/FILE_PROTOCOLS_PLAN.md F20), and changes nothing. It reads a 0.6.x
    /// database as well as a migrated one. Exit codes: 0 nothing would be renamed, 3 something would, 1 refused.
    /// </summary>
    public sealed class KeyCheckCommand
    {
        #region Public-Members

        /// <summary>
        /// Name of the command.
        /// </summary>
        public const string Name = "check-keys";

        /// <summary>
        /// Exit code when keys would be renamed.
        /// </summary>
        public const int RenamesFound = 3;

        #endregion

        #region Private-Members

        private const int _Refused = 1;
        private readonly TextWriter _Output;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="output">Where the list goes.</param>
        public KeyCheckCommand(TextWriter output)
        {
            _Output = output ?? throw new ArgumentNullException(nameof(output));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The settings file the arguments name, or null.
        /// </summary>
        /// <param name="args">Arguments after the name of the command.</param>
        /// <returns>Path, or null.</returns>
        public static string? SettingsPath(IReadOnlyList<string> args)
        {
            ArgumentNullException.ThrowIfNull(args);
            for (int i = 0; i < args.Count - 1; i++)
            {
                if (String.Equals(args[i], "--settings", StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            }
            return null;
        }

        /// <summary>
        /// Run the command.
        /// </summary>
        /// <param name="args">Arguments after the name of the command.</param>
        /// <param name="settings">Settings.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Exit code.</returns>
        public async Task<int> RunAsync(IReadOnlyList<string> args, PepperXSettings settings, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(args);
            ArgumentNullException.ThrowIfNull(settings);
            string? container = null;
            bool csv = false;
            for (int i = 0; i < args.Count; i++)
            {
                string arg = args[i];
                bool hasValue = i < args.Count - 1;
                if (String.Equals(arg, "--container", StringComparison.OrdinalIgnoreCase) && hasValue) container = args[++i];
                else if (String.Equals(arg, "--format", StringComparison.OrdinalIgnoreCase) && hasValue)
                {
                    string format = args[++i];
                    if (String.Equals(format, "csv", StringComparison.OrdinalIgnoreCase)) csv = true;
                    else if (!String.Equals(format, "text", StringComparison.OrdinalIgnoreCase)) return Refuse("--format is text or csv, not '" + format + "'.");
                }
                else if (String.Equals(arg, "--settings", StringComparison.OrdinalIgnoreCase) && hasValue) i++;
                else return Refuse("Unknown option '" + arg + "'. Use --container NAME, --format text|csv, or --settings FILE.");
            }
            if (settings.Database.Type != PepperX.Core.Enums.DatabaseTypeEnum.Postgresql) return Refuse("Only a PostgreSQL database has keys to check; a Memory-mode node keeps nothing.");

            List<KeyRename> renames = await PostgresqlKeyCheck.PlanAsync(settings.Database, container, token).ConfigureAwait(false);
            if (csv)
            {
                _Output.WriteLine("container,old_key,old_key_base64,new_key,rule");
                foreach (KeyRename r in renames) _Output.WriteLine(Field(r.ContainerName) + "," + Field(r.OldKey ?? String.Empty) + "," + (r.OldKeyBase64 ?? String.Empty) + "," + Field(r.NewKey) + "," + r.Rule);
            }
            else
            {
                foreach (KeyRename r in renames)
                {
                    string old = r.OldKey ?? ("base64:" + r.OldKeyBase64);
                    _Output.WriteLine(r.ContainerName + ": '" + old + "' -> '" + r.NewKey + "' (" + r.Rule + ")");
                }
                _Output.WriteLine(renames.Count == 0
                    ? "No key would be renamed."
                    : renames.Count.ToString(CultureInfo.InvariantCulture) + " key(s) would be renamed. The upgrade records each rename; GET /v1.0/admin/key-renames lists them afterwards.");
            }
            return renames.Count == 0 ? 0 : RenamesFound;
        }

        #endregion

        #region Private-Methods

        private int Refuse(string message)
        {
            _Output.WriteLine(message);
            return _Refused;
        }

        private static string Field(string value)
        {
            if (value.IndexOfAny(new char[] { ',', '"', '\n', '\r' }) < 0) return value;
            return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        }

        #endregion
    }
}
