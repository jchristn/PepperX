namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Core.Smb;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// SMB shares and accounts of the controllers (FILE_PROTOCOLS_PLAN.md FP8.2, design/files/DX.md): <c>/v1.0/admin/smb/shares</c>
    /// and <c>/v1.0/admin/smb/accounts</c>. They work whether or not <c>Smb.Enabled</c> is set; a change reaches this
    /// controller's listener at once and the other controllers within a third of <c>Files.LockLeaseSeconds</c>.
    /// </summary>
    public sealed class SmbRoutes
    {
        #region Public-Members

        /// <summary>
        /// OpenAPI tag.
        /// </summary>
        public const string Tag = "File sharing";

        #endregion

        #region Private-Members

        private const string _Shares = "/v1.0/admin/smb/shares";
        private const string _Accounts = "/v1.0/admin/smb/accounts";
        private const string _ShareText = "SMB share: a container, or a folder in it, offered to SMB clients on given networks. The share holds the folder's object ID, so it follows a rename of the folder.";
        private const string _AccountText = "SMB account on the controllers: a user name and password for SMB clients, with the POSIX IDs files are created with. Neither the password nor its NT one-way function value is ever returned.";

        private readonly SmbShareService _ShareService;
        private readonly SmbAccountService _AccountService;
        private readonly Func<SmbFrontend?> _Frontend;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="shares">Share service.</param>
        /// <param name="accounts">Account service.</param>
        /// <param name="frontend">The SMB listener, or null when SMB is off.</param>
        public SmbRoutes(SmbShareService shares, SmbAccountService accounts, Func<SmbFrontend?> frontend)
        {
            _ShareService = shares ?? throw new ArgumentNullException(nameof(shares));
            _AccountService = accounts ?? throw new ArgumentNullException(nameof(accounts));
            _Frontend = frontend ?? throw new ArgumentNullException(nameof(frontend));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Web server.</param>
        public void Register(Webserver server)
        {
            ArgumentNullException.ThrowIfNull(server);
            RegisterShares(server);
            RegisterAccounts(server);
        }

        /// <summary>
        /// Register the tag and the schemas.
        /// </summary>
        /// <param name="api">OpenAPI settings.</param>
        public static void RegisterOpenApi(OpenApiSettings api)
        {
            ArgumentNullException.ThrowIfNull(api);
            api.Tags.Add(new OpenApiTag { Name = Tag, Description = "SMB shares and accounts (FILE_PROTOCOLS_PLAN.md FP8)" });
        }

        #endregion

        #region Private-Methods

        private void RegisterShares(Webserver server)
        {
            server.Get(_Shares, request => RouteHelpers.HandleAsync(request, async () =>
                await _ShareService.EnumerateAsync(StorageQueryReader.Read<SmbShareQuery>(RouteHelpers.QueryToNvc(request)), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(Tag).WithDescription("List SMB shares ordered by name, ignoring case. " + _ShareText)
                .WithParameter(OpenApiParameterMetadata.Query("container", "Only shares of this container (name)", false))
                .WithParameter(OpenApiParameterMetadata.Query("prefix", "Only names starting with this, ignoring case", false))
                .WithParameter(OpenApiParameterMetadata.Query("maxResults", "Maximum results (1-1000, default 100)", false))
                .WithParameter(OpenApiParameterMetadata.Query("skip", "Records to skip; not with continuationToken", false))
                .WithParameter(OpenApiParameterMetadata.Query("continuationToken", "Token from the previous page", false))
                .WithResponse(200, DataTypeOpenApi.Json("Page", "SmbShareList")));

            server.Post<SmbShareQuery>(_Shares + "/enumerate", request => RouteHelpers.HandleAsync(request, async () =>
                await _ShareService.EnumerateAsync(request.GetData<SmbShareQuery>() ?? new SmbShareQuery(), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(Tag).WithDescription("List SMB shares with the query in the body (Container, Prefix, MaxResults, Skip, ContinuationToken).")
                .WithRequestBody(AdminOpenApi.Body("SmbShareQuery", "Query; every field is optional"))
                .WithResponse(200, DataTypeOpenApi.Json("Page", "SmbShareList")));

            server.Post<SmbShareRequest>(_Shares, request => RouteHelpers.HandleAsync(request, async () =>
            {
                SmbShare share = await _ShareService.CreateAsync(Body<SmbShareRequest>(request), request.CancellationToken).ConfigureAwait(false);
                await RefreshAsync().ConfigureAwait(false);
                request.Http.Response.StatusCode = 201;
                return share;
            }), openApi => openApi
                .WithTag(Tag).WithDescription("Create an SMB share. " + _ShareText + " Warnings says when clients cannot connect yet (SMB off, guests off) or when the share is lost on restart (Memory mode).")
                .WithRequestBody(AdminOpenApi.Body("SmbShareRequest", "Name (default the container name), ContainerName, Path, ClientNetworks, ReadOnly, Accounts, GuestAccess, Encryption, WriteThroughAlways", true))
                .WithResponse(201, DataTypeOpenApi.Json("The share", "SmbShare"))
                .WithResponse(400, DataTypeOpenApi.Error("A field is not valid (BadRequest; Context.Field names it)"))
                .WithResponse(404, DataTypeOpenApi.Error("The container, the folder, or a listed account does not exist (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("Another share has the name, ignoring case (Conflict), or Path is a file (NotADirectory)")));

            server.Get(_Shares + "/{id}", request => RouteHelpers.HandleAsync(request, async () =>
                await _ShareService.ReadAsync(Required(request, "id", "Share ID"), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(Tag).WithDescription("Read an SMB share, with the folder's current path and the last client that connected.")
                .WithParameter(OpenApiParameterMetadata.Path("id", "Share ID (shr_...)"))
                .WithResponse(200, DataTypeOpenApi.Json("The share", "SmbShare"))
                .WithResponse(404, DataTypeOpenApi.Error("No such share (NotFound)")));

            server.Put<SmbShareRequest>(_Shares + "/{id}", request => RouteHelpers.HandleAsync(request, async () =>
            {
                SmbShare share = await _ShareService.UpdateAsync(Required(request, "id", "Share ID"), Body<SmbShareRequest>(request), request.CancellationToken).ConfigureAwait(false);
                await RefreshAsync().ConfigureAwait(false);
                return share;
            }), openApi => openApi
                .WithTag(Tag).WithDescription("Replace an SMB share. Connected clients see a changed ReadOnly, WriteThroughAlways, or folder at their next request; a new name or access rule applies to the next connection.")
                .WithParameter(OpenApiParameterMetadata.Path("id", "Share ID (shr_...)"))
                .WithRequestBody(AdminOpenApi.Body("SmbShareRequest", "The whole share; a field left out takes its default", true))
                .WithResponse(200, DataTypeOpenApi.Json("The share", "SmbShare"))
                .WithResponse(400, DataTypeOpenApi.Error("A field is not valid (BadRequest; Context.Field names it)"))
                .WithResponse(404, DataTypeOpenApi.Error("No such share, container, folder, or account (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("Another share has the name (Conflict), or Path is a file (NotADirectory)")));

            server.Delete(_Shares + "/{id}", request => RouteHelpers.HandleAsync(request, async () =>
            {
                await _ShareService.DeleteAsync(Required(request, "id", "Share ID"), request.CancellationToken).ConfigureAwait(false);
                await RefreshAsync().ConfigureAwait(false);
                request.Http.Response.StatusCode = 204;
                return null!;
            }), openApi => openApi
                .WithTag(Tag).WithDescription("Delete an SMB share. The files stay. Connected clients get STATUS_NETWORK_NAME_DELETED at their next request.")
                .WithParameter(OpenApiParameterMetadata.Path("id", "Share ID (shr_...)"))
                .WithResponse(204, OpenApiResponseMetadata.Create("Deleted"))
                .WithResponse(404, DataTypeOpenApi.Error("No such share (NotFound)")));
        }

        private void RegisterAccounts(Webserver server)
        {
            server.Get(_Accounts, request => RouteHelpers.HandleAsync(request, async () =>
                await _AccountService.EnumerateAsync(StorageQueryReader.Read<SmbAccountQuery>(RouteHelpers.QueryToNvc(request)), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(Tag).WithDescription("List SMB accounts ordered by name, ignoring case: accounts from Smb.Accounts (Source Settings) and accounts made here (Source Api). " + _AccountText)
                .WithParameter(OpenApiParameterMetadata.Query("source", "Only Api or Settings accounts", false))
                .WithParameter(OpenApiParameterMetadata.Query("prefix", "Only names starting with this, ignoring case", false))
                .WithParameter(OpenApiParameterMetadata.Query("maxResults", "Maximum results (1-1000, default 100)", false))
                .WithParameter(OpenApiParameterMetadata.Query("skip", "Records to skip; not with continuationToken", false))
                .WithParameter(OpenApiParameterMetadata.Query("continuationToken", "Token from the previous page", false))
                .WithResponse(200, DataTypeOpenApi.Json("Page", "SmbAccountList")));

            server.Post<SmbAccountQuery>(_Accounts + "/enumerate", request => RouteHelpers.HandleAsync(request, async () =>
                await _AccountService.EnumerateAsync(request.GetData<SmbAccountQuery>() ?? new SmbAccountQuery(), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(Tag).WithDescription("List SMB accounts with the query in the body (Source, Prefix, MaxResults, Skip, ContinuationToken).")
                .WithRequestBody(AdminOpenApi.Body("SmbAccountQuery", "Query; every field is optional"))
                .WithResponse(200, DataTypeOpenApi.Json("Page", "SmbAccountList")));

            server.Post<SmbAccountRequest>(_Accounts, request => RouteHelpers.HandleAsync(request, async () =>
            {
                SmbAccount account = await _AccountService.CreateAsync(Body<SmbAccountRequest>(request), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 201;
                return account;
            }), openApi => openApi
                .WithTag(Tag).WithDescription("Create an SMB account. " + _AccountText + " Without Password the account cannot sign in until one is set.")
                .WithRequestBody(AdminOpenApi.Body("SmbAccountRequest", "Name (1 to 32 of letters, digits, '.', '_', '-'), Uid, Gid (default 65534), Groups (at most 32), Password (at least Smb.MinAccountPasswordLength characters)", true))
                .WithResponse(201, DataTypeOpenApi.Json("The account", "SmbAccount"))
                .WithResponse(400, DataTypeOpenApi.Error("A field is not valid, or the password is too short (BadRequest; Context.Field names it)"))
                .WithResponse(409, DataTypeOpenApi.Error("The name is taken, ignoring case, or defined in Smb.Accounts (Conflict)")));

            server.Get(_Accounts + "/{name}", request => RouteHelpers.HandleAsync(request, async () =>
                await _AccountService.ReadAsync(Required(request, "name", "Account name"), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(Tag).WithDescription("Read an SMB account.")
                .WithParameter(OpenApiParameterMetadata.Path("name", "Account name, ignoring case"))
                .WithResponse(200, DataTypeOpenApi.Json("The account", "SmbAccount"))
                .WithResponse(404, DataTypeOpenApi.Error("No such account (NotFound)")));

            server.Put<SmbAccountRequest>(_Accounts + "/{name}", request => RouteHelpers.HandleAsync(request, async () =>
                await _AccountService.UpdateAsync(Required(request, "name", "Account name"), Body<SmbAccountRequest>(request), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(Tag).WithDescription("Replace an SMB account's Uid, Gid, and Groups. The password is kept; change it with PUT .../{name}/password.")
                .WithParameter(OpenApiParameterMetadata.Path("name", "Account name, ignoring case"))
                .WithRequestBody(AdminOpenApi.Body("SmbAccountRequest", "Uid, Gid, Groups; Name may repeat the path; Password is refused", true))
                .WithResponse(200, DataTypeOpenApi.Json("The account", "SmbAccount"))
                .WithResponse(400, DataTypeOpenApi.Error("A field is not valid (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("No such account (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("The account is defined in Smb.Accounts (Conflict)")));

            server.Delete(_Accounts + "/{name}", request => RouteHelpers.HandleAsync(request, async () =>
            {
                await _AccountService.DeleteAsync(Required(request, "name", "Account name"), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 204;
                return null!;
            }), openApi => openApi
                .WithTag(Tag).WithDescription("Delete an SMB account. Sessions already signed in keep working until they end; shares that list the account keep the name.")
                .WithParameter(OpenApiParameterMetadata.Path("name", "Account name, ignoring case"))
                .WithResponse(204, OpenApiResponseMetadata.Create("Deleted"))
                .WithResponse(404, DataTypeOpenApi.Error("No such account (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("The account is defined in Smb.Accounts (Conflict)")));

            server.Put<SmbAccountPasswordRequest>(_Accounts + "/{name}/password", request => RouteHelpers.HandleAsync(request, async () =>
                await _AccountService.SetPasswordAsync(Required(request, "name", "Account name"), Body<SmbAccountPasswordRequest>(request), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(Tag).WithDescription("Set an SMB account's password, or generate one with {\"Generate\":true}. A generated password is in the answer once and never again.")
                .WithParameter(OpenApiParameterMetadata.Path("name", "Account name, ignoring case"))
                .WithRequestBody(AdminOpenApi.Body("SmbAccountPasswordRequest", "Password, or Generate: true", true))
                .WithResponse(200, DataTypeOpenApi.Json("When the password was set, and the password when generated", "SmbAccountPasswordResult"))
                .WithResponse(400, DataTypeOpenApi.Error("Neither or both of Password and Generate, or the password is too short (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("No such account (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("The account is defined in Smb.Accounts (Conflict)")));
        }

        private async Task RefreshAsync()
        {
            SmbFrontend? frontend = _Frontend();
            if (frontend != null) await frontend.RefreshAsync().ConfigureAwait(false);
        }

        private static T Body<T>(ApiRequest request) where T : class
        {
            return request.GetData<T>() ?? throw new ArgumentException("A JSON body is required.");
        }

        private static string Required(ApiRequest request, string parameter, string what)
        {
            string? value = request.Parameters[parameter];
            if (String.IsNullOrEmpty(value)) throw new ArgumentException(what + " is required.");
            return Uri.UnescapeDataString(value);
        }

        #endregion
    }
}
