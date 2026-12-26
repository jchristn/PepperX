namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Server;
    using PepperX.Core.S3;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.S3;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// Authentication (W4): finds the one scheme a request presents, verifies it, loads the principal and checks that
    /// it, its owner, its tenant, and its account are active, resolves the request's tenant from every hint, and fills
    /// <see cref="RequestContext.Authentication"/>. Also issues, refreshes, and revokes session tokens. Failures never
    /// say which part of the material was wrong. Thread-safe.
    /// </summary>
    public class AuthenticationService
    {
        /// <summary>
        /// Message of the answer to a caller throttled after too many refusals.
        /// </summary>
        public const string ThrottledMessage = "Too many refused requests; try again later.";

        private const string _Unauthorized = "Authentication failed.";
        private const string _UserIdPrefix = "usr_";
        private const string _RateLimited = "rate limited";
        private static readonly TimeSpan _TenantCacheTtl = TimeSpan.FromSeconds(30);
        private readonly DatabaseDriverBase _Database;
        private readonly TokenCodec _Tokens;
        private readonly CredentialService _Credentials;
        private readonly UserService _Users;
        private readonly AdministratorService _Administrators;
        private readonly AuthenticationOptions _Options;
        /// <summary>
        /// How many times <see cref="AuthenticationOptions.RateLimitAttempts"/> failures one email may have from all addresses together
        /// before attempts from addresses that did not sign in with it lately are refused.
        /// </summary>
        public const int EmailLimitFactor = 10;

        private static readonly TimeSpan _KnownAddressLifetime = TimeSpan.FromDays(30);
        private readonly IRateLimiter _Limiter;
        private readonly Func<DateTime> _Clock;
        private const string _Unreadable = "token does not decrypt";
        private const int _FailedTargetsMax = 10000;
        private static readonly TimeSpan _TargetCheck = TimeSpan.FromSeconds(5);
        private readonly AuditService? _Audit;
        private readonly ConcurrentDictionary<string, FailedTarget> _FailedTargets = new ConcurrentDictionary<string, FailedTarget>(StringComparer.Ordinal);
        private readonly AccessKeyCache? _KeyCache;
        private readonly ConcurrentDictionary<string, CachedTenantHost> _HostTenants = new ConcurrentDictionary<string, CachedTenantHost>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, DateTime> _CredentialUseAudited = new ConcurrentDictionary<string, DateTime>(StringComparer.Ordinal);
        private const int _CredentialUseAuditedMax = 100000;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="tokens">Token codec.</param>
        /// <param name="credentials">Credential service.</param>
        /// <param name="users">User service.</param>
        /// <param name="administrators">Administrator service.</param>
        /// <param name="options">Options.</param>
        /// <param name="limiter">Rate limiter, or null for an in-memory one from the options.</param>
        /// <param name="clock">Clock, or null for <see cref="DateTime.UtcNow"/> (tests move time).</param>
        /// <param name="audit">Audit service for authentication events (W6.2), or null.</param>
        /// <param name="keyCache">Cache of authenticated access keys (UT-05), or null to read every key from the database.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public AuthenticationService(
            DatabaseDriverBase database,
            TokenCodec tokens,
            CredentialService credentials,
            UserService users,
            AdministratorService administrators,
            AuthenticationOptions options,
            IRateLimiter? limiter = null,
            Func<DateTime>? clock = null,
            AuditService? audit = null,
            AccessKeyCache? keyCache = null)
        {
            _Audit = audit;
            _KeyCache = keyCache;
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
            _Credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
            _Users = users ?? throw new ArgumentNullException(nameof(users));
            _Administrators = administrators ?? throw new ArgumentNullException(nameof(administrators));
            _Options = options ?? throw new ArgumentNullException(nameof(options));
            _Clock = clock ?? (() => DateTime.UtcNow);
            _Limiter = limiter ?? new InMemoryRateLimiter(options.RateLimitAttempts, TimeSpan.FromSeconds(options.RateLimitWindowSeconds), _Clock);
        }

        /// <summary>
        /// The cache of authenticated access keys (UT-05), or null when it is off.
        /// </summary>
        public AccessKeyCache? KeyCache
        {
            get
            {
                return _KeyCache;
            }
        }

        /// <summary>
        /// Authenticate a request and resolve its tenant. An anonymous request continues with
        /// <see cref="AuthenticationResultEnum.None"/>; routes that need a principal refuse it.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="context">Context to fill.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The outcome. Never null.</returns>
        public Task<AuthenticationOutcome> AuthenticateAsync(AuthenticationRequest request, RequestContext context, CancellationToken token = default)
        {
            return AuthenticateAsync(request, context, true, token);
        }

        /// <summary>
        /// Authenticate the credentials of an open connection again, as
        /// <see cref="AuthenticateAsync(AuthenticationRequest, RequestContext, CancellationToken)"/> does, but without the
        /// limit on failed attempts and the throttle of callers refused too often: a recheck is not a request of the caller, so
        /// the failures of others must not close the connection.
        /// </summary>
        /// <param name="request">Request the connection was authenticated with.</param>
        /// <param name="context">Context to fill.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The outcome. Never null.</returns>
        public Task<AuthenticationOutcome> RecheckAsync(AuthenticationRequest request, RequestContext context, CancellationToken token = default)
        {
            return AuthenticateAsync(request, context, false, token);
        }

        private async Task<AuthenticationOutcome> AuthenticateAsync(AuthenticationRequest request, RequestContext context, bool throttle, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(context);
            AuthenticationOutcome outcome = await AuthenticateCoreAsync(request, context, throttle, token).ConfigureAwait(false);
            AuthenticationContext auth = context.Authentication;
            if (auth.Scheme != null || outcome.Result != AuthenticationResultEnum.None) WardenTelemetry.RecordAuthentication(auth.Scheme, outcome.Result);
            if (!outcome.Continue)
            {
                AuditEventTypeEnum kind = outcome.StatusCode == 429 ? AuditEventTypeEnum.RateLimited
                    : outcome.Result == AuthenticationResultEnum.Conflict ? AuditEventTypeEnum.TenantConflict
                    : auth.SessionExpired ? AuditEventTypeEnum.SessionExpired
                    : AuditEventTypeEnum.AuthFailure;
                await FindTargetAsync(auth, request, token).ConfigureAwait(false);
                AuthenticationOutcome? throttled = throttle ? Throttle(context, request, false) : null;
                if (throttled != null) return throttled;
                Audit(kind, context, FailureDescription(auth), outcome.StatusCode);
            }
            else
            {
                AuthenticationOutcome? throttled = throttle ? Throttle(context, request, false) : null;
                if (throttled != null) return throttled;
                if (auth.Scheme == AuthSchemeEnum.AdminApiKey) Audit(AuditEventTypeEnum.AdminApiKeyUsed, context, null, null);
                else AuditCredentialUse(context);
            }

            return outcome;
        }

        // Guesses at one email from many addresses have a limit of their own. It is wider than that of one address, and an address
        // that the person signed in from lately is exempt, or anyone could shut a person out with wrong passwords. Null when the
        // attempt may go on.
        private async Task<TimeSpan?> CheckEmailAsync(string emailKey, AuthenticationRequest request, string email, CancellationToken token)
        {
            if (String.IsNullOrEmpty(request.SourceIp)) return await _Limiter.CheckAsync(emailKey, 1, token).ConfigureAwait(false);
            TimeSpan? retry = await _Limiter.CheckAsync(emailKey, EmailLimitFactor, token).ConfigureAwait(false);
            if (retry == null) return null;
            TenantHints hints = await CollectHintsAsync(request, null, token).ConfigureAwait(false);
            if (hints.Conflict) return retry;
            return await _Limiter.IsRememberedAsync(KnownKey(hints.TenantId, email, request.SourceIp), token).ConfigureAwait(false) ? null : retry;
        }

        // With the tenant: a sign-in to the same email in another tenant, which anyone with a tenant can create, proves nothing.
        private static string KnownKey(string? tenantId, string email, string sourceIp)
        {
            return "known:" + (tenantId ?? "admin") + ":" + AddressGroup.Of(sourceIp) + ":" + email.ToLowerInvariant();
        }

        // Failures count per address. An access key is no secret (every presigned URL shows it), so failures from elsewhere must
        // not shut it out; its generated secret cannot be guessed. Without an address the key is all there is to count by.
        private static void AddLimitKeys(List<string> limitKeys, string? sourceIp, string? accessKey)
        {
            if (!String.IsNullOrEmpty(sourceIp)) limitKeys.Add("ip:" + AddressGroup.Of(sourceIp));
            else if (accessKey != null) limitKeys.Add("key:" + accessKey);
        }

        private async Task<AuthenticationOutcome> AuthenticateCoreAsync(AuthenticationRequest request, RequestContext context, bool limit, CancellationToken token)
        {
            context.SourceIp ??= request.SourceIp;
            context.UserAgent ??= request.UserAgent;
            AuthenticationContext auth = context.Authentication;

            PresentedCredentials presented = SchemeDetector.Detect(request);
            if (presented.AccessKey != null) auth.AttemptedIdentity = Attempted("access key", presented.AccessKey);
            else if (presented.Email != null) auth.AttemptedIdentity = Attempted("email", presented.Email);
            if (presented.Error != null) return Fail(auth, 400, AuthenticationResultEnum.Invalid, presented.Error, presented.Error);
            auth.Scheme = presented.Scheme;

            if (presented.Scheme == null)
            {
                TenantHints anonymous = await CollectHintsAsync(request, null, token).ConfigureAwait(false);
                if (anonymous.Conflict) return Fail(auth, 400, AuthenticationResultEnum.Conflict, "The request names more than one tenant.", "tenant hints conflict");
                context.TenantId = anonymous.TenantId;
                return new AuthenticationOutcome { Result = AuthenticationResultEnum.None };
            }

            if (presented.CarriesSecret && !request.IsTls && !_Options.AllowSecretsWithoutTls)
            {
                return Fail(auth, 400, AuthenticationResultEnum.Invalid, "Passwords and secret keys are accepted only over TLS.", "secret over plaintext");
            }

            List<string> limitKeys = new List<string>();
            if (limit && (presented.Scheme == AuthSchemeEnum.PasswordHeaders || presented.Scheme == AuthSchemeEnum.AccessKeySecret || presented.Scheme == AuthSchemeEnum.AccessKeySignature || presented.Scheme == AuthSchemeEnum.AdminApiKey))
            {
                AddLimitKeys(limitKeys, request.SourceIp, presented.AccessKey);
                // The checks are independent round trips to the shared state store, so they run together.
                List<Task<TimeSpan?>> checks = new List<Task<TimeSpan?>>();
                foreach (string key in limitKeys) checks.Add(_Limiter.CheckAsync(key, token));
                await Task.WhenAll(checks).ConfigureAwait(false);
                foreach (Task<TimeSpan?> check in checks)
                {
                    TimeSpan? retry = await check.ConfigureAwait(false);
                    if (retry != null)
                    {
                        return Limited(auth, retry.Value);
                    }
                }

                if (presented.Email != null)
                {
                    string emailKey = "email:" + presented.Email.ToLowerInvariant();
                    TimeSpan? retry = await CheckEmailAsync(emailKey, request, presented.Email, token).ConfigureAwait(false);
                    if (retry != null) return Limited(auth, retry.Value);
                    limitKeys.Add(emailKey);
                }
            }

            AuthenticationOutcome outcome;
            switch (presented.Scheme.Value)
            {
                case AuthSchemeEnum.BearerToken:
                case AuthSchemeEnum.XToken:
                    outcome = await TokenAsync(presented.Token!, auth, token).ConfigureAwait(false);
                    if (auth.FailureReason == _Unreadable) outcome = await LimitTokenAsync(outcome, request.SourceIp, auth, token).ConfigureAwait(false);
                    break;
                case AuthSchemeEnum.PasswordHeaders:
                    outcome = await PasswordAsync(request, presented, auth, token).ConfigureAwait(false);
                    break;
                case AuthSchemeEnum.AccessKeySecret:
                    outcome = await AccessKeySecretAsync(request, presented, auth, token).ConfigureAwait(false);
                    break;
                case AuthSchemeEnum.AccessKeySignature:
                    outcome = await SignatureAsync(request, presented, auth, token).ConfigureAwait(false);
                    break;
                case AuthSchemeEnum.AdminApiKey:
                    outcome = ApiKey(presented.ApiKey!, auth);
                    break;
                default:
                    outcome = Fail(auth, 400, AuthenticationResultEnum.Invalid, "Unsupported authentication scheme.", "unsupported scheme");
                    break;
            }

            if (!outcome.Continue)
            {
                if (outcome.StatusCode == 401)
                {
                    foreach (string key in limitKeys) await _Limiter.RecordFailureAsync(key, token).ConfigureAwait(false);
                }

                return outcome;
            }

            if (limit && presented.Scheme == AuthSchemeEnum.PasswordHeaders && !String.IsNullOrEmpty(request.SourceIp))
            {
                await _Limiter.RememberAsync(KnownKey(auth.Tenant?.Id, presented.Email!, request.SourceIp), _KnownAddressLifetime, token).ConfigureAwait(false);
            }

            TenantHints hints = await CollectHintsAsync(request, auth.Tenant?.Id, token).ConfigureAwait(false);
            if (hints.Conflict) return Fail(auth, 400, AuthenticationResultEnum.Conflict, "The request names a tenant other than the caller's.", "tenant hints conflict");
            if (auth.PrincipalType == PrincipalTypeEnum.Administrator && hints.TenantId != null)
            {
                Tenant? bound = await _Database.Tenants.ReadAsync(hints.TenantId, token).ConfigureAwait(false);
                if (bound == null) return Fail(auth, 404, AuthenticationResultEnum.NotFound, "Tenant not found.", "unknown tenant");
                auth.Tenant = bound;
            }

            context.TenantId = hints.TenantId;
            auth.Result = AuthenticationResultEnum.Success;
            return new AuthenticationOutcome { Result = AuthenticationResultEnum.Success };
        }

        /// <summary>
        /// Authenticate an S3 request signed with AWS Signature Version 4 (W9.1, W9.2): the <c>Authorization</c> header or
        /// a presigned URL. The credential is found by access key (globally unique, so the tenant comes from the
        /// credential), its secret is decrypted, and the signature is recomputed and compared in constant time. The
        /// credential scope must name an accepted region and service and the signing date; the signing time must be
        /// within <see cref="S3Options.ClockSkewSeconds"/> (header form) or inside the presigned URL's validity. Streaming
        /// uploads are covered by the seed signature only (Q11). An anonymous request continues with
        /// <see cref="AuthenticationResultEnum.None"/>; the S3 surface refuses it. Failures carry an S3 error code in
        /// <see cref="AuthenticationOutcome.ErrorCode"/>, never say which part of the material was wrong, and are audited.
        /// </summary>
        /// <param name="signed">The request as signed (method, raw path and query, headers).</param>
        /// <param name="request">The request for hints, rate limits, and audit (host, source address).</param>
        /// <param name="options">S3 options.</param>
        /// <param name="context">Context to fill.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The outcome. Never null.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public async Task<AuthenticationOutcome> AuthenticateS3Async(SigV4Request signed, AuthenticationRequest request, S3Options options, RequestContext context, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(signed);
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(context);
            AuthenticationOutcome outcome = await AuthenticateS3CoreAsync(signed, request, options, context, token).ConfigureAwait(false);
            AuthenticationContext auth = context.Authentication;
            if (auth.Scheme != null || outcome.Result != AuthenticationResultEnum.None) WardenTelemetry.RecordAuthentication(auth.Scheme, outcome.Result);
            if (!outcome.Continue)
            {
                AuditEventTypeEnum kind = outcome.ErrorCode == S3ErrorCodes.SlowDown ? AuditEventTypeEnum.RateLimited : outcome.Result == AuthenticationResultEnum.Conflict ? AuditEventTypeEnum.TenantConflict : AuditEventTypeEnum.AuthFailure;
                await FindTargetAsync(auth, request, token).ConfigureAwait(false);
                AuthenticationOutcome? throttled = Throttle(context, request, true);
                if (throttled != null) return throttled;
                Audit(kind, context, FailureDescription(auth), outcome.StatusCode);
            }
            else
            {
                AuthenticationOutcome? throttled = Throttle(context, request, true);
                if (throttled != null) return throttled;
                AuditCredentialUse(context);
            }

            return outcome;
        }

        /// <summary>
        /// Authenticate a browser-based POST upload (S20, Amazon S3 <c>PostObject</c>) from its form fields: a Signature
        /// Version 4 signature over the base64 <c>policy</c> (<c>x-amz-algorithm</c>, <c>x-amz-credential</c>,
        /// <c>x-amz-date</c>, <c>x-amz-signature</c>). The credential is found by access key as for a header signature
        /// (the tenant comes from it), and the scope must name an accepted region and service and the date of
        /// <c>x-amz-date</c>. The signing time is not held to <see cref="S3Options.ClockSkewSeconds"/>: a form is used until
        /// its policy expires, which the caller checks. A form without signature fields continues with
        /// <see cref="AuthenticationResultEnum.None"/>; Signature Version 2 forms are refused, as SigV2 is everywhere in
        /// Warden (D7). Failures are audited and rate limited like any S3 signature failure.
        /// </summary>
        /// <param name="fields">The form fields before the file part.</param>
        /// <param name="request">The request for hints, rate limits, and audit (host, source address).</param>
        /// <param name="options">S3 options.</param>
        /// <param name="context">Context to fill.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The outcome. Never null.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public async Task<AuthenticationOutcome> AuthenticateS3PostAsync(System.Collections.Specialized.NameValueCollection fields, AuthenticationRequest request, S3Options options, RequestContext context, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(fields);
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(context);
            AuthenticationOutcome outcome = await AuthenticateS3PostCoreAsync(fields, request, options, context, token).ConfigureAwait(false);
            AuthenticationContext auth = context.Authentication;
            if (auth.Scheme != null || outcome.Result != AuthenticationResultEnum.None) WardenTelemetry.RecordAuthentication(auth.Scheme, outcome.Result);
            if (!outcome.Continue)
            {
                AuditEventTypeEnum kind = outcome.ErrorCode == S3ErrorCodes.SlowDown ? AuditEventTypeEnum.RateLimited : outcome.Result == AuthenticationResultEnum.Conflict ? AuditEventTypeEnum.TenantConflict : AuditEventTypeEnum.AuthFailure;
                await FindTargetAsync(auth, request, token).ConfigureAwait(false);
                AuthenticationOutcome? throttled = Throttle(context, request, true);
                if (throttled != null) return throttled;
                Audit(kind, context, FailureDescription(auth), outcome.StatusCode);
            }
            else
            {
                AuthenticationOutcome? throttled = Throttle(context, request, true);
                if (throttled != null) return throttled;
                AuditCredentialUse(context);
            }

            return outcome;
        }

        private async Task<AuthenticationOutcome> AuthenticateS3PostCoreAsync(System.Collections.Specialized.NameValueCollection fields, AuthenticationRequest request, S3Options options, RequestContext context, CancellationToken token)
        {
            context.SourceIp ??= request.SourceIp;
            context.UserAgent ??= request.UserAgent;
            AuthenticationContext auth = context.Authentication;

            string? algorithm = fields["x-amz-algorithm"];
            string? credential = fields["x-amz-credential"];
            string? signature = fields["x-amz-signature"];
            bool v2 = !String.IsNullOrEmpty(fields["AWSAccessKeyId"]) || !String.IsNullOrEmpty(fields["signature"]);
            bool v4 = !String.IsNullOrEmpty(algorithm) || !String.IsNullOrEmpty(credential) || !String.IsNullOrEmpty(signature);
            if (!v2 && !v4) return new AuthenticationOutcome { Result = AuthenticationResultEnum.None };
            auth.Scheme = AuthSchemeEnum.AccessKeySignature;
            auth.IsDelegated = true;
            if (!v4) return S3Fail(auth, 400, AuthenticationResultEnum.Invalid, S3ErrorCodes.InvalidRequest, "Signature Version 2 is not supported; sign POST policies with AWS4-HMAC-SHA256.", "post sigv2");

            // Amazon S3's answers for a malformed credential and another service (S01.4 probes POST-2, POST-4), shared with
            // the node.
            S3PostException? credentialRefusal = S3PostForm.CredentialRefusal(credential, options.Service);
            if (credentialRefusal != null)
            {
                return S3Fail(auth, credentialRefusal.StatusCode, AuthenticationResultEnum.Invalid, credentialRefusal.Code, credentialRefusal.Message, "post sigv4 credential");
            }

            string[] scope = (credential ?? String.Empty).Split('/');
            if (!String.Equals(algorithm, S3PostForm.Algorithm, StringComparison.Ordinal) || scope.Length != 5 || String.IsNullOrEmpty(scope[0]) || String.IsNullOrEmpty(signature))
            {
                return S3Fail(auth, 400, AuthenticationResultEnum.Invalid, S3ErrorCodes.InvalidArgument, "A signed POST upload needs x-amz-algorithm AWS4-HMAC-SHA256, an x-amz-credential of the form access-key/date/region/service/aws4_request, and x-amz-signature.", "post sigv4 malformed");
            }

            string accessKey = scope[0];
            auth.AttemptedIdentity = Attempted("access key", accessKey);
            List<string> limitKeys = new List<string>();
            AddLimitKeys(limitKeys, request.SourceIp, accessKey);
            foreach (string key in limitKeys)
            {
                TimeSpan? retry = await _Limiter.CheckAsync(key, token).ConfigureAwait(false);
                if (retry != null)
                {
                    AuthenticationOutcome limited = S3Fail(auth, 503, AuthenticationResultEnum.Invalid, S3ErrorCodes.SlowDown, "Too many failed attempts; reduce your request rate.", "rate limited");
                    limited.RetryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retry.Value.TotalSeconds));
                    return limited;
                }
            }

            if (!options.Regions.Contains(scope[2]))
            {
                return S3Fail(auth, 400, AuthenticationResultEnum.Invalid, S3ErrorCodes.InvalidArgument, "The x-amz-credential is malformed; the region '" + scope[2] + "' is wrong; expecting '" + options.Regions[0] + "'.", "post sigv4 region");
            }

            if (!String.Equals(scope[3], options.Service, StringComparison.Ordinal) || !String.Equals(scope[4], SigV4.Terminator, StringComparison.Ordinal))
            {
                return S3Fail(auth, 400, AuthenticationResultEnum.Invalid, S3ErrorCodes.InvalidArgument, "The x-amz-credential is malformed; the credential scope must end with '" + options.Service + "/" + SigV4.Terminator + "'.", "post sigv4 service");
            }

            // x-amz-date must be present and well formed, but Amazon S3 accepts one on another day than the credential
            // scope (S01.4 probe POST-3), so the dates are not compared.
            DateTime signedUtc;
            if (!SigV4.TryParseAmzDate(fields["x-amz-date"], out signedUtc))
            {
                return S3Fail(auth, 400, AuthenticationResultEnum.Invalid, S3ErrorCodes.InvalidArgument, "x-amz-date must be in the ISO8601 Long Format \"yyyyMMdd'T'HHmmss'Z'\".", "post sigv4 date");
            }

            string? policy = fields["policy"];
            if (String.IsNullOrEmpty(policy))
            {
                return S3Fail(auth, 403, AuthenticationResultEnum.Invalid, S3ErrorCodes.AccessDenied, "A signed POST upload must carry a policy.", "post without policy");
            }

            AuthenticationOutcome verified = await VerifyKeySignatureAsync(accessKey, signature!, secret => S3PostForm.SignV4(policy, secret, scope[1], scope[2], scope[3]), auth, token).ConfigureAwait(false);
            if (!verified.Continue)
            {
                if (verified.ErrorCode == S3ErrorCodes.AccessDenied)
                {
                    foreach (string key in limitKeys) await _Limiter.RecordFailureAsync(key, token).ConfigureAwait(false);
                }

                return verified;
            }

            TenantHints hints = await CollectHintsAsync(request, auth.Tenant?.Id, token).ConfigureAwait(false);
            if (hints.Conflict) return S3Fail(auth, 400, AuthenticationResultEnum.Conflict, S3ErrorCodes.InvalidRequest, "The request names a tenant other than the caller's.", "tenant hints conflict");
            context.TenantId = hints.TenantId;
            auth.Result = AuthenticationResultEnum.Success;
            return new AuthenticationOutcome { Result = AuthenticationResultEnum.Success };
        }

        private async Task<AuthenticationOutcome> AuthenticateS3CoreAsync(SigV4Request signed, AuthenticationRequest request, S3Options options, RequestContext context, CancellationToken token)
        {
            context.SourceIp ??= request.SourceIp;
            context.UserAgent ??= request.UserAgent;
            AuthenticationContext auth = context.Authentication;

            SigV4ParseResult parsed = SigV4.Parse(signed);
            if (!parsed.Presented) return new AuthenticationOutcome { Result = AuthenticationResultEnum.None };
            auth.Scheme = AuthSchemeEnum.AccessKeySignature;
            if (!parsed.IsValid) return S3Fail(auth, parsed.StatusCode, AuthenticationResultEnum.Invalid, parsed.ErrorCode!, parsed.Message!, "sigv4 malformed: " + parsed.ErrorCode);
            SigV4Signature sig = parsed.Signature!;
            auth.IsDelegated = sig.IsPresigned;
            auth.AttemptedIdentity = Attempted("access key", sig.AccessKey);
            string malformed = sig.IsPresigned ? S3ErrorCodes.AuthorizationQueryParametersError : S3ErrorCodes.AuthorizationHeaderMalformed;

            List<string> limitKeys = new List<string>();
            AddLimitKeys(limitKeys, request.SourceIp, sig.AccessKey);
            foreach (string key in limitKeys)
            {
                TimeSpan? retry = await _Limiter.CheckAsync(key, token).ConfigureAwait(false);
                if (retry != null)
                {
                    AuthenticationOutcome limited = S3Fail(auth, 503, AuthenticationResultEnum.Invalid, S3ErrorCodes.SlowDown, "Too many failed attempts; reduce your request rate.", "rate limited");
                    limited.RetryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retry.Value.TotalSeconds));
                    return limited;
                }
            }

            if (!options.Regions.Contains(sig.Region))
            {
                return S3Fail(auth, 400, AuthenticationResultEnum.Invalid, malformed, "The authorization header is malformed; the region '" + sig.Region + "' is wrong; expecting '" + options.Regions[0] + "'.", "sigv4 region");
            }

            if (sig.IsPresigned)
            {
                // Amazon S3's messages for a presigned URL's scope (S01.4 probes PRE-1, PRE-2), shared with the node.
                string? scopeMessage = SigV4Presign.ScopeMessage(sig, options.Service);
                if (scopeMessage != null) return S3Fail(auth, 400, AuthenticationResultEnum.Invalid, malformed, scopeMessage, "sigv4 presign scope");
            }

            if (!String.Equals(sig.Service, options.Service, StringComparison.Ordinal) || !String.Equals(sig.Terminator, SigV4.Terminator, StringComparison.Ordinal))
            {
                return S3Fail(auth, 400, AuthenticationResultEnum.Invalid, malformed, "The authorization header is malformed; the credential scope must end with '" + options.Service + "/" + SigV4.Terminator + "'.", "sigv4 service");
            }

            if (!String.Equals(sig.ScopeDate, sig.SignedUtc.ToString("yyyyMMdd", CultureInfo.InvariantCulture), StringComparison.Ordinal))
            {
                return S3Fail(auth, 400, AuthenticationResultEnum.Invalid, malformed, "Invalid credential date. Date is not the same as X-Amz-Date.", "sigv4 scope date");
            }

            DateTime now = _Clock();
            if (sig.IsPresigned)
            {
                int expires = sig.ExpiresSeconds ?? 0;
                if (expires > options.MaxPresignedExpirySeconds)
                {
                    return S3Fail(auth, 400, AuthenticationResultEnum.Invalid, malformed, "X-Amz-Expires must be at most " + options.MaxPresignedExpirySeconds.ToString(CultureInfo.InvariantCulture) + " seconds.", "sigv4 presign lifetime");
                }

                if ((sig.SignedUtc - now).TotalSeconds > options.ClockSkewSeconds) return S3Fail(auth, 403, AuthenticationResultEnum.Invalid, S3ErrorCodes.AccessDenied, "Request is not valid yet.", "sigv4 presign not yet valid");
                if (SigV4Presign.IsExpired(sig, now)) return S3Fail(auth, 403, AuthenticationResultEnum.Invalid, S3ErrorCodes.AccessDenied, SigV4Presign.ExpiredMessage, "sigv4 presign expired");
            }
            else if (Math.Abs((now - sig.SignedUtc).TotalSeconds) > options.ClockSkewSeconds)
            {
                return S3Fail(auth, 403, AuthenticationResultEnum.Invalid, S3ErrorCodes.RequestTimeTooSkewed, "The difference between the request time and the current time is too large.", "clock skew");
            }

            if (request.BodySha256 != null && SigV4.IsHexSha256(sig.PayloadHash) && !String.Equals(sig.PayloadHash.ToLowerInvariant(), request.BodySha256, StringComparison.Ordinal))
            {
                return S3Fail(auth, 400, AuthenticationResultEnum.Invalid, S3ErrorCodes.XAmzContentSHA256Mismatch, "The provided 'x-amz-content-sha256' header does not match what was computed.", "body hash mismatch");
            }

            // The secret the signature verified with is kept only long enough to derive the chunk verifier's signing key.
            string? verifiedSecret = null;
            AuthenticationOutcome verified = await VerifyKeySignatureAsync(sig.AccessKey, sig.Signature, secret =>
            {
                verifiedSecret = secret;
                return SigV4.Compute(signed, sig, secret);
            }, auth, token).ConfigureAwait(false);
            if (!verified.Continue)
            {
                if (verified.ErrorCode == S3ErrorCodes.AccessDenied)
                {
                    foreach (string key in limitKeys) await _Limiter.RecordFailureAsync(key, token).ConfigureAwait(false);
                }

                return verified;
            }

            TenantHints hints = await CollectHintsAsync(request, auth.Tenant?.Id, token).ConfigureAwait(false);
            if (hints.Conflict) return S3Fail(auth, 400, AuthenticationResultEnum.Conflict, S3ErrorCodes.InvalidRequest, "The request names a tenant other than the caller's.", "tenant hints conflict");
            context.TenantId = hints.TenantId;
            auth.Result = AuthenticationResultEnum.Success;

            // S19.3: a signed streaming upload's chunks chain from the seed signature just verified; the verifier keeps
            // the derived signing key, not the secret. Null for any other payload mode and for a presigned request.
            SigV4ChunkVerifier? chunks = null;
            if (options.VerifyChunkSignatures && verifiedSecret != null) chunks = SigV4ChunkVerifier.ForRequest(sig, verifiedSecret);
            return new AuthenticationOutcome { Result = AuthenticationResultEnum.Success, ChunkVerifier = chunks };
        }

        /// <summary>
        /// Find a credential by access key, decrypt its secret, and compare the signature it computes (with
        /// <paramref name="compute"/>) with the one presented, in constant time; then resolve its principal.
        /// </summary>
        private async Task<AuthenticationOutcome> VerifyKeySignatureAsync(string accessKey, string presented, Func<string, string> compute, AuthenticationContext auth, CancellationToken token)
        {
            CachedAccessKey? cached = _KeyCache?.Get(accessKey);
            Credential? credential = cached != null ? cached.Credential : await _Database.Credentials.ReadByAccessKeyAsync(accessKey, token).ConfigureAwait(false);
            if (credential == null)
            {
                SigV4.Matches(compute(DecoySecret), presented);
                return S3Fail(auth, 403, AuthenticationResultEnum.NotFound, S3ErrorCodes.AccessDenied, _Unauthorized, "unknown access key");
            }

            auth.Failed = new FailedTarget { TenantId = credential.TenantId, CredentialId = credential.Id, UserId = credential.UserId };

            if (credential.AuthMode != AuthModeEnum.SignedRequest && credential.AuthMode != AuthModeEnum.Hybrid)
            {
                return S3Fail(auth, 403, AuthenticationResultEnum.Invalid, S3ErrorCodes.AccessDenied, _Unauthorized, "credential mode does not allow signatures");
            }

            string? secret = _Credentials.RevealSecret(credential);
            if (secret == null) return S3Fail(auth, 403, AuthenticationResultEnum.Invalid, S3ErrorCodes.AccessDenied, _Unauthorized, "secret does not decrypt");
            if (!SigV4.Matches(compute(secret), presented)) return S3Fail(auth, 403, AuthenticationResultEnum.Invalid, S3ErrorCodes.AccessDenied, _Unauthorized, "signature mismatch");

            AuthenticationOutcome principal = await KeyPrincipalAsync(cached, credential, auth, token).ConfigureAwait(false);
            if (!principal.Continue)
            {
                principal.StatusCode = 403;
                principal.ErrorCode = S3ErrorCodes.AccessDenied;
            }

            return principal;
        }

        /// <summary>
        /// Authenticate a file-protocol client by the TLS client certificate it presented (FP9.2, F7): the certificate's
        /// SHA-256 thumbprint must be registered, active, and inside its validity on an active credential whose owner, tenant,
        /// and account are active. Fills <see cref="RequestContext.Authentication"/> with the credential as the principal and
        /// sets <see cref="RequestContext.TenantId"/>. A failure is audited (<c>AuthFailure</c>) and never says which check
        /// failed; a success is audited as a credential use at most once per interval.
        /// </summary>
        /// <param name="thumbprint">SHA-256 thumbprint of the presented certificate, lower-case hex.</param>
        /// <param name="context">Context to fill; its protocol, method, and source address describe the request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The outcome. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public async Task<AuthenticationOutcome> AuthenticateClientCertificateAsync(string? thumbprint, RequestContext context, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(context);
            AuthenticationContext auth = context.Authentication;
            auth.Scheme = AuthSchemeEnum.ClientCertificate;
            auth.AttemptedIdentity = Attempted("certificate", thumbprint);
            AuthenticationOutcome outcome = await ClientCertificatePrincipalAsync(thumbprint, auth, token).ConfigureAwait(false);
            return Finish(context, outcome);
        }

        /// <summary>
        /// Authenticate a file-protocol client by the Kerberos principal of a verified RPCSEC_GSS context (FP9.2a, F7): the
        /// realm resolution must name an active user of an active tenant and account. Fills
        /// <see cref="RequestContext.Authentication"/> with the user as the principal and sets
        /// <see cref="RequestContext.TenantId"/>. Failures, including a refused resolution, are audited (<c>AuthFailure</c>).
        /// </summary>
        /// <param name="principal">The client principal as presented, <c>name@REALM</c>, for the audit record.</param>
        /// <param name="resolution">What the tenant's realm registration made of the principal.</param>
        /// <param name="context">Context to fill.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The outcome. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="resolution"/> or <paramref name="context"/> is null.</exception>
        public async Task<AuthenticationOutcome> AuthenticateKerberosAsync(string? principal, KerberosResolution resolution, RequestContext context, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(resolution);
            ArgumentNullException.ThrowIfNull(context);
            AuthenticationContext auth = context.Authentication;
            auth.Scheme = AuthSchemeEnum.Kerberos;
            auth.AttemptedIdentity = Attempted("principal", principal);
            AuthenticationOutcome outcome = await KerberosPrincipalAsync(resolution, auth, token).ConfigureAwait(false);
            return Finish(context, outcome);
        }

        /// <summary>
        /// Look up who an SMB client says it is (FP10.2): a user name that starts with <c>usr_</c> is a user signing in with its
        /// SMB password, and any other name is an access key signing in with its secret. The credential must allow signed
        /// requests, as NTLMv2 proves the secret without sending it. Nothing is audited or marked as used until the client's
        /// proof is checked: call <see cref="CompleteSmb"/> or <see cref="FailSmbAsync"/> then.
        /// </summary>
        /// <param name="userName">User name from the client.</param>
        /// <param name="context">Context to fill; its protocol, method, and source address describe the request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The sign-in. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public async Task<SmbSignIn> BeginNtlmAsync(string? userName, RequestContext context, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(context);
            string name = userName ?? String.Empty;
            SmbSignIn signIn = new SmbSignIn(context);
            signIn.UserName = name;
            signIn.Method = name.StartsWith(_UserIdPrefix, StringComparison.Ordinal) ? SmbAuthMethodEnum.Password : SmbAuthMethodEnum.AccessKey;
            AuthenticationContext auth = context.Authentication;
            auth.Scheme = signIn.Method == SmbAuthMethodEnum.Password ? AuthSchemeEnum.NtlmSmbPassword : AuthSchemeEnum.NtlmAccessKey;
            auth.AttemptedIdentity = Attempted(signIn.Method == SmbAuthMethodEnum.Password ? "user" : "access key", name);
            if (await SmbLimitedAsync(signIn, token).ConfigureAwait(false)) return signIn;
            AuthenticationOutcome outcome = await NtlmPrincipalAsync(signIn, auth, token).ConfigureAwait(false);
            if (!outcome.Continue)
            {
                signIn.NtHash = null;
                signIn.Refusal = auth.FailureReason ?? "refused";
            }
            else
            {
                // The names and scopes are the tenant's, but nobody has proved to be the principal yet.
                context.TenantId = auth.Tenant?.Id;
            }

            return signIn;
        }

        /// <summary>
        /// Whether sign-ins from the client's address are refused for now, because too many failed.
        /// </summary>
        /// <param name="signIn">Sign-in.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when they are; <see cref="SmbSignIn.Refusal"/> then says so.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="signIn"/> is null.</exception>
        public async Task<bool> SmbLimitedAsync(SmbSignIn signIn, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(signIn);
            foreach (string key in SmbLimitKeys(signIn))
            {
                if (await _Limiter.CheckAsync(key, token).ConfigureAwait(false) == null) continue;
                signIn.Refusal = _RateLimited;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Start an SMB sign-in by Kerberos (FP10.2b), after the server verified the client's ticket. Nothing is recorded yet: the caller
        /// checks the tenant's policy and then calls <see cref="CompleteSmb"/> or <see cref="FailSmbAsync"/>.
        /// </summary>
        /// <param name="principal">The client principal, <c>name@REALM</c>.</param>
        /// <param name="serviceRealm">Realm of the ticket.</param>
        /// <param name="resolution">What the realm registration made of the principal.</param>
        /// <param name="context">Request context to fill; <see cref="RequestContext.TenantId"/> is set when the principal is a user.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The sign-in. Never null.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public async Task<SmbSignIn> BeginKerberosAsync(string principal, string serviceRealm, KerberosResolution resolution, RequestContext context, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(principal);
            ArgumentNullException.ThrowIfNull(serviceRealm);
            ArgumentNullException.ThrowIfNull(resolution);
            ArgumentNullException.ThrowIfNull(context);
            SmbSignIn signIn = new SmbSignIn(context) { Method = SmbAuthMethodEnum.Kerberos, UserName = principal, ServiceRealm = serviceRealm };
            AuthenticationContext auth = context.Authentication;
            auth.Scheme = AuthSchemeEnum.Kerberos;
            auth.AttemptedIdentity = Attempted("principal", principal);
            if (await SmbLimitedAsync(signIn, token).ConfigureAwait(false)) return signIn;
            AuthenticationOutcome outcome = await KerberosPrincipalAsync(resolution, auth, token).ConfigureAwait(false);
            if (outcome.Continue) context.TenantId = auth.Tenant?.Id;
            else signIn.Refusal = auth.FailureReason ?? "refused";
            return signIn;
        }

        /// <summary>
        /// Whether the user of a completed Kerberos sign-in may still act: the principal still maps to the same user, and the user, the
        /// tenant, and the account are active.
        /// </summary>
        /// <param name="signIn">Completed sign-in.</param>
        /// <param name="resolution">What the realm registration makes of the principal now.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The principal as it is now, or null when it may not act any more.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="signIn"/> or <paramref name="resolution"/> is null.</exception>
        public async Task<AuthenticationContext?> RecheckKerberosAsync(SmbSignIn signIn, KerberosResolution resolution, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(signIn);
            ArgumentNullException.ThrowIfNull(resolution);
            if (!resolution.Mapped || !String.Equals(resolution.User!.Id, signIn.Context.Authentication.User?.Id, StringComparison.Ordinal)) return null;
            AuthenticationContext auth = new RequestContext().Authentication;
            auth.Scheme = AuthSchemeEnum.Kerberos;
            AuthenticationOutcome outcome = await KerberosPrincipalAsync(resolution, auth, token).ConfigureAwait(false);
            if (!outcome.Continue) return null;
            auth.Result = AuthenticationResultEnum.Success;
            return auth;
        }

        /// <summary>
        /// The client proved to be the principal of <see cref="BeginNtlmAsync"/>'s or <see cref="BeginKerberosAsync"/>'s sign-in: mark it authenticated,
        /// record the use of the credential, and audit it as other schemes do.
        /// </summary>
        /// <param name="signIn">Sign-in.</param>
        /// <exception cref="ArgumentNullException"><paramref name="signIn"/> is null.</exception>
        /// <exception cref="InvalidOperationException">The lookup refused the sign-in.</exception>
        public void CompleteSmb(SmbSignIn signIn)
        {
            ArgumentNullException.ThrowIfNull(signIn);
            if (signIn.Refusal != null || (signIn.NtHash == null && signIn.Method != SmbAuthMethodEnum.Kerberos)) throw new InvalidOperationException("The sign-in was refused.");
            Finish(signIn.Context, new AuthenticationOutcome { Result = AuthenticationResultEnum.Success });
            Credential? credential = signIn.Context.Authentication.Credential;
            if (credential != null) _ = TouchQuietlyAsync(credential);
        }

        /// <summary>
        /// The sign-in failed: the lookup refused it, a policy did, or the client's proof was wrong. It is audited
        /// (<c>AuthFailure</c>) and counted against the client's address.
        /// </summary>
        /// <param name="signIn">Sign-in.</param>
        /// <param name="reason">Why, for the audit record; null when the lookup's refusal says it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="signIn"/> is null.</exception>
        public async Task FailSmbAsync(SmbSignIn signIn, string? reason, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(signIn);
            AuthenticationContext auth = signIn.Context.Authentication;
            AuthenticationResultEnum result = auth.Result == AuthenticationResultEnum.Success || auth.Result == AuthenticationResultEnum.None ? AuthenticationResultEnum.Invalid : auth.Result;
            Finish(signIn.Context, Fail(auth, 401, result, _Unauthorized, signIn.Refusal ?? reason ?? "wrong password"));
            if (String.Equals(signIn.Refusal, _RateLimited, StringComparison.Ordinal)) return;
            foreach (string key in SmbLimitKeys(signIn)) await _Limiter.RecordFailureAsync(key, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Whether the principal of a completed sign-in may still act: it, its owner, its tenant, and its account are active,
        /// and the secret it signed in with has not been changed. For sessions that outlive a request.
        /// </summary>
        /// <param name="signIn">Completed sign-in.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The principal as it is now, or null when it may not act any more.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="signIn"/> is null.</exception>
        public async Task<AuthenticationContext?> RecheckNtlmAsync(SmbSignIn signIn, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(signIn);
            SmbSignIn again = new SmbSignIn(new RequestContext()) { Method = signIn.Method, UserName = signIn.UserName };
            AuthenticationContext auth = again.Context.Authentication;
            auth.Scheme = signIn.Context.Authentication.Scheme;
            AuthenticationOutcome outcome = await NtlmPrincipalAsync(again, auth, token).ConfigureAwait(false);
            again.NtHash = null;
            if (!outcome.Continue || !String.Equals(again.SecretFingerprint, signIn.SecretFingerprint, StringComparison.Ordinal)) return null;
            auth.Result = AuthenticationResultEnum.Success;
            return auth;
        }

        /// <summary>
        /// Issue a session token (<c>POST /v1.0/token</c>): the request authenticates with <c>x-email</c> and
        /// <c>x-password</c> (users name their tenant with <c>x-tenant-guid</c>, the route, or the host; without one the
        /// email is an administrator's), or with <c>x-access-key</c> and <c>x-secret-key</c> for a credential whose mode is
        /// <c>SessionExchange</c> or <c>Hybrid</c>.
        /// </summary>
        /// <param name="request">Request; <see cref="AuthenticationRequest.IsTokenIssue"/> is set by this method.</param>
        /// <param name="context">Context to fill.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The outcome and, when it continues, the token.</returns>
        public async Task<TokenResult> IssueTokenAsync(AuthenticationRequest request, RequestContext context, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(context);
            request.IsTokenIssue = true;
            AuthenticationOutcome outcome = await AuthenticateAsync(request, context, token).ConfigureAwait(false);
            if (!outcome.Continue) return new TokenResult(outcome, null);
            AuthenticationContext auth = context.Authentication;
            if (auth.Scheme != AuthSchemeEnum.PasswordHeaders && auth.Scheme != AuthSchemeEnum.AccessKeySecret)
            {
                return new TokenResult(Fail(auth, 400, AuthenticationResultEnum.Invalid, "Tokens are issued for x-email and x-password, or x-access-key and x-secret-key.", "wrong scheme for token issue"), null);
            }

            if (auth.Credential != null && auth.Credential.AuthMode != AuthModeEnum.SessionExchange && auth.Credential.AuthMode != AuthModeEnum.Hybrid)
            {
                return new TokenResult(Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "credential mode does not allow session exchange"), null);
            }

            DateTime now = _Clock();
            AuthSession session = new AuthSession();
            session.TenantId = auth.Tenant?.Id;
            session.AccountId = auth.Account?.Id;
            session.AdministratorId = auth.Administrator?.Id;
            session.UserId = auth.User?.Id;
            session.CredentialId = auth.Credential?.Id;
            session.PrincipalType = auth.PrincipalType!.Value;
            session.AuthScheme = auth.Scheme!.Value;
            session.TokenId = NewNonce();
            session.SourceIp = request.SourceIp;
            session.UserAgent = Truncate(request.UserAgent, 512);
            session.CreatedUtc = now;
            session.LastUpdateUtc = now;
            session.ExpiresUtc = Cap(now.AddSeconds(Lifetime(session.PrincipalType)), now.AddSeconds(_Options.SessionLifetimeSeconds));
            session = await _Database.Sessions.CreateAsync(session, token).ConfigureAwait(false);
            auth.SessionId = session.Id;
            WardenTelemetry.RecordSessionEvent(SessionEventEnum.Issued, session.PrincipalType);
            Audit(AuditEventTypeEnum.SessionIssued, context, session.PrincipalType + " session " + session.Id, 200);
            if (session.PrincipalType == PrincipalTypeEnum.Administrator) Audit(AuditEventTypeEnum.AuthSuccess, context, "administrator sign-in", 200);
            return new TokenResult(outcome, new TokenIssue(Encode(session, now), session.ExpiresUtc, session));
        }

        /// <summary>
        /// Refresh a token (<c>POST /v1.0/token/refresh</c>): the context must have authenticated with a token. The
        /// session keeps its ID and gets a new nonce, so the old token stops working; the new expiry never passes the
        /// session's creation plus <see cref="AuthenticationOptions.SessionLifetimeSeconds"/>.
        /// </summary>
        /// <param name="context">Authenticated context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The outcome and, when it continues, the token.</returns>
        public async Task<TokenResult> RefreshAsync(RequestContext context, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(context);
            AuthenticationContext auth = context.Authentication;
            if (!context.IsAuthenticated || auth.SessionId == null || (auth.Scheme != AuthSchemeEnum.BearerToken && auth.Scheme != AuthSchemeEnum.XToken))
            {
                return new TokenResult(Fail(auth, 401, AuthenticationResultEnum.Invalid, "A session token is required.", "refresh without a token"), null);
            }

            AuthSession? session = await _Database.Sessions.ReadAsync(auth.SessionId, token).ConfigureAwait(false);
            if (session == null) return new TokenResult(Fail(auth, 401, AuthenticationResultEnum.NotFound, _Unauthorized, "session gone"), null);
            DateTime now = _Clock();
            DateTime limit = session.CreatedUtc.AddSeconds(_Options.SessionLifetimeSeconds);
            if (now >= limit) return new TokenResult(Fail(auth, 401, AuthenticationResultEnum.Inactive, "The session has reached its maximum lifetime; sign in again.", "refresh window over"), null);
            session.TokenId = NewNonce();
            session.ExpiresUtc = Cap(now.AddSeconds(Lifetime(session.PrincipalType)), limit);
            if (!await _Database.Sessions.RenewAsync(session.Id, session.TokenId, session.ExpiresUtc, token).ConfigureAwait(false))
            {
                return new TokenResult(Fail(auth, 401, AuthenticationResultEnum.Inactive, _Unauthorized, "session revoked during refresh"), null);
            }

            WardenTelemetry.RecordSessionEvent(SessionEventEnum.Refreshed, session.PrincipalType);
            Audit(AuditEventTypeEnum.SessionRefreshed, context, "session " + session.Id, 200);
            return new TokenResult(new AuthenticationOutcome { Result = AuthenticationResultEnum.Success }, new TokenIssue(Encode(session, now), session.ExpiresUtc, session));
        }

        /// <summary>
        /// Revoke the context's session (<c>DELETE /v1.0/token</c>).
        /// </summary>
        /// <param name="context">Authenticated context.</param>
        /// <param name="reason">Reason recorded on the session.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when a live session was revoked.</returns>
        public async Task<bool> RevokeAsync(RequestContext context, string reason, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (context.Authentication.SessionId == null) return false;
            bool revoked = await _Database.Sessions.RevokeAsync(context.Authentication.SessionId, reason, token).ConfigureAwait(false) > 0;
            if (revoked)
            {
                WardenTelemetry.RecordSessionEvent(SessionEventEnum.Revoked, context.Authentication.PrincipalType);
                Audit(AuditEventTypeEnum.Logout, context, "session " + context.Authentication.SessionId, 204);
            }

            return revoked;
        }

        /// <summary>
        /// Read a session.
        /// </summary>
        /// <param name="sessionId">Session ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The session, or null.</returns>
        public Task<AuthSession?> ReadSessionAsync(string sessionId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(sessionId);
            return _Database.Sessions.ReadAsync(sessionId, token);
        }

        /// <summary>
        /// Remove expired sessions and signed-request nonces. Called periodically by the server.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task PruneAsync(CancellationToken token = default)
        {
            DateTime now = _Clock();
            await _Database.RequestNonces.PruneAsync(now, token).ConfigureAwait(false);
            await _Database.Sessions.DeleteExpiredAsync(now.AddDays(-1), token).ConfigureAwait(false);
        }

        private async Task<AuthenticationOutcome> TokenAsync(string tokenText, AuthenticationContext auth, CancellationToken token)
        {
            TokenPayload? payload;
            if (!_Tokens.TryDecode(tokenText, out payload) || payload == null) return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, _Unreadable);
            DateTime now = _Clock();
            if (payload.ExpiresUtc <= now) return Expired(auth, payload, "token expired");
            AuthSession? session = await _Database.Sessions.ReadAsync(payload.SessionId, token).ConfigureAwait(false);
            if (session == null) return Fail(auth, 401, AuthenticationResultEnum.NotFound, _Unauthorized, "session not found");
            auth.Failed = new FailedTarget { TenantId = session.TenantId, CredentialId = session.CredentialId, UserId = session.UserId, AdministratorId = session.AdministratorId };
            if (!FixedEquals(session.TokenId, payload.Nonce)) return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "token superseded");
            if (session.RevokedUtc != null || !session.Active) return Fail(auth, 401, AuthenticationResultEnum.Inactive, _Unauthorized, "session revoked");
            if (session.ExpiresUtc <= now) return Expired(auth, payload, "session expired");
            if (session.PrincipalType != payload.PrincipalType || !String.Equals(session.TenantId, payload.TenantId, StringComparison.Ordinal))
            {
                return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "token does not match its session");
            }

            auth.SessionId = session.Id;
            AuthenticationOutcome loaded;
            switch (session.PrincipalType)
            {
                case PrincipalTypeEnum.Administrator:
                    Administrator? admin = session.AdministratorId == null ? null : await _Database.Administrators.ReadAsync(session.AdministratorId, token).ConfigureAwait(false);
                    loaded = await AdministratorPrincipalAsync(admin, auth, token).ConfigureAwait(false);
                    break;
                case PrincipalTypeEnum.User:
                    User? user = session.TenantId == null || session.UserId == null ? null : await _Database.Users.ReadAsync(session.TenantId, session.UserId, token).ConfigureAwait(false);
                    loaded = await UserPrincipalAsync(user, auth, token).ConfigureAwait(false);
                    break;
                default:
                    Credential? credential = session.TenantId == null || session.CredentialId == null ? null : await _Database.Credentials.ReadAsync(session.TenantId, session.CredentialId, token).ConfigureAwait(false);
                    loaded = await CredentialPrincipalAsync(credential, auth, token).ConfigureAwait(false);
                    break;
            }

            if (!loaded.Continue) return loaded;
            if (session.LastUsedUtc == null || now - session.LastUsedUtc.Value >= _Options.TouchInterval)
            {
                await _Database.Sessions.TouchAsync(session.Id, now, token).ConfigureAwait(false);
            }

            return loaded;
        }

        private async Task<AuthenticationOutcome> PasswordAsync(AuthenticationRequest request, PresentedCredentials presented, AuthenticationContext auth, CancellationToken token)
        {
            TenantHints hints = await CollectHintsAsync(request, null, token).ConfigureAwait(false);
            if (hints.Conflict) return Fail(auth, 400, AuthenticationResultEnum.Conflict, "The request names more than one tenant.", "tenant hints conflict");
            if (hints.TenantId == null)
            {
                Administrator? admin = await _Administrators.VerifyPasswordAsync(presented.Email, presented.Password, token).ConfigureAwait(false);
                if (admin == null)
                {
                    Administrator? tried = String.IsNullOrWhiteSpace(presented.Email) ? null : await _Database.Administrators.ReadByEmailAsync(presented.Email.Trim().ToLowerInvariant(), token).ConfigureAwait(false);
                    if (tried != null) auth.Failed = new FailedTarget { AdministratorId = tried.Id };
                    return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "administrator password");
                }

                return await AdministratorPrincipalAsync(admin, auth, token).ConfigureAwait(false);
            }

            User? user = await _Users.VerifyPasswordAsync(hints.TenantId, presented.Email, presented.Password, token).ConfigureAwait(false);
            if (user == null)
            {
                User? tried = String.IsNullOrWhiteSpace(presented.Email) ? null : await _Database.Users.ReadByEmailAsync(hints.TenantId, presented.Email.Trim().ToLowerInvariant(), token).ConfigureAwait(false);
                if (tried != null) auth.Failed = new FailedTarget { TenantId = tried.TenantId, UserId = tried.Id };
                return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "user password");
            }

            return await UserPrincipalAsync(user, auth, token).ConfigureAwait(false);
        }

        private async Task<AuthenticationOutcome> AccessKeySecretAsync(AuthenticationRequest request, PresentedCredentials presented, AuthenticationContext auth, CancellationToken token)
        {
            CachedAccessKey? cached = _KeyCache?.Get(presented.AccessKey);
            Credential? credential = cached != null ? cached.Credential : await _Database.Credentials.ReadByAccessKeyAsync(presented.AccessKey!, token).ConfigureAwait(false);
            if (credential == null)
            {
                _Credentials.VerifySecret(DecoyCredential, presented.SecretKey);
                return Fail(auth, 401, AuthenticationResultEnum.NotFound, _Unauthorized, "unknown access key");
            }

            auth.Failed = new FailedTarget { TenantId = credential.TenantId, CredentialId = credential.Id, UserId = credential.UserId };
            if (!_Credentials.VerifySecret(credential, presented.SecretKey)) return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "secret mismatch");
            if (!request.IsTokenIssue && credential.AuthMode != AuthModeEnum.DirectHeader && credential.AuthMode != AuthModeEnum.Hybrid)
            {
                return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "credential mode does not allow direct headers");
            }

            return await KeyPrincipalAsync(cached, credential, auth, token).ConfigureAwait(false);
        }

        private async Task<AuthenticationOutcome> SignatureAsync(AuthenticationRequest request, PresentedCredentials presented, AuthenticationContext auth, CancellationToken token)
        {
            string? date = request.Header("x-date");
            string? nonce = request.Header("x-nonce");
            string? tenantId = request.Header("x-tenant-guid");
            string? contentSha = request.Header("x-content-sha256");
            if (date == null || nonce == null || tenantId == null || contentSha == null)
            {
                return Fail(auth, 400, AuthenticationResultEnum.Invalid, "Signed requests need x-date, x-nonce, x-tenant-guid, and x-content-sha256.", "signature headers missing");
            }

            if (nonce.Length < 16 || nonce.Length > 128) return Fail(auth, 400, AuthenticationResultEnum.Invalid, "x-nonce must be 16 to 128 characters.", "nonce length");
            DateTime signedUtc;
            if (!RequestSigner.TryParseDate(date, out signedUtc)) return Fail(auth, 400, AuthenticationResultEnum.Invalid, "x-date must be an ISO 8601 UTC time.", "date format");
            DateTime now = _Clock();
            if (Math.Abs((now - signedUtc).TotalSeconds) > _Options.SignedRequestClockSkewSeconds) return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "clock skew");
            if (request.BodySha256 != null && !String.Equals(contentSha, RequestSigner.UnsignedPayload, StringComparison.Ordinal) && !String.Equals(contentSha.ToLowerInvariant(), request.BodySha256, StringComparison.Ordinal))
            {
                return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "body hash mismatch");
            }

            CachedAccessKey? cached = _KeyCache?.Get(presented.AccessKey);
            Credential? credential = cached != null ? cached.Credential : await _Database.Credentials.ReadByAccessKeyAsync(presented.AccessKey!, token).ConfigureAwait(false);
            if (credential == null) return Fail(auth, 401, AuthenticationResultEnum.NotFound, _Unauthorized, "unknown access key");
            auth.Failed = new FailedTarget { TenantId = credential.TenantId, CredentialId = credential.Id, UserId = credential.UserId };
            if (credential.AuthMode != AuthModeEnum.SignedRequest && credential.AuthMode != AuthModeEnum.Hybrid) return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "credential mode does not allow signatures");
            if (!String.Equals(credential.TenantId, tenantId, StringComparison.Ordinal)) return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "signed for another tenant");
            string? secret = _Credentials.RevealSecret(credential);
            if (secret == null) return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "secret does not decrypt");
            string canonical = RequestSigner.Canonical(request.Method, request.Path, request.Query, request.Host, date, nonce, tenantId, contentSha);
            if (!RequestSigner.Matches(RequestSigner.Sign(canonical, secret), presented.Signature)) return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "signature mismatch");

            AuthenticationOutcome principal = await KeyPrincipalAsync(cached, credential, auth, token).ConfigureAwait(false);
            if (!principal.Continue) return principal;
            DateTime keepUntil = (signedUtc > now ? signedUtc : now).AddSeconds(2 * _Options.SignedRequestClockSkewSeconds);
            if (!await _Database.RequestNonces.TryRecordAsync(credential.TenantId, credential.AccessKey, nonce, keepUntil, token).ConfigureAwait(false))
            {
                return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "nonce replayed");
            }

            return principal;
        }

        private AuthenticationOutcome ApiKey(string presented, AuthenticationContext auth)
        {
            byte[] candidate = SHA256.HashData(Encoding.UTF8.GetBytes(presented));
            bool match = false;
            foreach (string key in _Options.AdminApiKeys)
            {
                if (String.IsNullOrEmpty(key)) continue;
                if (CryptographicOperations.FixedTimeEquals(candidate, SHA256.HashData(Encoding.UTF8.GetBytes(key)))) match = true;
            }

            if (!match) return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "administrator API key");
            auth.PrincipalType = PrincipalTypeEnum.Administrator;
            auth.PrincipalId = null;
            return new AuthenticationOutcome { Result = AuthenticationResultEnum.Success };
        }

        private async Task<AuthenticationOutcome> ClientCertificatePrincipalAsync(string? thumbprint, AuthenticationContext auth, CancellationToken token)
        {
            if (String.IsNullOrEmpty(thumbprint)) return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "no client certificate");
            ClientCertificate? registered = await _Database.ClientCertificates.ReadByThumbprintAsync(thumbprint.ToLowerInvariant(), token).ConfigureAwait(false);
            if (registered == null) return Fail(auth, 401, AuthenticationResultEnum.NotFound, _Unauthorized, "certificate not registered");
            auth.Failed = new FailedTarget { TenantId = registered.TenantId, CredentialId = registered.CredentialId, UserId = registered.UserId };
            DateTime now = _Clock();
            if (!registered.Active) return Fail(auth, 401, AuthenticationResultEnum.Inactive, _Unauthorized, "certificate disabled");
            if (now < registered.NotBeforeUtc || now > registered.NotAfterUtc) return Fail(auth, 401, AuthenticationResultEnum.Inactive, _Unauthorized, "certificate outside its validity");
            Credential? credential = await _Database.Credentials.ReadAsync(registered.TenantId, registered.CredentialId, token).ConfigureAwait(false);
            AuthenticationOutcome outcome = await CredentialPrincipalAsync(credential, auth, token).ConfigureAwait(false);
            if (outcome.Continue && (registered.LastUsedUtc == null || now - registered.LastUsedUtc.Value >= _Options.TouchInterval))
            {
                await _Database.ClientCertificates.TouchAsync(registered.TenantId, registered.Id, now, token).ConfigureAwait(false);
            }

            return outcome;
        }

        // The user a Kerberos principal maps to.
        private async Task<AuthenticationOutcome> KerberosPrincipalAsync(KerberosResolution resolution, AuthenticationContext auth, CancellationToken token)
        {
            if (resolution.Refusal != null || resolution.User == null)
            {
                if (resolution.Realm != null) auth.Failed = new FailedTarget { TenantId = resolution.Realm.TenantId };
                return Fail(auth, 401, AuthenticationResultEnum.NotFound, _Unauthorized, resolution.Refusal ?? "principal maps to no user");
            }

            auth.Failed = new FailedTarget { TenantId = resolution.User.TenantId, UserId = resolution.User.Id };
            return await UserPrincipalAsync(resolution.User, auth, token).ConfigureAwait(false);
        }

        // The principal an SMB user name stands for, and the hash its proof is checked against.
        private async Task<AuthenticationOutcome> NtlmPrincipalAsync(SmbSignIn signIn, AuthenticationContext auth, CancellationToken token)
        {
            if (String.IsNullOrEmpty(signIn.UserName)) return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "no user name");
            if (signIn.Method == SmbAuthMethodEnum.Password)
            {
                User? user = await _Database.Users.ReadByIdAsync(signIn.UserName, token).ConfigureAwait(false);
                if (user == null) return Fail(auth, 401, AuthenticationResultEnum.NotFound, _Unauthorized, "user not found");
                auth.Failed = new FailedTarget { TenantId = user.TenantId, UserId = user.Id };
                signIn.SecretFingerprint = user.SmbPasswordEncrypted;
                if (String.IsNullOrEmpty(user.SmbPasswordEncrypted)) return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "the user has no SMB password");
                signIn.NtHash = _Credentials.RevealNtHash(user);
                if (signIn.NtHash == null) return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "SMB password does not decrypt");
                return await UserPrincipalAsync(user, auth, token).ConfigureAwait(false);
            }

            Credential? credential = await _Database.Credentials.ReadByAccessKeyAsync(signIn.UserName, token).ConfigureAwait(false);
            if (credential == null) return Fail(auth, 401, AuthenticationResultEnum.NotFound, _Unauthorized, "unknown access key");
            auth.Failed = new FailedTarget { TenantId = credential.TenantId, CredentialId = credential.Id, UserId = credential.UserId };
            signIn.SecretFingerprint = credential.SecretKeyEncrypted;
            if (credential.AuthMode != AuthModeEnum.SignedRequest && credential.AuthMode != AuthModeEnum.Hybrid) return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "credential mode does not allow signatures");
            string? secret = _Credentials.RevealSecret(credential);
            if (secret == null) return Fail(auth, 401, AuthenticationResultEnum.Invalid, _Unauthorized, "secret does not decrypt");
            signIn.NtHash = OpenCifsServerCredential.ComputeNtHash(secret);
            return await CredentialPrincipalAsync(credential, auth, token, false).ConfigureAwait(false);
        }

        private static List<string> SmbLimitKeys(SmbSignIn signIn)
        {
            List<string> keys = new List<string>();
            AddLimitKeys(keys, signIn.Context.SourceIp, signIn.UserName);
            return keys;
        }

        private async Task TouchQuietlyAsync(Credential credential)
        {
            DateTime now = _Clock();
            if (credential.LastUsedUtc != null && now - credential.LastUsedUtc.Value < _Options.TouchInterval) return;
            try
            {
                await _Database.Credentials.TouchAsync(credential.TenantId, credential.Id, now, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The last-used time is informational; the next sign-in writes it.
            }
        }

        // The end of a file-protocol authentication: the tenant, telemetry, and the audit record of a failure or a use.
        private AuthenticationOutcome Finish(RequestContext context, AuthenticationOutcome outcome)
        {
            AuthenticationContext auth = context.Authentication;
            WardenTelemetry.RecordAuthentication(auth.Scheme, outcome.Result);
            if (!outcome.Continue)
            {
                Audit(AuditEventTypeEnum.AuthFailure, context, FailureDescription(auth), outcome.StatusCode);
                return outcome;
            }

            auth.Result = AuthenticationResultEnum.Success;
            context.TenantId = auth.Tenant?.Id;
            AuditCredentialUse(context);
            return new AuthenticationOutcome { Result = AuthenticationResultEnum.Success };
        }

        private async Task<AuthenticationOutcome> AdministratorPrincipalAsync(Administrator? admin, AuthenticationContext auth, CancellationToken token)
        {
            if (admin == null) return Fail(auth, 401, AuthenticationResultEnum.NotFound, _Unauthorized, "administrator not found");
            if (!admin.Active) return Fail(auth, 401, AuthenticationResultEnum.Inactive, _Unauthorized, "administrator disabled");
            if (admin.AccountId != null)
            {
                Account? account = await _Database.Accounts.ReadAsync(admin.AccountId, token).ConfigureAwait(false);
                if (account == null || !account.Active) return Fail(auth, 401, AuthenticationResultEnum.Inactive, _Unauthorized, "account disabled");
                auth.Account = account;
            }

            auth.Administrator = admin;
            auth.PrincipalType = PrincipalTypeEnum.Administrator;
            auth.PrincipalId = admin.Id;
            return new AuthenticationOutcome { Result = AuthenticationResultEnum.Success };
        }

        private async Task<AuthenticationOutcome> UserPrincipalAsync(User? user, AuthenticationContext auth, CancellationToken token)
        {
            if (user == null) return Fail(auth, 401, AuthenticationResultEnum.NotFound, _Unauthorized, "user not found");
            if (!user.Active) return Fail(auth, 401, AuthenticationResultEnum.Inactive, _Unauthorized, "user disabled");
            AuthenticationOutcome tenant = await TenantAndAccountAsync(user.TenantId, auth, token).ConfigureAwait(false);
            if (!tenant.Continue) return tenant;
            auth.User = user;
            auth.PrincipalType = PrincipalTypeEnum.User;
            auth.PrincipalId = user.Id;
            return tenant;
        }

        private async Task<AuthenticationOutcome> CredentialPrincipalAsync(Credential? credential, AuthenticationContext auth, CancellationToken token, bool touch = true)
        {
            if (credential == null) return Fail(auth, 401, AuthenticationResultEnum.NotFound, _Unauthorized, "credential not found");
            DateTime now = _Clock();
            if (!credential.Active) return Fail(auth, 401, AuthenticationResultEnum.Inactive, _Unauthorized, "credential disabled");
            if (credential.ExpiresUtc != null && credential.ExpiresUtc.Value <= now) return Fail(auth, 401, AuthenticationResultEnum.Inactive, _Unauthorized, "credential expired");
            User? owner = await _Database.Users.ReadAsync(credential.TenantId, credential.UserId, token).ConfigureAwait(false);
            if (owner == null || !owner.Active) return Fail(auth, 401, AuthenticationResultEnum.Inactive, _Unauthorized, "credential owner missing or disabled");
            AuthenticationOutcome tenant = await TenantAndAccountAsync(credential.TenantId, auth, token).ConfigureAwait(false);
            if (!tenant.Continue) return tenant;
            auth.Credential = credential;
            auth.User = owner;
            auth.PrincipalType = PrincipalTypeEnum.Credential;
            auth.PrincipalId = credential.Id;
            if (touch && (credential.LastUsedUtc == null || now - credential.LastUsedUtc.Value >= _Options.TouchInterval))
            {
                await _Database.Credentials.TouchAsync(credential.TenantId, credential.Id, now, token).ConfigureAwait(false);
            }

            return tenant;
        }

        /// <summary>
        /// The principal of an access key whose secret or signature has just been verified: from the cache entry when
        /// there is one (still checking that the credential is active and unexpired), otherwise from the database, and
        /// then stored in the cache.
        /// </summary>
        private async Task<AuthenticationOutcome> KeyPrincipalAsync(CachedAccessKey? cached, Credential credential, AuthenticationContext auth, CancellationToken token)
        {
            if (cached == null)
            {
                AuthenticationOutcome loaded = await CredentialPrincipalAsync(credential, auth, token).ConfigureAwait(false);
                if (loaded.Continue && _KeyCache != null) await RememberAsync(credential.AccessKey, credential.TenantId, token).ConfigureAwait(false);
                return loaded;
            }

            DateTime now = _Clock();
            if (!credential.Active) return Fail(auth, 401, AuthenticationResultEnum.Inactive, _Unauthorized, "credential disabled");
            if (credential.ExpiresUtc != null && credential.ExpiresUtc.Value <= now)
            {
                _KeyCache?.Remove(cached.AccessKey);
                return Fail(auth, 401, AuthenticationResultEnum.Inactive, _Unauthorized, "credential expired");
            }

            auth.Tenant = cached.Tenant;
            if (cached.Account != null) auth.Account = cached.Account;
            auth.Credential = credential;
            auth.User = cached.Owner;
            auth.PrincipalType = PrincipalTypeEnum.Credential;
            auth.PrincipalId = credential.Id;
            DateTime? lastUsed = credential.LastUsedUtc;
            if (lastUsed == null || now - lastUsed.Value >= _Options.TouchInterval)
            {
                credential.LastUsedUtc = now;
                await _Database.Credentials.TouchAsync(credential.TenantId, credential.Id, now, token).ConfigureAwait(false);
            }

            return new AuthenticationOutcome { Result = AuthenticationResultEnum.Success };
        }

        private Task<CachedAccessKey?> RememberAsync(string accessKey, string tenantId, CancellationToken token)
        {
            if (_KeyCache == null) return Task.FromResult<CachedAccessKey?>(null);
            return _KeyCache.RememberAsync(accessKey, tenantId, async t =>
            {
                Credential? credential = await _Database.Credentials.ReadByAccessKeyAsync(accessKey, t).ConfigureAwait(false);
                if (credential == null || !credential.Active || !String.Equals(credential.TenantId, tenantId, StringComparison.Ordinal)) return null;
                User? owner = await _Database.Users.ReadAsync(credential.TenantId, credential.UserId, t).ConfigureAwait(false);
                if (owner == null || !owner.Active) return null;
                Tenant? tenant = await _Database.Tenants.ReadAsync(credential.TenantId, t).ConfigureAwait(false);
                if (tenant == null || !tenant.Active) return null;
                Account? account = null;
                if (tenant.AccountId != null)
                {
                    account = await _Database.Accounts.ReadAsync(tenant.AccountId, t).ConfigureAwait(false);
                    if (account == null || !account.Active) return null;
                }

                return new CachedAccessKey(accessKey, credential, owner, tenant, account);
            }, token);
        }

        private async Task<AuthenticationOutcome> TenantAndAccountAsync(string tenantId, AuthenticationContext auth, CancellationToken token)
        {
            Tenant? tenant = await _Database.Tenants.ReadAsync(tenantId, token).ConfigureAwait(false);
            if (tenant == null || !tenant.Active) return Fail(auth, 401, AuthenticationResultEnum.Inactive, _Unauthorized, "tenant missing or disabled");
            auth.Tenant = tenant;
            if (tenant.AccountId != null)
            {
                Account? account = await _Database.Accounts.ReadAsync(tenant.AccountId, token).ConfigureAwait(false);
                if (account == null || !account.Active) return Fail(auth, 401, AuthenticationResultEnum.Inactive, _Unauthorized, "account disabled");
                auth.Account = account;
            }

            return new AuthenticationOutcome { Result = AuthenticationResultEnum.Success };
        }

        private async Task<TenantHints> CollectHintsAsync(AuthenticationRequest request, string? principalTenant, CancellationToken token)
        {
            List<string> hints = new List<string>();
            if (principalTenant != null) hints.Add(principalTenant);
            string? header = request.Header("x-tenant-guid");
            if (header != null) hints.Add(header);
            if (request.RouteTenantId != null) hints.Add(request.RouteTenantId);
            if ((request.Protocol == ProtocolEnum.Rest || request.Protocol == ProtocolEnum.S3) && !String.IsNullOrEmpty(request.Host))
            {
                string? byHost = await TenantForHostAsync(request.Host!, token).ConfigureAwait(false);

                // S17: a virtual-hosted S3 request ({bucket}.{s3BaseDomain}) is pinned to the tenant whose base domain
                // its host is under, so another tenant's credential there is a TenantConflict, not a path-style request.
                int dot = request.Host!.IndexOf('.');
                if (byHost == null && request.Protocol == ProtocolEnum.S3 && dot > 0 && dot < request.Host.Length - 1 && !System.Net.IPAddress.TryParse(request.Host, out _))
                {
                    byHost = await TenantForHostAsync(request.Host.Substring(dot + 1), token).ConfigureAwait(false);
                }

                if (byHost != null) hints.Add(byHost);
            }

            TenantHints result = new TenantHints();
            foreach (string hint in hints)
            {
                if (result.TenantId == null) result.TenantId = hint;
                else if (!String.Equals(result.TenantId, hint, StringComparison.Ordinal)) result.Conflict = true;
            }

            return result;
        }

        private async Task<string?> TenantForHostAsync(string host, CancellationToken token)
        {
            string key = host.ToLowerInvariant();
            DateTime now = _Clock();
            CachedTenantHost? cached;
            if (_HostTenants.TryGetValue(key, out cached) && cached.ExpiresUtc > now) return cached.TenantId;
            Tenant? tenant = await _Database.Tenants.ReadByDomainAsync(key, token).ConfigureAwait(false);
            if (_HostTenants.Count > 10000) _HostTenants.Clear();
            _HostTenants[key] = new CachedTenantHost(tenant?.Id, now + _TenantCacheTtl);
            return tenant?.Id;
        }

        private string Encode(AuthSession session, DateTime now)
        {
            TokenPayload payload = new TokenPayload();
            payload.SessionId = session.Id;
            payload.PrincipalType = session.PrincipalType;
            payload.AdministratorId = session.AdministratorId;
            payload.UserId = session.UserId;
            payload.CredentialId = session.CredentialId;
            payload.AccountId = session.AccountId;
            payload.TenantId = session.TenantId;
            payload.IssuedUtc = now;
            payload.ExpiresUtc = session.ExpiresUtc;
            payload.Nonce = session.TokenId;
            payload.Scheme = session.AuthScheme;
            return _Tokens.Encode(payload);
        }

        private int Lifetime(PrincipalTypeEnum type)
        {
            switch (type)
            {
                case PrincipalTypeEnum.Administrator:
                    return _Options.AdministratorTokenLifetimeSeconds;
                case PrincipalTypeEnum.Credential:
                    return _Options.CredentialTokenLifetimeSeconds;
                default:
                    return _Options.UserTokenLifetimeSeconds;
            }
        }

        private static DateTime Cap(DateTime value, DateTime limit)
        {
            return value < limit ? value : limit;
        }

        private static string NewNonce()
        {
            return Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        }

        private static bool FixedEquals(string a, string b)
        {
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a ?? String.Empty), Encoding.UTF8.GetBytes(b ?? String.Empty));
        }

        private static string? Truncate(string? value, int max)
        {
            if (value == null) return null;
            return value.Length <= max ? value : value.Substring(0, max);
        }

        private const string DecoySecret = "decoy-secret-for-unknown-access-keys";

        private static readonly Credential DecoyCredential = new Credential { SecretKeyEncrypted = "v1.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" };

        private void Audit(AuditEventTypeEnum kind, RequestContext context, string? description, int? statusCode)
        {
            AuditService? audit = _Audit;
            if (audit == null) return;
            audit.Post(kind, context, description, statusCode);
        }

        /// <summary>
        /// Write one <c>CredentialUsed</c> record for a credential that authenticated, at most once per credential per
        /// <see cref="AuthenticationOptions.CredentialUsedAuditInterval"/> on this replica, so a hot path does not write a
        /// row per request. The credential's <c>lastusedutc</c> is kept by <see cref="CredentialPrincipalAsync"/>.
        /// </summary>
        private void AuditCredentialUse(RequestContext context)
        {
            AuthenticationContext auth = context.Authentication;
            if (_Audit == null || auth.Result != AuthenticationResultEnum.Success || auth.PrincipalType != PrincipalTypeEnum.Credential || auth.Credential == null) return;
            TimeSpan interval = _Options.CredentialUsedAuditInterval;
            if (interval <= TimeSpan.Zero) return;
            string id = auth.Credential.Id;
            DateTime now = _Clock();
            while (true)
            {
                DateTime last;
                if (_CredentialUseAudited.TryGetValue(id, out last))
                {
                    if (now - last < interval && now >= last) return;
                    if (_CredentialUseAudited.TryUpdate(id, now, last)) break;
                }
                else if (_CredentialUseAudited.TryAdd(id, now))
                {
                    break;
                }
            }

            if (_CredentialUseAudited.Count > _CredentialUseAuditedMax)
            {
                foreach (KeyValuePair<string, DateTime> entry in _CredentialUseAudited)
                {
                    if (now - entry.Value >= interval) _CredentialUseAudited.TryRemove(entry.Key, out _);
                }
            }

            Audit(AuditEventTypeEnum.CredentialUsed, context, "credential " + id + " (" + auth.Scheme + ")", null);
        }

        /// <summary>
        /// The description of a failure's audit record: the reason, and the access key or email the request tried
        /// (never its password or secret), so a failed sign-in names its target.
        /// </summary>
        private static string? FailureDescription(AuthenticationContext auth)
        {
            if (auth.AttemptedIdentity == null) return auth.FailureReason;
            return (auth.FailureReason ?? "failed") + "; attempted " + auth.AttemptedIdentity;
        }

        /// <summary>
        /// An identity as it goes into an audit record: trimmed, control characters replaced, and at most 128
        /// characters, so a hostile value cannot forge lines or fill the description.
        /// </summary>
        private static string? Attempted(string kind, string? value)
        {
            if (String.IsNullOrWhiteSpace(value)) return null;
            string trimmed = value.Trim();
            if (trimmed.Length > 128) trimmed = trimmed.Substring(0, 128) + "...";
            StringBuilder clean = new StringBuilder(trimmed.Length);
            foreach (char c in trimmed) clean.Append(Char.IsControl(c) ? '?' : c);
            return kind + " " + clean.ToString();
        }

        /// <summary>
        /// Count a token that is not one of Warden's, per address. After too many of them the answer is 429. A token that
        /// decrypts is never counted: its answer stays 401 when it has expired or was revoked, because clients end their
        /// session on that.
        /// </summary>
        private async Task<AuthenticationOutcome> LimitTokenAsync(AuthenticationOutcome refused, string? address, AuthenticationContext auth, CancellationToken token)
        {
            string key = "tokens-of:" + AddressGroup.Of(address);
            TimeSpan? retry = await _Limiter.CheckAsync(key, token).ConfigureAwait(false);
            if (retry != null) return Limited(auth, retry.Value);
            await _Limiter.RecordFailureAsync(key, token).ConfigureAwait(false);
            return refused;
        }

        /// <summary>
        /// An attempt over the rate limit is refused before its key or user is looked up, so the targets of earlier failures
        /// are remembered. An access key is unique, an email only with the tenant that the request names.
        /// </summary>
        private async Task FindTargetAsync(AuthenticationContext auth, AuthenticationRequest request, CancellationToken token)
        {
            if (auth.AttemptedIdentity == null) return;
            string key = auth.AttemptedIdentity;
            if (key.StartsWith("email ", StringComparison.Ordinal)) key = key.ToLowerInvariant() + "|" + request.Header("x-tenant-guid") + "|" + request.RouteTenantId + "|" + request.Host;
            DateTime now = _Clock();
            FailedTarget? target = auth.Failed;
            if (target != null)
            {
                if (_FailedTargets.Count >= _FailedTargetsMax) _FailedTargets.Clear();
                target.CheckedUtc = now;
                _FailedTargets[key] = target;
                return;
            }

            if (!_FailedTargets.TryGetValue(key, out target)) return;
            if (target.TenantId != null && now - target.CheckedUtc > _TargetCheck)
            {
                // Nothing is stored for a tenant that is gone.
                if (await _Database.Tenants.ReadAsync(target.TenantId, token).ConfigureAwait(false) == null)
                {
                    _FailedTargets.TryRemove(key, out _);
                    return;
                }

                target.CheckedUtc = now;
            }

            auth.Failed = target;
        }

        /// <summary>
        /// Refuse the request of a caller that is throttled after too many refusals (<see cref="AuditService.Throttled"/>):
        /// <c>429</c>, or <c>503 SlowDown</c> on S3, with <c>Retry-After</c>. It is counted in the caller's throttle record
        /// and not audited by itself. Null when the caller is not throttled.
        /// </summary>
        private AuthenticationOutcome? Throttle(RequestContext context, AuthenticationRequest request, bool s3)
        {
            AuditService? audit = _Audit;
            if (audit == null || !audit.IsThrottling) return null;
            string? type = !String.IsNullOrEmpty(context.RequestType) ? null : request.RequestType ?? request.Protocol + " " + request.Method;
            int? retry = audit.Throttled(context, type);
            if (retry == null) return null;
            AuthenticationOutcome outcome = new AuthenticationOutcome();
            outcome.StatusCode = s3 ? 503 : 429;
            outcome.Result = AuthenticationResultEnum.Invalid;
            outcome.Message = s3 ? "Please reduce your request rate." : ThrottledMessage;
            outcome.RetryAfterSeconds = retry;
            if (s3) outcome.ErrorCode = S3ErrorCodes.SlowDown;
            return outcome;
        }

        private static AuthenticationOutcome Limited(AuthenticationContext auth, TimeSpan retry)
        {
            AuthenticationOutcome limited = Fail(auth, 429, AuthenticationResultEnum.Invalid, "Too many failed attempts; try again later.", "rate limited");
            limited.RetryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retry.TotalSeconds));
            return limited;
        }

        private static AuthenticationOutcome Expired(AuthenticationContext auth, TokenPayload payload, string reason)
        {
            auth.SessionExpired = true;
            auth.SessionId = payload.SessionId;
            auth.ClaimedTenantId = payload.TenantId;
            return Fail(auth, 401, AuthenticationResultEnum.Inactive, _Unauthorized, reason);
        }

        private static AuthenticationOutcome S3Fail(AuthenticationContext auth, int status, AuthenticationResultEnum result, string code, string message, string reason)
        {
            AuthenticationOutcome outcome = Fail(auth, status, result, message, reason);
            outcome.ErrorCode = code;
            return outcome;
        }

        private static AuthenticationOutcome Fail(AuthenticationContext auth, int status, AuthenticationResultEnum result, string message, string reason)
        {
            auth.Result = result;
            auth.FailureReason = reason;
            return new AuthenticationOutcome { StatusCode = status, Result = result, Message = message };
        }
    }
}
