namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Text.Json;
    using System.Text.Unicode;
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
                return await SendAsync(request, null, WithPrefixesBase64(reply)).ConfigureAwait(false);
            });
        }

        /// <summary>
        /// M24.6 for the index prefixes: a prefix that is not valid UTF-8 becomes null in
        /// <c>index_definition.prefixes</c>, and a top-level <c>PrefixesBase64</c> list, parallel to the prefixes,
        /// holds its base64 (null for each text prefix). The list is added only when at least one prefix is not
        /// text, so an all-text index reads exactly as before.
        /// </summary>
        private static CommandReply WithPrefixesBase64(CommandReply reply)
        {
            if (reply.Kind != CommandReplyKindEnum.Map || reply.Entries == null) return reply;
            List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>(reply.Entries.Count + 1);
            List<CommandReply>? base64 = null;
            foreach (KeyValuePair<CommandReply, CommandReply> e in reply.Entries)
            {
                if (IsName(e.Key, "index_definition") && e.Value.Kind == CommandReplyKindEnum.Map && e.Value.Entries != null)
                {
                    List<KeyValuePair<CommandReply, CommandReply>> definition = new List<KeyValuePair<CommandReply, CommandReply>>(e.Value.Entries.Count);
                    foreach (KeyValuePair<CommandReply, CommandReply> d in e.Value.Entries)
                    {
                        if (IsName(d.Key, "prefixes") && d.Value.Items != null)
                        {
                            List<CommandReply> prefixes = new List<CommandReply>(d.Value.Items.Count);
                            List<CommandReply> encoded = new List<CommandReply>(d.Value.Items.Count);
                            bool any = false;
                            foreach (CommandReply prefix in d.Value.Items)
                            {
                                if (prefix.Bytes != null && !Utf8.IsValid(prefix.Bytes))
                                {
                                    any = true;
                                    prefixes.Add(CommandReply.Nil);
                                    encoded.Add(CommandReply.Bulk(Encoding.ASCII.GetBytes(Convert.ToBase64String(prefix.Bytes))));
                                }
                                else
                                {
                                    prefixes.Add(prefix);
                                    encoded.Add(CommandReply.Nil);
                                }
                            }
                            if (any)
                            {
                                base64 = encoded;
                                definition.Add(new KeyValuePair<CommandReply, CommandReply>(d.Key, CommandReply.Arr(prefixes)));
                                continue;
                            }
                        }
                        definition.Add(d);
                    }
                    entries.Add(new KeyValuePair<CommandReply, CommandReply>(e.Key, CommandReply.MapOf(definition)));
                    continue;
                }
                entries.Add(e);
            }
            if (base64 == null) return reply;
            entries.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(Encoding.ASCII.GetBytes("PrefixesBase64")), CommandReply.Arr(base64)));
            return CommandReply.MapOf(entries);
        }

        private static bool IsName(CommandReply reply, string name)
        {
            return reply.Bytes != null && reply.Bytes.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(name));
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
                using (Utf8JsonWriter w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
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
