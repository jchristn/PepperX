namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Exports a container's Query Engine catalog and recreates it in another container by replaying the commands that
    /// made it (<c>FT.CREATE</c>, <c>FT.ALTER</c>, <c>FT.SYNUPDATE</c>, <c>FT.ALIASADD</c>, <c>FT.DICTADD</c>) through the
    /// engine, so both modes build the indexes from the objects the target holds (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN10).
    /// </summary>
    public static class SearchCatalogTransfer
    {
        #region Private-Members

        private const int _DictionaryChunk = 1000;
        private const int _SynonymChunk = 1000;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Export a container's catalog.
        /// </summary>
        /// <param name="engine">Data-type engine.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="containerName">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Catalog (empty when the container has no indexes or dictionaries).</returns>
        public static Task<SearchCatalogExport> ExportAsync(IDataTypeEngine engine, string containerId, string containerName, CancellationToken token = default)
        {
            if (engine == null) throw new ArgumentNullException(nameof(engine));
            return engine.SearchCatalogExportAsync(Context(containerId, containerName), token);
        }

        /// <summary>
        /// Recreate a catalog in a container. Each index is created, altered, given its synonym groups and aliases in that
        /// order; dictionaries follow. A command that fails is skipped with a warning and the rest go on: an index that
        /// cannot be created leaves out its alters, synonyms, and aliases. <c>SKIPINITIALSCAN</c> is left out of
        /// <c>FT.CREATE</c> and <c>FT.ALTER</c>, because every object of the target is already there: the index covers all of
        /// them, where the source's covered only those written after it was made.
        /// </summary>
        /// <param name="engine">Data-type engine.</param>
        /// <param name="containerId">Target container identifier.</param>
        /// <param name="containerName">Target container name.</param>
        /// <param name="catalog">Catalog.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Warnings, one per command that failed.</returns>
        public static async Task<List<string>> ImportAsync(IDataTypeEngine engine, string containerId, string containerName, SearchCatalogExport catalog, CancellationToken token = default)
        {
            if (engine == null) throw new ArgumentNullException(nameof(engine));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            List<string> warnings = new List<string>();
            DataTypeContext context = Context(containerId, containerName);

            foreach (SearchCatalogIndex index in catalog.Indexes)
            {
                token.ThrowIfCancellationRequested();
                List<byte[]> create;
                try
                {
                    create = StripSkipInitialScan(Decode(index.CreateArguments));
                }
                catch (FormatException)
                {
                    warnings.Add("Index '" + index.Name + "' was not recreated: its definition is not valid base64.");
                    continue;
                }
                string? error = await RunAsync(engine, context, create, token).ConfigureAwait(false);
                if (error != null)
                {
                    warnings.Add("Index '" + index.Name + "' was not recreated: " + error);
                    continue;
                }

                foreach (List<string> alter in index.AlterArguments)
                {
                    try
                    {
                        error = await RunAsync(engine, context, StripSkipInitialScan(Decode(alter)), token).ConfigureAwait(false);
                    }
                    catch (FormatException)
                    {
                        error = "the command is not valid base64";
                    }
                    if (error != null) warnings.Add("FT.ALTER of index '" + index.Name + "' was not replayed: " + error);
                }

                foreach (KeyValuePair<string, List<string>> group in index.SynonymGroups)
                {
                    for (int i = 0; i < group.Value.Count; i += _SynonymChunk)
                    {
                        List<byte[]> args = new List<byte[]> { Utf8("FT.SYNUPDATE"), Utf8(index.Name), Utf8(group.Key) };
                        int end = Math.Min(group.Value.Count, i + _SynonymChunk);
                        for (int j = i; j < end; j++) args.Add(Utf8(group.Value[j]));
                        error = await RunAsync(engine, context, args, token).ConfigureAwait(false);
                        if (error != null)
                        {
                            warnings.Add("Synonym group '" + group.Key + "' of index '" + index.Name + "' was not recreated: " + error);
                            break;
                        }
                    }
                }

                foreach (string alias in index.Aliases)
                {
                    error = await RunAsync(engine, context, new List<byte[]> { Utf8("FT.ALIASADD"), Utf8(alias), Utf8(index.Name) }, token).ConfigureAwait(false);
                    if (error != null) warnings.Add("Alias '" + alias + "' of index '" + index.Name + "' was not recreated: " + error);
                }
            }

            foreach (KeyValuePair<string, List<string>> dictionary in catalog.Dictionaries)
            {
                token.ThrowIfCancellationRequested();
                for (int i = 0; i < dictionary.Value.Count; i += _DictionaryChunk)
                {
                    List<byte[]> args = new List<byte[]> { Utf8("FT.DICTADD"), Utf8(dictionary.Key) };
                    int end = Math.Min(dictionary.Value.Count, i + _DictionaryChunk);
                    for (int j = i; j < end; j++) args.Add(Utf8(dictionary.Value[j]));
                    string? error = await RunAsync(engine, context, args, token).ConfigureAwait(false);
                    if (error != null)
                    {
                        warnings.Add("Dictionary '" + dictionary.Key + "' was not recreated: " + error);
                        break;
                    }
                }
            }
            return warnings;
        }

        #endregion

        #region Private-Methods

        private static DataTypeContext Context(string containerId, string containerName)
        {
            return new DataTypeContext(new DataTypeContainer(containerId, containerName))
            {
                Source = CommandSourceEnum.Rest,
                CanBlock = false
            };
        }

        private static async Task<string?> RunAsync(IDataTypeEngine engine, DataTypeContext context, List<byte[]> args, CancellationToken token)
        {
            try
            {
                List<ReadOnlyMemory<byte>> raw = new List<ReadOnlyMemory<byte>>(args.Count);
                foreach (byte[] a in args) raw.Add(a);
                CommandArguments arguments = new CommandArguments(raw);
                DataTypeCommand? command;
                if (!SearchCommandParser.TryParse(arguments, out command) || command == null)
                    return "'" + (args.Count > 0 ? Encoding.UTF8.GetString(args[0]) : String.Empty) + "' is not a Query Engine command";
                CommandReply reply = await command.ExecuteAsync(engine, context, token).ConfigureAwait(false);
                return reply.IsError ? (reply.AsString() ?? reply.ToString()) : null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        private static List<byte[]> Decode(List<string> encoded)
        {
            List<byte[]> args = new List<byte[]>(encoded.Count);
            foreach (string e in encoded) args.Add(Convert.FromBase64String(e));
            return args;
        }

        // SKIPINITIALSCAN is an option before SCHEMA in both FT.CREATE and FT.ALTER.
        private static List<byte[]> StripSkipInitialScan(List<byte[]> args)
        {
            List<byte[]> result = new List<byte[]>(args.Count);
            bool inSchema = false;
            for (int i = 0; i < args.Count; i++)
            {
                if (i >= 2 && !inSchema)
                {
                    string text = Encoding.UTF8.GetString(args[i]);
                    if (String.Equals(text, "SCHEMA", StringComparison.OrdinalIgnoreCase)) inSchema = true;
                    else if (String.Equals(text, "SKIPINITIALSCAN", StringComparison.OrdinalIgnoreCase)) continue;
                }
                result.Add(args[i]);
            }
            return result;
        }

        private static byte[] Utf8(string s)
        {
            return Encoding.UTF8.GetBytes(s);
        }

        #endregion
    }
}
