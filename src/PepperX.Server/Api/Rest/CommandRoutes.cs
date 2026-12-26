namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Requests;
    using PepperX.Core.Scripting.Host;
    using PepperX.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// The command interface on REST (D13): <c>POST /v1.0/containers/{container}/command</c> runs one data-type
    /// command, and <c>POST /v1.0/containers/{container}/transaction</c> runs a list of commands atomically with an
    /// optional <c>Watch</c>. Both create the container on first use (P1) and reply with typed JSON (5.4).
    /// </summary>
    public sealed class CommandRoutes
    {
        #region Private-Members

        private readonly DataTypeService? _DataTypes;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dataTypes">The data-type service, or null when the node has no engine (the routes then answer 501).</param>
        public CommandRoutes(DataTypeService? dataTypes)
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

            server.Post("/v1.0/containers/{container}/command", RouteHelpers.WithShareModes(CommandAsync), openApi => openApi
                .WithTag(DataTypeOpenApi.Tag)
                .WithDescription("Run one data-type command against one key. The key is the key or keyBase64 query parameter, or Key or KeyBase64 in the body (\"Key\": \"\" is the empty key; absent or null is keyless; a key that is not valid UTF-8 goes in KeyBase64), and Arguments are the command's remaining arguments (strings or numbers); commands with more keys (SMOVE, ZUNIONSTORE, LMOVE, RENAME) take them as arguments, in the same container. Keyless commands (FT.*, TS.MGET, TS.MRANGE, TS.MREVRANGE, TS.QUERYINDEX, KEYS, SCAN, DBSIZE, RANDOMKEY, FLUSHDB) omit the key. Every string, bit, HyperLogLog, key, hash, list, set, sorted set, geo, and stream command is allowed; blocking, pub/sub, connection, server, and transaction-control commands are refused with 400 CommandNotAllowed. EVAL, EVALSHA, EVAL_RO, EVALSHA_RO, FCALL, and FCALL_RO are refused too unless Resp.Scripting.AllowOnCommandInterface is true; they take no key, so Arguments holds the script (or its SHA-1, or the function name), the number of keys, the keys, and the other arguments, and the script reaches only this container. SCRIPT and FUNCTION run only over RESP. The reply is typed JSON; a Redis error is 400 CommandError with the Redis text verbatim. The container is created if it does not exist.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", "The key the command addresses, percent-decoded to octets (%FF is the byte 0xFF); omit for a keyless command. An empty key= means no key: send the empty key as \"Key\": \"\" in the body", false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", "The key bytes in base64 (standard or URL-safe alphabet, padding optional), for a key that is not valid UTF-8. An empty value is the empty key. Every key source given (key, keyBase64, Key, KeyBase64) must name the same bytes, otherwise 400", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileClientHeader, RouteHelpers.ShareText, false))
                .WithRequestBody(DataTypeOpenApi.CommandRequestBody())
                .WithResponse(200, DataTypeOpenApi.Json("The reply", "CommandResponse"))
                .WithResponse(400, DataTypeOpenApi.Error("CommandError (the Redis error text, for example WRONGTYPE or ERR syntax error), CommandNotAllowed, or BadRequest (key sources that name different keys, invalid base64 in KeyBase64 or keyBase64, a key sent with a keyless command, a property given twice)"))
                .WithResponse(501, DataTypeOpenApi.Error("The node has no data-type engine"))
                .WithResponse(507, DataTypeOpenApi.Error("Memory mode: the memory limit is reached and nothing can be evicted (InsufficientStorage)")));

            server.Post("/v1.0/containers/{container}/transaction", RouteHelpers.WithShareModes(TransactionAsync), openApi => openApi
                .WithTag(DataTypeOpenApi.Tag)
                .WithDescription("Run commands atomically and isolated, as MULTI/EXEC. With Watch, the commands run only if every watched key still has the given version (from x-pepperx-version or metadata; 0 for a key that did not exist); otherwise Executed is false and Replies null. A command that does not parse discards the whole transaction (400 CommandError starting EXECABORT); a runtime error is returned in its place ({ \"Error\": \"...\" }) and later commands still run, as in Redis. Scripts are allowed as on /command; when a script reaches a limit, Durable mode undoes the whole transaction (400 CommandError starting EXECABORT). At most Resp.MaxTransactionCommands commands. The container is created if it does not exist.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileClientHeader, RouteHelpers.ShareText, false))
                .WithRequestBody(DataTypeOpenApi.TransactionRequestBody())
                .WithResponse(200, DataTypeOpenApi.Json("Executed and the replies, or Executed false when a watched key changed", "TransactionResponse"))
                .WithResponse(400, DataTypeOpenApi.Error("EXECABORT (CommandError), CommandNotAllowed, or BadRequest (no commands, too many commands, a Watch entry without Key or KeyBase64, Key and KeyBase64 that name different keys, invalid base64)"))
                .WithResponse(501, DataTypeOpenApi.Error("The node has no data-type engine"))
                .WithResponse(507, DataTypeOpenApi.Error("Memory mode: the memory limit is reached and nothing can be evicted (InsufficientStorage)")));
        }

        #endregion

        #region Private-Methods

        private Task<object> CommandAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                DataTypeService dataTypes = RequireDataTypes();
                string container = RouteHelpers.Container(request);
                CommandRequest body = Body<CommandRequest>(request);
                // An empty ?key= means no key; the empty key is sent in the body as "Key": "" or "KeyBase64": "" (D40).
                // Every source given (?key=, ?keyBase64=, Key, KeyBase64) must name the same bytes (M24.6).
                string? key = RequestKeys.Merge(RouteHelpers.QueryKey(request, true), RequestKeys.Resolve(body.Key, body.KeyBase64));
                body.Key = key;
                body.KeyBase64 = null;

                CommandJson? reply = null;
                try
                {
                    reply = await dataTypes.ExecuteJsonAsync(container, body, CommandSourceEnum.Rest, request.CancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    AddDenials(request, body.ScriptDenials);
                }
                using (reply)
                {
                    return await SendJsonAsync(request, reply).ConfigureAwait(false);
                }
            });
        }

        private Task<object> TransactionAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                DataTypeService dataTypes = RequireDataTypes();
                string container = RouteHelpers.Container(request);
                TransactionRequest body = Body<TransactionRequest>(request);

                CommandJson? result = null;
                try
                {
                    result = await dataTypes.TransactionJsonAsync(container, body, CommandSourceEnum.Rest, request.CancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    AddDenials(request, body.ScriptDenials);
                }
                using (result)
                {
                    return await SendJsonAsync(request, result).ConfigureAwait(false);
                }
            });
        }

        private DataTypeService RequireDataTypes()
        {
            if (_DataTypes == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "The command interface is not available on this node.");
            return _DataTypes;
        }

        private static T Body<T>(ApiRequest request) where T : class, new()
        {
            byte[]? data = request.Http.Request.DataAsBytes;
            if (data == null || data.Length == 0) throw new ArgumentException("A JSON request body is required.");
            try
            {
                return CommandBody.Read<T>(data) ?? throw new ArgumentException("A JSON request body is required.");
            }
            catch (JsonException ex)
            {
                throw new ArgumentException("The request body is not valid JSON for this route: " + ex.Message);
            }
        }

        private static void AddDenials(ApiRequest request, ScriptDenials? denials)
        {
            // Errors carry it too.
            if (denials != null) request.Http.Response.Headers.Add(ScriptDenialEntry.Header, ScriptDenialEntry.TakeJson(denials));
        }

        private static async Task<object> SendJsonAsync(ApiRequest request, CommandJson body)
        {
            request.Http.Response.StatusCode = 200;
            request.Http.Response.ContentType = Constants.JsonContentType;
            using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(request.CancellationToken))
            using (ReplyStream stream = new ReplyStream(body.Json, "REST client " + request.Http.Request.Source.IpAddress + ":" + request.Http.Request.Source.Port, stop))
            {
                if (!body.BeginSend(stream, body.Json.Length))
                {
                    await request.Http.Response.Send(body.Json, request.CancellationToken).ConfigureAwait(false);
                    return null!;
                }
                // A response that is sent as a stream keeps no body for the request history.
                request.Http.Metadata = body.Json;
                // Without this the server keeps the connection of a response that was cut, and the client waits for the rest.
                request.Http.Response.Headers["Connection"] = "close";
                await request.Http.Response.Send(body.Json.Length, stream, stop.Token).ConfigureAwait(false);
            }
            return null!;
        }

        #endregion
    }
}
