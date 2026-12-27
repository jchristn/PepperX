namespace PepperX.Server.Api.Websockets
{
    using System;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;
    using PepperX.Core.Smb;

    /// <summary>
    /// SMB shares and accounts over WebSockets (archive/FILE_PROTOCOLS_PLAN.md FP8.2, design/files/DX.md "WebSocket operations"):
    /// the envelope's <c>Key</c> is the share ID or account name and <c>Body</c> the REST body; <c>Result</c> is the REST
    /// answer. Stateless apart from its dependencies; safe for concurrent use.
    /// </summary>
    public sealed class WsSmbOperations
    {
        #region Private-Members

        private readonly SmbShareService _Shares;
        private readonly SmbAccountService _Accounts;
        private readonly Func<SmbFrontend?> _Frontend;
        private readonly PepperXSerializer _Serializer;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="shares">Share service.</param>
        /// <param name="accounts">Account service.</param>
        /// <param name="frontend">Returns the SMB listener, or null when SMB is off.</param>
        /// <param name="serializer">Serializer the handler uses.</param>
        /// <exception cref="ArgumentNullException">A dependency is null.</exception>
        public WsSmbOperations(SmbShareService shares, SmbAccountService accounts, Func<SmbFrontend?> frontend, PepperXSerializer serializer)
        {
            _Shares = shares ?? throw new ArgumentNullException(nameof(shares));
            _Accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
            _Frontend = frontend ?? throw new ArgumentNullException(nameof(frontend));
            _Serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether an operation is an SMB share or account operation.
        /// </summary>
        /// <param name="operation">Operation.</param>
        /// <returns>True for SmbShareList to SmbAccountSetPassword.</returns>
        public static bool Handles(WsOperationEnum operation)
        {
            return operation >= WsOperationEnum.SmbShareList && operation <= WsOperationEnum.SmbAccountSetPassword;
        }

        /// <summary>
        /// Run an operation.
        /// </summary>
        /// <param name="request">Request envelope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response envelope.</returns>
        /// <exception cref="ArgumentException">The envelope or body is malformed.</exception>
        public async Task<WsResponseEnvelope> DispatchAsync(WsRequestEnvelope request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            switch (request.Operation)
            {
                case WsOperationEnum.SmbShareList:
                    return Ok(request, await _Shares.EnumerateAsync(Bind<SmbShareQuery>(request.Body) ?? new SmbShareQuery(), token).ConfigureAwait(false));

                case WsOperationEnum.SmbShareCreate:
                {
                    SmbShare share = await _Shares.CreateAsync(Required<SmbShareRequest>(request.Body), token).ConfigureAwait(false);
                    await RefreshAsync(token).ConfigureAwait(false);
                    return Ok(request, share, 201);
                }

                case WsOperationEnum.SmbShareRead:
                    return Ok(request, await _Shares.ReadAsync(Key(request, "the share ID"), token).ConfigureAwait(false));

                case WsOperationEnum.SmbShareUpdate:
                {
                    SmbShare share = await _Shares.UpdateAsync(Key(request, "the share ID"), Required<SmbShareRequest>(request.Body), token).ConfigureAwait(false);
                    await RefreshAsync(token).ConfigureAwait(false);
                    return Ok(request, share);
                }

                case WsOperationEnum.SmbShareDelete:
                    await _Shares.DeleteAsync(Key(request, "the share ID"), token).ConfigureAwait(false);
                    await RefreshAsync(token).ConfigureAwait(false);
                    return Ok(request, new { Deleted = true }, 204);

                case WsOperationEnum.SmbAccountList:
                    return Ok(request, await _Accounts.EnumerateAsync(Bind<SmbAccountQuery>(request.Body) ?? new SmbAccountQuery(), token).ConfigureAwait(false));

                case WsOperationEnum.SmbAccountCreate:
                    return Ok(request, await _Accounts.CreateAsync(Required<SmbAccountRequest>(request.Body), token).ConfigureAwait(false), 201);

                case WsOperationEnum.SmbAccountRead:
                    return Ok(request, await _Accounts.ReadAsync(Key(request, "the account name"), token).ConfigureAwait(false));

                case WsOperationEnum.SmbAccountUpdate:
                    return Ok(request, await _Accounts.UpdateAsync(Key(request, "the account name"), Required<SmbAccountRequest>(request.Body), token).ConfigureAwait(false));

                case WsOperationEnum.SmbAccountDelete:
                    await _Accounts.DeleteAsync(Key(request, "the account name"), token).ConfigureAwait(false);
                    return Ok(request, new { Deleted = true }, 204);

                case WsOperationEnum.SmbAccountSetPassword:
                    return Ok(request, await _Accounts.SetPasswordAsync(Key(request, "the account name"), Required<SmbAccountPasswordRequest>(request.Body), token).ConfigureAwait(false));

                default:
                    throw new ArgumentException("Not an SMB operation.");
            }
        }

        #endregion

        #region Private-Methods

        private static WsResponseEnvelope Ok(WsRequestEnvelope request, object? result, int statusCode = 200)
        {
            return new WsResponseEnvelope { RequestId = request.RequestId, Success = true, StatusCode = statusCode, Result = result };
        }

        private async Task RefreshAsync(CancellationToken token)
        {
            SmbFrontend? frontend = _Frontend();
            if (frontend != null) await frontend.RefreshAsync(token).ConfigureAwait(false);
        }

        private static string Key(WsRequestEnvelope request, string what)
        {
            if (String.IsNullOrEmpty(request.Key)) throw new ArgumentException("Key is required: " + what + ".");
            return request.Key;
        }

        private T Required<T>(object? body) where T : class
        {
            return Bind<T>(body) ?? throw new ArgumentException("Body is required.");
        }

        private T? Bind<T>(object? body) where T : class
        {
            if (body == null) return null;
            string json = _Serializer.SerializeJson(body, false) ?? "null";
            try
            {
                StrictJson.Check(json, typeof(T));
                return _Serializer.DeserializeJson<T>(json);
            }
            catch (JsonException ex)
            {
                throw new ArgumentException("Body is not a valid " + typeof(T).Name + ": " + ex.Message, ex);
            }
        }

        #endregion
    }
}
