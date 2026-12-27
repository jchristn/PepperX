namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Models;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// The keys the 0.7.0 migration renamed because they could not be file paths (archive/FILE_PROTOCOLS_PLAN.md F20):
    /// <c>GET /v1.0/admin/key-renames</c> and <c>POST /v1.0/admin/key-renames/enumerate</c>. With <c>Accept: text/csv</c> the
    /// GET answers every matching rename as CSV. A Memory-mode node has nothing to migrate and lists none.
    /// </summary>
    public sealed class KeyRenameRoutes
    {
        #region Private-Members

        private const string _Path = "/v1.0/admin/key-renames";
        private const string _CsvContentType = "text/csv";
        private const string _CsvHeader = "container,old_key,old_key_base64,new_key,rule,renamed_utc\n";
        private const int _CsvPageSize = 1000;
        private const string _Description = "List the keys the 0.7.0 migration renamed because they could not be file paths, ordered by container then old key. " +
            "OldKey is null and OldKeyBase64 is set when the old key was not text. Memory mode lists none.";

        private readonly IMetadataDatabaseDriver _Db;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Metadata database driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="db"/> is null.</exception>
        public KeyRenameRoutes(IMetadataDatabaseDriver db)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Web server.</param>
        /// <exception cref="ArgumentNullException"><paramref name="server"/> is null.</exception>
        public void Register(Webserver server)
        {
            if (server == null) throw new ArgumentNullException(nameof(server));

            server.Get(_Path, request => RouteHelpers.HandleAsync(request, () => ListAsync(request)), openApi => openApi
                .WithTag("Admin").WithDescription(_Description + " Accept: text/csv answers every match as CSV (container,old_key,old_key_base64,new_key,rule,renamed_utc), unpaged.")
                .WithParameter(OpenApiParameterMetadata.Query("container", "Only renames in this container (name)", false))
                .WithParameter(OpenApiParameterMetadata.Query("rule", "Filter: EmptySegment, LeadingSlash, DotSegment, NulByte, LongComponent, FileDirectoryClash, TargetTaken", false))
                .WithParameter(OpenApiParameterMetadata.Query("createdAfterUtc", "Only renames after this time", false))
                .WithParameter(OpenApiParameterMetadata.Query("createdBeforeUtc", "Only renames before this time", false))
                .WithParameter(OpenApiParameterMetadata.Query("maxResults", "Maximum results (1-1000, default 100)", false))
                .WithParameter(OpenApiParameterMetadata.Query("skip", "Records to skip; not with continuationToken", false))
                .WithParameter(OpenApiParameterMetadata.Query("continuationToken", "Token from the previous page", false))
                .WithResponse(200, DataTypeOpenApi.Json("Page", "KeyRenameList"))
                .WithResponse(400, DataTypeOpenApi.Error("A filter is malformed (BadRequest)")));

            server.Post<KeyRenameQuery>(_Path + "/enumerate", request => RouteHelpers.HandleAsync(request, async () =>
                await EnumerateAsync(request.GetData<KeyRenameQuery>() ?? new KeyRenameQuery()).ConfigureAwait(false)), openApi => openApi
                .WithTag("Admin").WithDescription(_Description + " The query is in the body, with the same names in PascalCase.")
                .WithRequestBody(AdminOpenApi.Body("KeyRenameQuery", "Query; every field is optional"))
                .WithResponse(200, DataTypeOpenApi.Json("Page", "KeyRenameList"))
                .WithResponse(400, DataTypeOpenApi.Error("A filter is malformed (BadRequest)")));
        }

        #endregion

        #region Private-Methods

        private async Task<object> ListAsync(ApiRequest request)
        {
            KeyRenameQuery query = StorageQueryReader.Read<KeyRenameQuery>(RouteHelpers.QueryToNvc(request));
            string? accept = request.Http.Request.Headers.Get("Accept");
            if (accept == null || accept.IndexOf(_CsvContentType, StringComparison.OrdinalIgnoreCase) < 0) return await EnumerateAsync(query).ConfigureAwait(false);

            StringBuilder csv = new StringBuilder(_CsvHeader);
            query.MaxResults = _CsvPageSize;
            query.Skip = 0;
            query.ContinuationToken = null;
            while (true)
            {
                EnumerationResult<KeyRename> page = await EnumerateAsync(query).ConfigureAwait(false);
                foreach (KeyRename rename in page.Objects) AppendCsv(csv, rename);
                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) break;
                query.ContinuationToken = page.ContinuationToken;
            }
            request.Http.Response.StatusCode = 200;
            request.Http.Response.ContentType = _CsvContentType;
            await request.Http.Response.Send(Encoding.UTF8.GetBytes(csv.ToString()), request.CancellationToken).ConfigureAwait(false);
            return null!;
        }

        private async Task<EnumerationResult<KeyRename>> EnumerateAsync(KeyRenameQuery query)
        {
            if (_Db.KeyRenames == null)
            {
                return new EnumerationResult<KeyRename> { MaxResults = query.MaxResults, Objects = new List<KeyRename>(), EndOfResults = true, EndUtc = DateTime.UtcNow };
            }
            return await _Db.KeyRenames.EnumerateAsync(query).ConfigureAwait(false);
        }

        private static void AppendCsv(StringBuilder csv, KeyRename rename)
        {
            csv.Append(Field(rename.ContainerName)).Append(',')
                .Append(Field(rename.OldKey ?? String.Empty)).Append(',')
                .Append(Field(rename.OldKeyBase64 ?? String.Empty)).Append(',')
                .Append(Field(rename.NewKey)).Append(',')
                .Append(rename.Rule.ToString()).Append(',')
                .Append(rename.RenamedUtc.ToString("o", CultureInfo.InvariantCulture)).Append('\n');
        }

        private static string Field(string value)
        {
            if (value.IndexOfAny(new char[] { ',', '"', '\n', '\r' }) < 0) return value;
            return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        }

        #endregion
    }
}
