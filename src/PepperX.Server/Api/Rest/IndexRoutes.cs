namespace PepperX.Server.Api.Rest
{
    using System;
    using System.IO;
    using System.Text.Json;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// Read-only REST view of the Query Engine's indexes (M11E-08): <c>GET /v1.0/containers/{container}/indexes</c>
    /// lists the index names (<c>FT._LIST</c>), and <c>GET /v1.0/containers/{container}/indexes/{name}</c> returns
    /// the <c>FT.INFO</c> fields as JSON. Indexes are created and changed with <c>FT.*</c> over RESP or
    /// <c>/command</c>.
    /// </summary>
    public sealed class IndexRoutes
    {
        #region Private-Members

        private readonly DataTypeService? _DataTypes;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dataTypes">The data-type service, or null when the node has no engine (the routes then answer 501).</param>
        public IndexRoutes(DataTypeService? dataTypes)
        {
            _DataTypes = dataTypes;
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

            server.Get("/v1.0/containers/{container}/indexes", ListAsync, openApi => openApi
                .WithTag(DataTypeOpenApi.Tag)
                .WithDescription("List the container's Query Engine indexes (FT._LIST): { \"Indexes\": [ \"name\", ... ] }. Read-only; indexes are created and changed with FT.* over RESP or /command.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithResponse(200, DataTypeOpenApi.Json("The index names", "IndexListResponse"))
                .WithResponse(404, DataTypeOpenApi.Error("The container does not exist"))
                .WithResponse(501, DataTypeOpenApi.Error("The node has no data-type engine")));

            server.Get("/v1.0/containers/{container}/indexes/{name}", InfoAsync, openApi => openApi
                .WithTag(DataTypeOpenApi.Tag)
                .WithDescription("One Query Engine index or alias: the FT.INFO fields as a JSON object (index_name, index_definition, attributes, num_docs, indexing, percent_indexed, and the rest, with Redis's names).")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("name", "Index name or alias"))
                .WithResponse(200, DataTypeOpenApi.Json("The FT.INFO fields", "IndexInfoResponse"))
                .WithResponse(404, DataTypeOpenApi.Error("The container or the index does not exist"))
                .WithResponse(501, DataTypeOpenApi.Error("The node has no data-type engine")));
        }

        #endregion

        #region Private-Methods

        private Task<object> ListAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                DataTypeService dataTypes = RequireDataTypes();
                string container = RouteHelpers.Container(request);
                CommandReply reply = await dataTypes.SearchReadAsync(container, new string[] { "FT._LIST" }, request.CancellationToken).ConfigureAwait(false);
                return await SendAsync(request, "Indexes", reply).ConfigureAwait(false);
            });
        }

        private Task<object> InfoAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                DataTypeService dataTypes = RequireDataTypes();
                string container = RouteHelpers.Container(request);
                // Route parameters arrive percent-encoded; an index name may hold any character (idx:users is idx%3Ausers).
                string name = Uri.UnescapeDataString(request.Parameters["name"] ?? String.Empty);
                CommandReply reply;
                try
                {
                    reply = await dataTypes.SearchReadAsync(container, new string[] { "FT.INFO", name }, request.CancellationToken).ConfigureAwait(false);
                }
                catch (CommandException ex) when (ex.Message.StartsWith("SEARCH_INDEX_NOT_FOUND", StringComparison.Ordinal))
                {
                    throw new PepperXException(ApiErrorEnum.NotFound, 404, "Index '" + name + "' was not found.");
                }
                if (reply.IsError && (reply.AsString() ?? String.Empty).StartsWith("SEARCH_INDEX_NOT_FOUND", StringComparison.Ordinal))
                {
                    throw new PepperXException(ApiErrorEnum.NotFound, 404, "Index '" + name + "' was not found.");
                }
                return await SendAsync(request, null, reply).ConfigureAwait(false);
            });
        }

        private DataTypeService RequireDataTypes()
        {
            if (_DataTypes == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "The index routes are not available on this node.");
            return _DataTypes;
        }

        private static async Task<object> SendAsync(ApiRequest request, string? property, CommandReply reply)
        {
            if (reply.IsError) throw new CommandException(reply.AsString() ?? "ERR");
            byte[] json;
            using (MemoryStream ms = new MemoryStream())
            {
                using (Utf8JsonWriter w = new Utf8JsonWriter(ms))
                {
                    if (property != null)
                    {
                        w.WriteStartObject();
                        w.WritePropertyName(property);
                    }
                    CommandReplyJsonMapper.WriteValue(w, reply, false);
                    if (property != null) w.WriteEndObject();
                }
                json = ms.ToArray();
            }
            request.Http.Response.StatusCode = 200;
            request.Http.Response.ContentType = Constants.JsonContentType;
            await request.Http.Response.Send(json, request.CancellationToken).ConfigureAwait(false);
            return null!;
        }

        #endregion
    }
}
