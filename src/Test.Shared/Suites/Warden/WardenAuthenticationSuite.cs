namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// W4.12: Warden authentication. Every scheme's success and failure results, carrier mismatches, tenant conflicts,
    /// token tampering, expiry, revocation and key rotation, nonce replay across two replicas, clock skew edges, rate
    /// limiting, and the TLS rule.
    /// </summary>
    public static class WardenAuthenticationSuite
    {
        private const string _Password = "correct horse battery";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            string p = WardenTestDatabase.Provider.ToString();
            return new TestSuiteDescriptor(
                suiteId: "WardenAuthentication",
                displayName: "Warden authentication (" + p + ")",
                cases: new List<TestCaseDescriptor>
                {
                    Case("SchemeDetection", p + ": exactly one scheme per request; mismatched or misplaced carriers are 400", SchemeDetectionAsync),
                    Case("PasswordTokens", p + ": users and administrators get tokens with x-email and x-password; failures say nothing more", PasswordTokensAsync),
                    Case("TokenValidation", p + ": tampered, expired, revoked, superseded, and inactive-principal tokens fail", TokenValidationAsync),
                    Case("KeyRotation", p + ": tokens from a previous key still work; tokens from an unknown key do not", KeyRotationAsync),
                    Case("Refresh", p + ": refresh replaces the token and never passes the session's maximum lifetime", RefreshAsync),
                    Case("AccessKeys", p + ": direct access keys respect mode, expiry, and the owner, tenant, and account", AccessKeysAsync),
                    Case("Signatures", p + ": signed requests verify the canonical string, body hash, tenant, and clock skew edges", SignaturesAsync),
                    Case("NonceReplay", p + ": a nonce is accepted once across two replicas", NonceReplayAsync),
                    Case("TenantMatrix", p + ": a principal of tenant A is never accepted for tenant B through any hint", TenantMatrixAsync),
                    Case("RateLimit", p + ": repeated failures are limited per source and per key with Retry-After", RateLimitAsync),
                    Case("TlsRule", p + ": passwords and secret keys are refused without TLS unless allowed", TlsRuleAsync),
                    Case("Audit", p + ": failures, API key use, sign-in, and logout are audited", AuditAsync),
                    Case("SessionExpiredAudit", p + ": an expired token or session writes SessionExpired, not AuthFailure, and only a session proves the tenant", SessionExpiredAuditAsync),
                    Case("CredentialUsedAudit", p + ": a credential's successful authentication writes CredentialUsed at most once per interval and touches last-used", CredentialUsedAuditAsync),
                    Case("FailedSignInTarget", p + ": a failed sign-in's audit record names the attempted email or access key, never the password, secret, token, or API key", FailedSignInTargetAsync),
                    Case("AdminApiKeys", p + ": administrator API keys work on the management port only", AdminApiKeysAsync)
                });
        }

        private static TestCaseDescriptor Case(string id, string name, Func<WardenAuthFixture, Task> body)
        {
            return new TestCaseDescriptor("WardenAuthentication", id, name, async _ =>
            {
                await using (WardenAuthFixture f = await WardenAuthFixture.OpenAsync().ConfigureAwait(false))
                {
                    await body(f).ConfigureAwait(false);
                }
            });
        }

        private static async Task SchemeDetectionAsync(WardenAuthFixture f)
        {
            Check.Equal(AuthSchemeEnum.BearerToken, SchemeDetector.Detect(WardenAuthFixture.Request(ProtocolEnum.Rest, "Authorization", "Bearer abc", "x-token", "abc")).Scheme, "matching bearer and x-token");
            Bad(WardenAuthFixture.Request(ProtocolEnum.Rest, "Authorization", "Bearer abc", "x-token", "xyz"), "different bearer and x-token");
            Bad(WardenAuthFixture.Request(ProtocolEnum.Rest, "Authorization", "Basic abc"), "basic authorization");
            Bad(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", "access_x"), "access key alone");
            Bad(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", "access_x", "x-secret-key", "s", "x-signature", "sig"), "secret and signature together");
            Bad(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-secret-key", "s"), "secret without access key");
            Bad(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-email", "a@example.com", "x-password", "p"), "password off the token route");
            Bad(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-api-key", "k"), "api key off the management port");
            Bad(WardenAuthFixture.Request(ProtocolEnum.Management, "x-token", "abc", "x-api-key", "k"), "two schemes");
            AuthenticationRequest email = WardenAuthFixture.Request(ProtocolEnum.Management, "x-email", "a@example.com");
            email.IsTokenIssue = true;
            Bad(email, "email without password");
            Check.Equal(null, SchemeDetector.Detect(WardenAuthFixture.Request(ProtocolEnum.Rest)).Scheme, "anonymous");

            RequestContext context = new RequestContext();
            AuthenticationOutcome outcome = await f.Auth.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-token", "a", "Authorization", "Bearer b"), context).ConfigureAwait(false);
            Check.Equal(400, outcome.StatusCode, "conflicting carriers are a 400 from the service");
            outcome = await f.Auth.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Rest), new RequestContext()).ConfigureAwait(false);
            Check.True(outcome.Continue && outcome.Result == AuthenticationResultEnum.None, "anonymous requests continue unauthenticated");
        }

        private static async Task PasswordTokensAsync(WardenAuthFixture f)
        {
            Tenant tenant = await f.Identity.TenantAsync("a").ConfigureAwait(false);
            User user = await f.Identity.UserAsync(tenant.Id, "user@example.com").ConfigureAwait(false);
            Administrator admin = await f.AdministratorAsync("admin@example.com").ConfigureAwait(false);

            TokenIssue userToken = await IssuePasswordAsync(f, "user@example.com", _Password, tenant.Id).ConfigureAwait(false);
            Check.Equal(PrincipalTypeEnum.User, userToken.Session.PrincipalType, "user session");
            Check.Equal(tenant.Id, userToken.Session.TenantId, "user session tenant");
            Check.True(userToken.Token.StartsWith(TokenCodec.Prefix, StringComparison.Ordinal), "token prefix");
            RequestContext context = await ExpectTokenAsync(f, userToken.Token, ProtocolEnum.Rest).ConfigureAwait(false);
            Check.Equal(user.Id, context.UserId, "token authenticates the user");
            Check.Equal(tenant.Id, context.TenantId, "token sets the tenant");
            Check.Equal(userToken.Session.Id, context.Authentication.SessionId, "token names its session");

            TokenIssue adminToken = await IssuePasswordAsync(f, "admin@example.com", _Password, null).ConfigureAwait(false);
            Check.Equal(PrincipalTypeEnum.Administrator, adminToken.Session.PrincipalType, "administrator session");
            Check.True(adminToken.ExpiresUtc <= f.Now.AddSeconds(f.Options.AdministratorTokenLifetimeSeconds + 1), "administrator lifetime is shorter");
            RequestContext adminContext = await ExpectTokenAsync(f, adminToken.Token, ProtocolEnum.Management).ConfigureAwait(false);
            Check.Equal(admin.Id, adminContext.Authentication.PrincipalId, "token authenticates the administrator");
            Check.True(adminContext.IsAdmin, "administrators are admins");

            await ExpectIssueFailureAsync(f, "user@example.com", "wrong password!", tenant.Id, 401).ConfigureAwait(false);
            await ExpectIssueFailureAsync(f, "nobody@example.com", _Password, tenant.Id, 401).ConfigureAwait(false);
            await ExpectIssueFailureAsync(f, "user@example.com", _Password, null, 401).ConfigureAwait(false);
            await ExpectIssueFailureAsync(f, "admin@example.com", _Password, tenant.Id, 401).ConfigureAwait(false);

            user.Active = false;
            await f.Identity.Users.UpdateAsync(tenant.Id, user).ConfigureAwait(false);
            await ExpectIssueFailureAsync(f, "user@example.com", _Password, tenant.Id, 401).ConfigureAwait(false);
        }

        private static async Task TokenValidationAsync(WardenAuthFixture f)
        {
            Tenant tenant = await f.Identity.TenantAsync("a").ConfigureAwait(false);
            User user = await f.Identity.UserAsync(tenant.Id, "user@example.com").ConfigureAwait(false);
            TokenIssue issue = await IssuePasswordAsync(f, "user@example.com", _Password, tenant.Id).ConfigureAwait(false);
            await ExpectTokenAsync(f, issue.Token, ProtocolEnum.Rest).ConfigureAwait(false);

            char[] chars = issue.Token.ToCharArray();
            int at = chars.Length - 5;
            chars[at] = chars[at] == 'A' ? 'B' : 'A';
            await ExpectTokenFailureAsync(f, new string(chars), AuthenticationResultEnum.Invalid, "tampered").ConfigureAwait(false);
            await ExpectTokenFailureAsync(f, "wt1.notbase64!!", AuthenticationResultEnum.Invalid, "garbage").ConfigureAwait(false);
            await ExpectTokenFailureAsync(f, issue.Token.Substring(4), AuthenticationResultEnum.Invalid, "no prefix").ConfigureAwait(false);

            DateTime saved = f.Now;
            f.Now = issue.ExpiresUtc.AddSeconds(1);
            await ExpectTokenFailureAsync(f, issue.Token, AuthenticationResultEnum.Inactive, "expired").ConfigureAwait(false);
            f.Now = saved;

            RequestContext context = await ExpectTokenAsync(f, issue.Token, ProtocolEnum.Rest).ConfigureAwait(false);
            Check.True(await f.Auth.RevokeAsync(context, "logout").ConfigureAwait(false), "revoked");
            await ExpectTokenFailureAsync(f, issue.Token, AuthenticationResultEnum.Inactive, "revoked").ConfigureAwait(false);

            TokenIssue second = await IssuePasswordAsync(f, "user@example.com", _Password, tenant.Id).ConfigureAwait(false);
            Tenant fresh = await f.Identity.Tenants.ReadAsync(tenant.Id).ConfigureAwait(false);
            fresh.Active = false;
            await f.Identity.Tenants.UpdateAsync(fresh).ConfigureAwait(false);
            await ExpectTokenFailureAsync(f, second.Token, AuthenticationResultEnum.Inactive, "tenant disabled").ConfigureAwait(false);
            fresh.Active = true;
            await f.Identity.Tenants.UpdateAsync(fresh).ConfigureAwait(false);

            TokenIssue third = await IssuePasswordAsync(f, "user@example.com", _Password, tenant.Id).ConfigureAwait(false);
            await ExpectTokenAsync(f, third.Token, ProtocolEnum.Rest).ConfigureAwait(false);
            await f.Identity.Database.Sessions.RevokeByUserAsync(tenant.Id, user.Id, "disabled").ConfigureAwait(false);
            await ExpectTokenFailureAsync(f, third.Token, AuthenticationResultEnum.Inactive, "user sessions revoked").ConfigureAwait(false);
        }

        private static async Task KeyRotationAsync(WardenAuthFixture f)
        {
            Tenant tenant = await f.Identity.TenantAsync("a").ConfigureAwait(false);
            await f.Identity.UserAsync(tenant.Id, "user@example.com").ConfigureAwait(false);
            TokenIssue issue = await IssuePasswordAsync(f, "user@example.com", _Password, tenant.Id).ConfigureAwait(false);

            byte[] next = RandomNumberGenerator.GetBytes(32);
            AuthenticationService rotated = f.Build(f.Identity.Database, new List<byte[]> { f.TokenKey }, next);
            RequestContext context = new RequestContext();
            AuthenticationOutcome outcome = await rotated.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-token", issue.Token), context).ConfigureAwait(false);
            Check.True(outcome.Continue && context.IsAuthenticated, "a token from the previous key is accepted after rotation");

            AuthenticationService stranger = f.Build(f.Identity.Database, null, RandomNumberGenerator.GetBytes(32));
            context = new RequestContext();
            outcome = await stranger.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-token", issue.Token), context).ConfigureAwait(false);
            Check.Equal(401, outcome.StatusCode, "a token from an unknown key is refused");
        }

        private static async Task RefreshAsync(WardenAuthFixture f)
        {
            Tenant tenant = await f.Identity.TenantAsync("a").ConfigureAwait(false);
            await f.Identity.UserAsync(tenant.Id, "user@example.com").ConfigureAwait(false);
            TokenIssue issue = await IssuePasswordAsync(f, "user@example.com", _Password, tenant.Id).ConfigureAwait(false);

            f.Now = f.Now.AddMinutes(30);
            RequestContext context = await ExpectTokenAsync(f, issue.Token, ProtocolEnum.Rest).ConfigureAwait(false);
            TokenResult refreshed = await f.Auth.RefreshAsync(context).ConfigureAwait(false);
            Check.NotNull(refreshed.Issue, "refresh returns a token");
            Check.Equal(issue.Session.Id, refreshed.Issue!.Session.Id, "refresh keeps the session");
            Check.True(refreshed.Issue.ExpiresUtc > issue.ExpiresUtc, "refresh extends the expiry");
            await ExpectTokenFailureAsync(f, issue.Token, AuthenticationResultEnum.Invalid, "the old token is superseded").ConfigureAwait(false);
            await ExpectTokenAsync(f, refreshed.Issue.Token, ProtocolEnum.Rest).ConfigureAwait(false);

            RequestContext passwordContext = new RequestContext();
            AuthenticationRequest withPassword = WardenAuthFixture.Request(ProtocolEnum.Rest, "x-email", "user@example.com", "x-password", _Password, "x-tenant-guid", tenant.Id);
            withPassword.IsTokenIssue = true;
            await f.Auth.AuthenticateAsync(withPassword, passwordContext).ConfigureAwait(false);
            Check.Equal(401, (await f.Auth.RefreshAsync(passwordContext).ConfigureAwait(false)).Outcome.StatusCode, "refresh needs a token");

            string current = refreshed.Issue.Token;
            DateTime limit = issue.Session.CreatedUtc.AddSeconds(f.Options.SessionLifetimeSeconds);
            f.Now = limit.AddSeconds(-600);
            await f.Identity.Database.Sessions.RenewAsync(issue.Session.Id, refreshed.Issue.Session.TokenId, limit).ConfigureAwait(false);
            TokenIssue nearLimit = await ReissueAsync(f, issue.Session.Id, refreshed.Issue.Session.TokenId, tenant.Id, limit).ConfigureAwait(false);
            context = await ExpectTokenAsync(f, nearLimit.Token, ProtocolEnum.Rest).ConfigureAwait(false);
            refreshed = await f.Auth.RefreshAsync(context).ConfigureAwait(false);
            Check.NotNull(refreshed.Issue, "refresh inside the window");
            Check.True(refreshed.Issue!.ExpiresUtc <= limit, "expiry is capped at the session's maximum lifetime");

            f.Now = limit.AddSeconds(-1);
            context = await ExpectTokenAsync(f, refreshed.Issue.Token, ProtocolEnum.Rest).ConfigureAwait(false);
            f.Now = limit.AddSeconds(1);
            Check.Equal(401, (await f.Auth.RefreshAsync(context).ConfigureAwait(false)).Outcome.StatusCode, "no refresh past the maximum lifetime");
            GC.KeepAlive(current);
        }

        private static async Task AccessKeysAsync(WardenAuthFixture f)
        {
            Tenant tenant = await f.Identity.TenantAsync("a").ConfigureAwait(false);
            User owner = await f.Identity.UserAsync(tenant.Id, "owner@example.com").ConfigureAwait(false);
            CredentialSecret direct = await f.CredentialAsync(tenant.Id, owner.Id, AuthModeEnum.DirectHeader).ConfigureAwait(false);
            CredentialSecret exchange = await f.CredentialAsync(tenant.Id, owner.Id, AuthModeEnum.SessionExchange).ConfigureAwait(false);

            RequestContext context = await ExpectAsync(f, WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", direct.Credential.AccessKey, "x-secret-key", direct.SecretKey)).ConfigureAwait(false);
            Check.Equal(PrincipalTypeEnum.Credential, context.Authentication.PrincipalType, "credential principal");
            Check.Equal(owner.Id, context.UserId, "credential owner is the user");
            Check.Equal(tenant.Id, context.TenantId, "tenant from the credential record");
            Check.False(context.IsAdmin, "credentials never carry admin");

            await ExpectFailureAsync(f, WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", direct.Credential.AccessKey, "x-secret-key", "secret_wrong"), 401, AuthenticationResultEnum.Invalid, "wrong secret").ConfigureAwait(false);
            await ExpectFailureAsync(f, WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", "access_unknown0000000000000000000000", "x-secret-key", direct.SecretKey), 401, AuthenticationResultEnum.NotFound, "unknown key").ConfigureAwait(false);
            await ExpectFailureAsync(f, WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", exchange.Credential.AccessKey, "x-secret-key", exchange.SecretKey), 401, AuthenticationResultEnum.Invalid, "session-exchange credential used directly").ConfigureAwait(false);

            AuthenticationRequest issue = WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", exchange.Credential.AccessKey, "x-secret-key", exchange.SecretKey);
            TokenResult exchanged = await f.Auth.IssueTokenAsync(issue, new RequestContext()).ConfigureAwait(false);
            Check.NotNull(exchanged.Issue, "session-exchange credential gets a token");
            RequestContext viaToken = await ExpectTokenAsync(f, exchanged.Issue!.Token, ProtocolEnum.Rest).ConfigureAwait(false);
            Check.Equal(exchange.Credential.Id, viaToken.Authentication.PrincipalId, "token carries the credential");
            TokenResult refused = await f.Auth.IssueTokenAsync(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", direct.Credential.AccessKey, "x-secret-key", direct.SecretKey), new RequestContext()).ConfigureAwait(false);
            Check.Equal(401, refused.Outcome.StatusCode, "direct-header credential cannot exchange for a session");

            Credential expiring = direct.Credential;
            expiring.ExpiresUtc = f.Now.AddMinutes(-1);
            await f.Credentials.UpdateAsync(tenant.Id, expiring).ConfigureAwait(false);
            await ExpectFailureAsync(f, WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", direct.Credential.AccessKey, "x-secret-key", direct.SecretKey), 401, AuthenticationResultEnum.Inactive, "expired credential").ConfigureAwait(false);
            expiring.ExpiresUtc = null;
            expiring.Active = false;
            await f.Credentials.UpdateAsync(tenant.Id, expiring).ConfigureAwait(false);
            await ExpectFailureAsync(f, WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", direct.Credential.AccessKey, "x-secret-key", direct.SecretKey), 401, AuthenticationResultEnum.Inactive, "disabled credential").ConfigureAwait(false);

            CredentialSecret hybrid = await f.CredentialAsync(tenant.Id, owner.Id, AuthModeEnum.Hybrid).ConfigureAwait(false);
            await ExpectAsync(f, WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", hybrid.Credential.AccessKey, "x-secret-key", hybrid.SecretKey)).ConfigureAwait(false);
            owner.Active = false;
            await f.Identity.Users.UpdateAsync(tenant.Id, owner).ConfigureAwait(false);
            await ExpectFailureAsync(f, WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", hybrid.Credential.AccessKey, "x-secret-key", hybrid.SecretKey), 401, AuthenticationResultEnum.Inactive, "owner disabled").ConfigureAwait(false);
            owner.Active = true;
            await f.Identity.Users.UpdateAsync(tenant.Id, owner).ConfigureAwait(false);

            Account account = await f.Identity.Accounts.CreateAsync("acct").ConfigureAwait(false);
            Tenant owned = new Tenant();
            owned.Name = "owned";
            owned.AccountId = account.Id;
            owned = await f.Identity.Tenants.CreateAsync(owned).ConfigureAwait(false);
            User member = await f.Identity.UserAsync(owned.Id, "member@example.com").ConfigureAwait(false);
            CredentialSecret inAccount = await f.CredentialAsync(owned.Id, member.Id, AuthModeEnum.Hybrid).ConfigureAwait(false);
            RequestContext withAccount = await ExpectAsync(f, WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", inAccount.Credential.AccessKey, "x-secret-key", inAccount.SecretKey)).ConfigureAwait(false);
            Check.Equal(account.Id, withAccount.Authentication.Account?.Id, "account loaded");
            await f.Identity.Accounts.UpdateAsync(account.Id, account.Name, false).ConfigureAwait(false);
            await ExpectFailureAsync(f, WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", inAccount.Credential.AccessKey, "x-secret-key", inAccount.SecretKey), 401, AuthenticationResultEnum.Inactive, "account disabled").ConfigureAwait(false);
        }

        private static async Task SignaturesAsync(WardenAuthFixture f)
        {
            Tenant tenant = await f.Identity.TenantAsync("a").ConfigureAwait(false);
            Tenant other = await f.Identity.TenantAsync("b").ConfigureAwait(false);
            User owner = await f.Identity.UserAsync(tenant.Id, "owner@example.com").ConfigureAwait(false);
            CredentialSecret signer = await f.CredentialAsync(tenant.Id, owner.Id, AuthModeEnum.SignedRequest).ConfigureAwait(false);
            CredentialSecret direct = await f.CredentialAsync(tenant.Id, owner.Id, AuthModeEnum.DirectHeader).ConfigureAwait(false);

            RequestContext context = await ExpectAsync(f, Signed(f, signer, tenant.Id, f.Now, NewNonce(), null)).ConfigureAwait(false);
            Check.Equal(AuthSchemeEnum.AccessKeySignature, context.Authentication.Scheme, "signature scheme");
            Check.Equal(signer.Credential.Id, context.Authentication.PrincipalId, "signed by the credential");

            await ExpectAsync(f, Signed(f, signer, tenant.Id, f.Now.AddSeconds(-f.Options.SignedRequestClockSkewSeconds), NewNonce(), null)).ConfigureAwait(false);
            await ExpectAsync(f, Signed(f, signer, tenant.Id, f.Now.AddSeconds(f.Options.SignedRequestClockSkewSeconds), NewNonce(), null)).ConfigureAwait(false);
            await ExpectFailureAsync(f, Signed(f, signer, tenant.Id, f.Now.AddSeconds(-f.Options.SignedRequestClockSkewSeconds - 1), NewNonce(), null), 401, AuthenticationResultEnum.Invalid, "skew past the window").ConfigureAwait(false);
            await ExpectFailureAsync(f, Signed(f, signer, tenant.Id, f.Now.AddSeconds(f.Options.SignedRequestClockSkewSeconds + 1), NewNonce(), null), 401, AuthenticationResultEnum.Invalid, "skew ahead of the window").ConfigureAwait(false);

            AuthenticationRequest tampered = Signed(f, signer, tenant.Id, f.Now, NewNonce(), null);
            tampered.Path = "/v1.0/other";
            await ExpectFailureAsync(f, tampered, 401, AuthenticationResultEnum.Invalid, "path changed after signing").ConfigureAwait(false);
            AuthenticationRequest query = Signed(f, signer, tenant.Id, f.Now, NewNonce(), null);
            query.Query = new Dictionary<string, string> { { "extra", "1" } };
            await ExpectFailureAsync(f, query, 401, AuthenticationResultEnum.Invalid, "query added after signing").ConfigureAwait(false);

            string bodyHash = Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2, 3 })).ToLowerInvariant();
            AuthenticationRequest body = Signed(f, signer, tenant.Id, f.Now, NewNonce(), bodyHash);
            body.BodySha256 = bodyHash;
            await ExpectAsync(f, body).ConfigureAwait(false);
            AuthenticationRequest wrongBody = Signed(f, signer, tenant.Id, f.Now, NewNonce(), bodyHash);
            wrongBody.BodySha256 = Convert.ToHexString(SHA256.HashData(new byte[] { 9 })).ToLowerInvariant();
            await ExpectFailureAsync(f, wrongBody, 401, AuthenticationResultEnum.Invalid, "body does not match its signed hash").ConfigureAwait(false);

            await ExpectFailureAsync(f, Signed(f, signer, other.Id, f.Now, NewNonce(), null), 401, AuthenticationResultEnum.Invalid, "signed for another tenant").ConfigureAwait(false);
            await ExpectFailureAsync(f, Signed(f, direct, tenant.Id, f.Now, NewNonce(), null), 401, AuthenticationResultEnum.Invalid, "direct-header credential cannot sign").ConfigureAwait(false);

            AuthenticationRequest missing = Signed(f, signer, tenant.Id, f.Now, NewNonce(), null);
            Dictionary<string, string> headers = new Dictionary<string, string>(missing.Headers, StringComparer.OrdinalIgnoreCase);
            headers.Remove("x-nonce");
            missing.Headers = headers;
            await ExpectFailureAsync(f, missing, 400, AuthenticationResultEnum.Invalid, "nonce missing").ConfigureAwait(false);
        }

        private static async Task NonceReplayAsync(WardenAuthFixture f)
        {
            Tenant tenant = await f.Identity.TenantAsync("a").ConfigureAwait(false);
            User owner = await f.Identity.UserAsync(tenant.Id, "owner@example.com").ConfigureAwait(false);
            CredentialSecret signer = await f.CredentialAsync(tenant.Id, owner.Id, AuthModeEnum.Hybrid).ConfigureAwait(false);
            DatabaseDriverBase replicaDb = await f.ReplicaAsync().ConfigureAwait(false);
            AuthenticationService replica = f.Build(replicaDb, null);

            string nonce = NewNonce();
            await ExpectAsync(f, Signed(f, signer, tenant.Id, f.Now, nonce, null)).ConfigureAwait(false);
            RequestContext context = new RequestContext();
            AuthenticationOutcome outcome = await replica.AuthenticateAsync(Signed(f, signer, tenant.Id, f.Now, nonce, null), context).ConfigureAwait(false);
            Check.Equal(401, outcome.StatusCode, "the second replica refuses the replayed nonce");
            await ExpectFailureAsync(f, Signed(f, signer, tenant.Id, f.Now, nonce, null), 401, AuthenticationResultEnum.Invalid, "the first replica refuses it too").ConfigureAwait(false);

            string fresh = NewNonce();
            context = new RequestContext();
            outcome = await replica.AuthenticateAsync(Signed(f, signer, tenant.Id, f.Now, fresh, null), context).ConfigureAwait(false);
            Check.True(outcome.Continue && context.IsAuthenticated, "a new nonce works on the second replica");

            f.Now = f.Now.AddSeconds(3 * f.Options.SignedRequestClockSkewSeconds);
            await f.Auth.PruneAsync().ConfigureAwait(false);
            await ExpectFailureAsync(f, Signed(f, signer, tenant.Id, f.Now.AddSeconds(-3 * f.Options.SignedRequestClockSkewSeconds), nonce, null), 401, AuthenticationResultEnum.Invalid, "a pruned nonce is still outside the skew window").ConfigureAwait(false);
        }

        private static async Task TenantMatrixAsync(WardenAuthFixture f)
        {
            Tenant a = await f.Identity.TenantAsync("a").ConfigureAwait(false);
            Tenant b = await f.Identity.TenantAsync("b").ConfigureAwait(false);
            a.RestBaseDomain = "a.example.test";
            a = await f.Identity.Tenants.UpdateAsync(a).ConfigureAwait(false);
            b.RestBaseDomain = "b.example.test";
            b.S3BaseDomain = "s3.b.example.test";
            b = await f.Identity.Tenants.UpdateAsync(b).ConfigureAwait(false);
            User user = await f.Identity.UserAsync(a.Id, "user@example.com").ConfigureAwait(false);
            await f.Identity.UserAsync(b.Id, "user@example.com").ConfigureAwait(false);
            CredentialSecret hybrid = await f.CredentialAsync(a.Id, user.Id, AuthModeEnum.Hybrid).ConfigureAwait(false);
            TokenIssue token = await IssuePasswordAsync(f, "user@example.com", _Password, a.Id).ConfigureAwait(false);

            List<string[]> carriers = new List<string[]>
            {
                new string[] { "x-token", token.Token },
                new string[] { "Authorization", "Bearer " + token.Token },
                new string[] { "x-access-key", hybrid.Credential.AccessKey, "x-secret-key", hybrid.SecretKey }
            };

            string[] hosts = new string[] { "", "a.example.test", "b.example.test", "s3.b.example.test", "unknown.example.test" };
            string[] headerTenants = new string[] { "", a.Id, b.Id, "ten_doesnotexist000000000" };
            string[] routeTenants = new string[] { "", a.Id, b.Id };
            ProtocolEnum[] protocols = new ProtocolEnum[] { ProtocolEnum.Rest, ProtocolEnum.S3, ProtocolEnum.Management, ProtocolEnum.WebSocket };
            int accepted = 0;
            int cases = 0;
            foreach (string[] carrier in carriers)
            {
                foreach (ProtocolEnum protocol in protocols)
                {
                    foreach (string host in hosts)
                    {
                        foreach (string headerTenant in headerTenants)
                        {
                            foreach (string routeTenant in routeTenants)
                            {
                                List<string> h = new List<string>(carrier);
                                if (headerTenant.Length > 0)
                                {
                                    h.Add("x-tenant-guid");
                                    h.Add(headerTenant);
                                }

                                AuthenticationRequest request = WardenAuthFixture.Request(protocol, h.ToArray());
                                if (host.Length > 0) request.Host = host;
                                if (routeTenant.Length > 0) request.RouteTenantId = routeTenant;
                                RequestContext context = new RequestContext();
                                AuthenticationOutcome outcome = await f.Auth.AuthenticateAsync(request, context).ConfigureAwait(false);
                                cases++;
                                if (!outcome.Continue) continue;
                                accepted++;
                                string where = protocol + " host=" + host + " header=" + headerTenant + " route=" + routeTenant;
                                Check.Equal(a.Id, context.TenantId, "accepted only for tenant A: " + where);
                                Check.Equal(a.Id, context.Authentication.Tenant?.Id, "principal tenant is A: " + where);
                                bool hostIsB = host.Contains("b.example", StringComparison.Ordinal) && (protocol == ProtocolEnum.Rest || protocol == ProtocolEnum.S3);
                                Check.False(hostIsB || headerTenant == b.Id || routeTenant == b.Id, "a tenant B hint was accepted: " + where);
                            }
                        }
                    }
                }
            }

            Check.True(accepted > 0 && accepted < cases, "the matrix accepted some and refused some (" + accepted + " of " + cases + ")");
        }

        private static async Task RateLimitAsync(WardenAuthFixture f)
        {
            f.Options.RateLimitAttempts = 3;
            f.Options.RateLimitWindowSeconds = 60;
            AuthenticationService limited = f.Build(f.Identity.Database, null);
            Tenant tenant = await f.Identity.TenantAsync("a").ConfigureAwait(false);
            await f.Identity.UserAsync(tenant.Id, "user@example.com").ConfigureAwait(false);

            for (int i = 0; i < 3; i++)
            {
                TokenResult bad = await limited.IssueTokenAsync(PasswordRequest("user@example.com", "wrong password!", tenant.Id, "10.0.0.9"), new RequestContext()).ConfigureAwait(false);
                Check.Equal(401, bad.Outcome.StatusCode, "failure " + i);
            }

            TokenResult blocked = await limited.IssueTokenAsync(PasswordRequest("user@example.com", _Password, tenant.Id, "10.0.0.9"), new RequestContext()).ConfigureAwait(false);
            Check.Equal(429, blocked.Outcome.StatusCode, "limited after the attempts, even with the right password");
            Check.True(blocked.Outcome.RetryAfterSeconds != null && blocked.Outcome.RetryAfterSeconds.Value > 0 && blocked.Outcome.RetryAfterSeconds.Value <= 60, "Retry-After within the window");

            TokenResult otherIp = await limited.IssueTokenAsync(PasswordRequest("user@example.com", _Password, tenant.Id, "10.0.0.10"), new RequestContext()).ConfigureAwait(false);
            Check.NotNull(otherIp.Issue, "the person signs in from another address");

            // Guesses from many addresses: the email is limited for new addresses, not for the one that the person signed in from.
            for (int i = 0; i < 3 * AuthenticationService.EmailLimitFactor; i++)
            {
                await limited.IssueTokenAsync(PasswordRequest("user@example.com", "wrong password!", tenant.Id, "10.9." + (i / 3) + ".1"), new RequestContext()).ConfigureAwait(false);
            }

            TokenResult elsewhere = await limited.IssueTokenAsync(PasswordRequest("user@example.com", _Password, tenant.Id, "10.0.0.11"), new RequestContext()).ConfigureAwait(false);
            Check.Equal(429, elsewhere.Outcome.StatusCode, "an address that never signed in, while many addresses guess");
            TokenResult known = await limited.IssueTokenAsync(PasswordRequest("USER@example.com", _Password, tenant.Id, "10.0.0.10"), new RequestContext()).ConfigureAwait(false);
            Check.NotNull(known.Issue, "the address that the person signed in from");

            // Whoever has a tenant can create the same email there. Signing in to it makes no address known for this one.
            Tenant mallory = await f.Identity.TenantAsync("m").ConfigureAwait(false);
            await f.Identity.UserAsync(mallory.Id, "late@example.com").ConfigureAwait(false);
            await f.Identity.UserAsync(tenant.Id, "late@example.com").ConfigureAwait(false);
            Check.NotNull((await limited.IssueTokenAsync(PasswordRequest("late@example.com", _Password, mallory.Id, "10.0.0.12"), new RequestContext()).ConfigureAwait(false)).Issue, "the other tenant's user signs in");
            for (int i = 0; i < 3 * AuthenticationService.EmailLimitFactor; i++)
            {
                await limited.IssueTokenAsync(PasswordRequest("late@example.com", "wrong password!", tenant.Id, "10.8." + (i / 3) + ".1"), new RequestContext()).ConfigureAwait(false);
            }

            Check.Equal(429, (await limited.IssueTokenAsync(PasswordRequest("late@example.com", "wrong password!", tenant.Id, "10.0.0.12"), new RequestContext()).ConfigureAwait(false)).Outcome.StatusCode, "known in the other tenant only");
            Check.NotNull((await limited.IssueTokenAsync(PasswordRequest("late@example.com", _Password, mallory.Id, "10.0.0.12"), new RequestContext()).ConfigureAwait(false)).Issue, "known in its own tenant");

            f.Now = f.Now.AddSeconds(61);
            TokenResult after = await limited.IssueTokenAsync(PasswordRequest("user@example.com", _Password, tenant.Id, "10.0.0.9"), new RequestContext()).ConfigureAwait(false);
            Check.NotNull(after.Issue, "allowed again after the window");

            // An access key is in every presigned URL: failures from one address do not shut it out elsewhere, nor end its open connections.
            User keyOwner = await f.Identity.UserAsync(tenant.Id, "keys@example.com").ConfigureAwait(false);
            CredentialSecret key = await f.CredentialAsync(tenant.Id, keyOwner.Id, AuthModeEnum.Hybrid).ConfigureAwait(false);
            for (int i = 0; i < 5; i++)
            {
                AuthenticationOutcome guess = await limited.AuthenticateAsync(KeyRequest(key.Credential.AccessKey, "secret_wrong", "10.0.0.66"), new RequestContext()).ConfigureAwait(false);
                Check.Equal(i < 3 ? 401 : 429, guess.StatusCode, "guess " + i);
            }

            AuthenticationRequest right = KeyRequest(key.Credential.AccessKey, key.SecretKey, "10.0.0.66");
            Check.Equal(429, (await limited.AuthenticateAsync(right, new RequestContext()).ConfigureAwait(false)).StatusCode, "the address that failed stays limited");
            Check.True((await limited.RecheckAsync(right, new RequestContext()).ConfigureAwait(false)).Continue, "an open connection from that address goes on");
            Check.True((await limited.AuthenticateAsync(KeyRequest(key.Credential.AccessKey, key.SecretKey, "10.0.0.7"), new RequestContext()).ConfigureAwait(false)).Continue, "the key from another address");
            Check.Equal(401, (await limited.RecheckAsync(KeyRequest(key.Credential.AccessKey, "secret_wrong", "10.0.0.7"), new RequestContext()).ConfigureAwait(false)).StatusCode, "a recheck still needs the secret");

            // Without an address the key is all there is to count by.
            for (int i = 0; i < 4; i++)
            {
                AuthenticationOutcome guess = await limited.AuthenticateAsync(KeyRequest(key.Credential.AccessKey, "secret_wrong", null), new RequestContext()).ConfigureAwait(false);
                Check.Equal(i < 3 ? 401 : 429, guess.StatusCode, "guess without an address " + i);
            }
        }

        private static AuthenticationRequest KeyRequest(string accessKey, string secret, string? sourceIp)
        {
            AuthenticationRequest request = WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", accessKey, "x-secret-key", secret);
            request.SourceIp = sourceIp;
            return request;
        }

        private static async Task TlsRuleAsync(WardenAuthFixture f)
        {
            Tenant tenant = await f.Identity.TenantAsync("a").ConfigureAwait(false);
            User owner = await f.Identity.UserAsync(tenant.Id, "user@example.com").ConfigureAwait(false);
            CredentialSecret direct = await f.CredentialAsync(tenant.Id, owner.Id, AuthModeEnum.DirectHeader).ConfigureAwait(false);

            AuthenticationRequest password = PasswordRequest("user@example.com", _Password, tenant.Id, "10.0.0.1");
            password.IsTls = false;
            Check.Equal(400, (await f.Auth.IssueTokenAsync(password, new RequestContext()).ConfigureAwait(false)).Outcome.StatusCode, "password over plaintext");
            AuthenticationRequest secret = WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", direct.Credential.AccessKey, "x-secret-key", direct.SecretKey);
            secret.IsTls = false;
            await ExpectFailureAsync(f, secret, 400, AuthenticationResultEnum.Invalid, "secret key over plaintext").ConfigureAwait(false);

            f.Options.AllowSecretsWithoutTls = true;
            password = PasswordRequest("user@example.com", _Password, tenant.Id, "10.0.0.1");
            password.IsTls = false;
            TokenResult allowed = await f.Auth.IssueTokenAsync(password, new RequestContext()).ConfigureAwait(false);
            Check.NotNull(allowed.Issue, "allowed by setting");
            f.Options.AllowSecretsWithoutTls = false;

            AuthenticationRequest tokenPlain = WardenAuthFixture.Request(ProtocolEnum.Rest, "x-token", allowed.Issue!.Token);
            tokenPlain.IsTls = false;
            await ExpectAsync(f, tokenPlain).ConfigureAwait(false);
        }

        private static async Task AdminApiKeysAsync(WardenAuthFixture f)
        {
            RequestContext context = await ExpectAsync(f, WardenAuthFixture.Request(ProtocolEnum.Management, "x-api-key", "admin-api-key-for-tests")).ConfigureAwait(false);
            Check.Equal(PrincipalTypeEnum.Administrator, context.Authentication.PrincipalType, "API key is an administrator");
            Check.Equal(AuthSchemeEnum.AdminApiKey, context.Authentication.Scheme, "API key scheme");
            Check.True(context.IsAdmin, "API key is admin");
            await ExpectFailureAsync(f, WardenAuthFixture.Request(ProtocolEnum.Management, "x-api-key", "admin-api-key-for-test"), 401, AuthenticationResultEnum.Invalid, "wrong API key").ConfigureAwait(false);
            await ExpectFailureAsync(f, WardenAuthFixture.Request(ProtocolEnum.Rest, "x-api-key", "admin-api-key-for-tests"), 400, AuthenticationResultEnum.Invalid, "API key on the data plane").ConfigureAwait(false);
            TokenResult noToken = await f.Auth.IssueTokenAsync(WardenAuthFixture.Request(ProtocolEnum.Management, "x-api-key", "admin-api-key-for-tests"), new RequestContext()).ConfigureAwait(false);
            Check.Equal(400, noToken.Outcome.StatusCode, "API keys do not issue tokens");
        }

        private static async Task AuditAsync(WardenAuthFixture f)
        {
            AuditService audit = new AuditService(f.Identity.Database);
            AuthenticationService auth = new AuthenticationService(
                f.Identity.Database,
                new TokenCodec(f.TokenKey),
                new CredentialService(f.Identity.Database, new SecretProtector(f.SecretKey)),
                new UserService(f.Identity.Database, f.Identity.Options),
                new AdministratorService(f.Identity.Database, f.Identity.Options),
                f.Options,
                null,
                () => f.Now,
                audit);
            await f.AdministratorAsync("admin@example.com").ConfigureAwait(false);

            await auth.IssueTokenAsync(PasswordRequest("admin@example.com", "wrong password!", null, "10.0.0.7"), new RequestContext()).ConfigureAwait(false);
            await auth.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Management, "x-api-key", "admin-api-key-for-tests"), new RequestContext()).ConfigureAwait(false);
            TokenResult issued = await auth.IssueTokenAsync(PasswordRequest("admin@example.com", _Password, null, "10.0.0.7"), new RequestContext()).ConfigureAwait(false);
            Check.NotNull(issued.Issue, "token issued");
            RequestContext context = new RequestContext();
            await auth.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-token", issued.Issue!.Token), context).ConfigureAwait(false);
            Check.True(await auth.RevokeAsync(context, "logout").ConfigureAwait(false), "logged out");

            AuditEventTypeEnum[] expected = new AuditEventTypeEnum[] { AuditEventTypeEnum.AuthFailure, AuditEventTypeEnum.AdminApiKeyUsed, AuditEventTypeEnum.SessionIssued, AuditEventTypeEnum.AuthSuccess, AuditEventTypeEnum.Logout };
            List<AuditEventTypeEnum> missing = new List<AuditEventTypeEnum>(expected);
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (missing.Count > 0 && DateTime.UtcNow < deadline)
            {
                PepperX.Warden.Core.Responses.EnumerationResult<AuditRecord> page = await audit.EnumerateSystemAsync(null, null).ConfigureAwait(false);
                foreach (AuditRecord record in page.Objects) missing.Remove(record.EventType);
                if (missing.Count > 0) await Task.Delay(100).ConfigureAwait(false);
            }

            Check.Equal(0, missing.Count, "audit events missing: " + String.Join(", ", missing));
        }

        private static AuthenticationService AuditedService(WardenAuthFixture f, AuditService audit)
        {
            return new AuthenticationService(
                f.Identity.Database,
                new TokenCodec(f.TokenKey),
                new CredentialService(f.Identity.Database, new SecretProtector(f.SecretKey)),
                new UserService(f.Identity.Database, f.Identity.Options),
                new AdministratorService(f.Identity.Database, f.Identity.Options),
                f.Options,
                null,
                () => f.Now,
                audit);
        }

        private static async Task<List<AuditRecord>> AuditedAsync(AuditService audit, AuditEventTypeEnum type, int atLeast, int waitMs = 5000)
        {
            AuditFilter filter = new AuditFilter();
            filter.EventTypes = new List<AuditEventTypeEnum> { type };
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(waitMs);
            while (true)
            {
                PepperX.Warden.Core.Responses.EnumerationResult<AuditRecord> page = await audit.EnumerateSystemAsync(filter, null).ConfigureAwait(false);
                if (page.Objects.Count >= atLeast || DateTime.UtcNow > deadline) return page.Objects;
                await Task.Delay(50).ConfigureAwait(false);
            }
        }

        private static async Task SessionExpiredAuditAsync(WardenAuthFixture f)
        {
            AuditService audit = new AuditService(f.Identity.Database);
            AuthenticationService auth = AuditedService(f, audit);
            Tenant tenant = await f.Identity.TenantAsync("expiry").ConfigureAwait(false);
            User user = await f.Identity.UserAsync(tenant.Id, "expiry@example.com").ConfigureAwait(false);
            TokenResult issued = await auth.IssueTokenAsync(PasswordRequest(user.Email, _Password, tenant.Id, "10.0.0.8"), new RequestContext()).ConfigureAwait(false);
            Check.NotNull(issued.Issue, "token issued");

            DateTime start = f.Now;
            f.Now = issued.Issue!.ExpiresUtc.AddSeconds(1);
            RequestContext expired = new RequestContext();
            AuthenticationOutcome outcome = await auth.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-token", issued.Issue.Token), expired).ConfigureAwait(false);
            Check.Equal(401, outcome.StatusCode, "expired token refused");
            Check.False(expired.IsAuthenticated, "not authenticated");

            List<AuditRecord> records = await AuditedAsync(audit, AuditEventTypeEnum.SessionExpired, 1).ConfigureAwait(false);
            Check.Equal(1, records.Count, "one SessionExpired record");
            Check.Equal(issued.Issue.Session.Id, records[0].SessionId, "record names the session");
            Check.True(records[0].TenantId == null, "an expired token does not prove its tenant");
            Check.Equal("claimed tenant: " + tenant.Id, records[0].Details, "the tenant is a claim");
            Check.Equal((AuthenticationResultEnum?)AuthenticationResultEnum.Inactive, records[0].AuthenticationResult, "result inactive");
            Check.Equal((int?)401, records[0].StatusCode, "status 401");
            AuditFilter expiredOnly = new AuditFilter { EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.SessionExpired } };
            Check.Equal(0L, (await audit.EnumerateAsync(tenant.Id, expiredOnly, null).ConfigureAwait(false)).TotalRecords, "nothing is written to the tenant");

            // A token whose own expiry is later than its session's: the session expiring is audited the same way.
            f.Now = start;
            TokenResult second = await auth.IssueTokenAsync(PasswordRequest(user.Email, _Password, tenant.Id, "10.0.0.8"), new RequestContext()).ConfigureAwait(false);
            AuthSession session = second.Issue!.Session;
            TokenIssue longLived = await ReissueAsync(f, session.Id, session.TokenId, tenant.Id, f.Now.AddDays(1)).ConfigureAwait(false);
            f.Now = session.ExpiresUtc.AddSeconds(1);
            await auth.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-token", longLived.Token), new RequestContext()).ConfigureAwait(false);
            records = await AuditedAsync(audit, AuditEventTypeEnum.SessionExpired, 2).ConfigureAwait(false);
            Check.Equal(2, records.Count, "session expiry audited too");
            Check.Equal(1L, (await audit.EnumerateAsync(tenant.Id, expiredOnly, null).ConfigureAwait(false)).TotalRecords, "an expired session is its tenant's, and administrators see it");

            await auth.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-token", "not-a-token"), new RequestContext()).ConfigureAwait(false);
            List<AuditRecord> failures = await AuditedAsync(audit, AuditEventTypeEnum.AuthFailure, 1).ConfigureAwait(false);
            Check.Equal(1, failures.Count, "a bad token is still AuthFailure");
            Check.Equal(2, (await AuditedAsync(audit, AuditEventTypeEnum.SessionExpired, 3, 500).ConfigureAwait(false)).Count, "and not SessionExpired");
        }

        private static async Task CredentialUsedAuditAsync(WardenAuthFixture f)
        {
            AuditService audit = new AuditService(f.Identity.Database);
            AuthenticationService auth = AuditedService(f, audit);
            Tenant tenant = await f.Identity.TenantAsync("used").ConfigureAwait(false);
            User owner = await f.Identity.UserAsync(tenant.Id, "used@example.com").ConfigureAwait(false);
            CredentialSecret credential = await f.CredentialAsync(tenant.Id, owner.Id, AuthModeEnum.Hybrid).ConfigureAwait(false);
            Check.True(credential.Credential.LastUsedUtc == null, "never used");

            for (int i = 0; i < 20; i++)
            {
                RequestContext context = new RequestContext();
                AuthenticationOutcome ok = await auth.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", credential.Credential.AccessKey, "x-secret-key", credential.SecretKey), context).ConfigureAwait(false);
                Check.True(ok.Continue && context.IsAuthenticated, "credential authenticates " + i);
            }

            await auth.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", credential.Credential.AccessKey, "x-secret-key", "secret_wrong"), new RequestContext()).ConfigureAwait(false);
            await Task.Delay(300).ConfigureAwait(false);
            List<AuditRecord> records = await AuditedAsync(audit, AuditEventTypeEnum.CredentialUsed, 1).ConfigureAwait(false);
            Check.Equal(1, records.Count, "twenty uses inside the interval write one record");
            Check.Equal(credential.Credential.Id, records[0].CredentialId, "record names the credential");
            Check.Equal(tenant.Id, records[0].TenantId, "record is in the credential's tenant");
            Check.Equal((AuthSchemeEnum?)AuthSchemeEnum.AccessKeySecret, records[0].AuthScheme, "scheme recorded");
            Credential? touched = await f.Identity.Database.Credentials.ReadAsync(tenant.Id, credential.Credential.Id).ConfigureAwait(false);
            Check.True(touched != null && touched.LastUsedUtc != null, "last-used time updated");

            f.Now = f.Now.Add(f.Options.CredentialUsedAuditInterval).AddSeconds(1);
            await auth.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", credential.Credential.AccessKey, "x-secret-key", credential.SecretKey), new RequestContext()).ConfigureAwait(false);
            records = await AuditedAsync(audit, AuditEventTypeEnum.CredentialUsed, 2).ConfigureAwait(false);
            Check.Equal(2, records.Count, "a use after the interval writes another");

            TokenResult exchanged = await auth.IssueTokenAsync(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", credential.Credential.AccessKey, "x-secret-key", credential.SecretKey), new RequestContext()).ConfigureAwait(false);
            Check.NotNull(exchanged.Issue, "exchanged for a token");
            await auth.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-token", exchanged.Issue!.Token), new RequestContext()).ConfigureAwait(false);
            await Task.Delay(300).ConfigureAwait(false);
            Check.Equal(2, (await AuditedAsync(audit, AuditEventTypeEnum.CredentialUsed, 3, 500).ConfigureAwait(false)).Count, "token use inside the interval writes nothing more");

            TimeSpan previous = f.Options.CredentialUsedAuditInterval;
            f.Options.CredentialUsedAuditInterval = TimeSpan.Zero;
            try
            {
                f.Now = f.Now.AddHours(1);
                await auth.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", credential.Credential.AccessKey, "x-secret-key", credential.SecretKey), new RequestContext()).ConfigureAwait(false);
                await Task.Delay(300).ConfigureAwait(false);
                Check.Equal(2, (await AuditedAsync(audit, AuditEventTypeEnum.CredentialUsed, 3, 500).ConfigureAwait(false)).Count, "an interval of zero turns the record off");
            }
            finally
            {
                f.Options.CredentialUsedAuditInterval = previous;
            }

            await auth.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Management, "x-api-key", "admin-api-key-for-tests"), new RequestContext()).ConfigureAwait(false);
            await Task.Delay(300).ConfigureAwait(false);
            Check.Equal(2, (await AuditedAsync(audit, AuditEventTypeEnum.CredentialUsed, 3, 500).ConfigureAwait(false)).Count, "other principals write no CredentialUsed");
        }

        private static async Task FailedSignInTargetAsync(WardenAuthFixture f)
        {
            AuditService audit = new AuditService(f.Identity.Database);
            AuthenticationService auth = AuditedService(f, audit);
            await f.AdministratorAsync("target@example.com").ConfigureAwait(false);
            Tenant tenant = await f.Identity.TenantAsync("target").ConfigureAwait(false);
            User owner = await f.Identity.UserAsync(tenant.Id, "owner@example.com").ConfigureAwait(false);
            CredentialSecret credential = await f.CredentialAsync(tenant.Id, owner.Id, AuthModeEnum.Hybrid).ConfigureAwait(false);

            const string wrongPassword = "Wrong-Password-Do-Not-Store";
            const string wrongSecret = "secret_wrong_do_not_store_0000000000";
            await auth.IssueTokenAsync(PasswordRequest("target@example.com", wrongPassword, null, "10.0.0.9"), new RequestContext()).ConfigureAwait(false);
            await auth.IssueTokenAsync(PasswordRequest("owner@example.com", wrongPassword, tenant.Id, "10.0.0.9"), new RequestContext()).ConfigureAwait(false);
            await auth.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", credential.Credential.AccessKey, "x-secret-key", wrongSecret), new RequestContext()).ConfigureAwait(false);
            await auth.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", "access_unknown0000000000000000000000", "x-secret-key", wrongSecret), new RequestContext()).ConfigureAwait(false);
            await auth.IssueTokenAsync(PasswordRequest("forged@example.com\r\n[AuditService] injected", wrongPassword, null, "10.0.0.9"), new RequestContext()).ConfigureAwait(false);
            await auth.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Rest, "x-token", "not-a-token"), new RequestContext()).ConfigureAwait(false);
            await auth.AuthenticateAsync(WardenAuthFixture.Request(ProtocolEnum.Management, "x-api-key", "wrong-api-key-do-not-store"), new RequestContext()).ConfigureAwait(false);

            List<AuditRecord> records = await AuditedAsync(audit, AuditEventTypeEnum.AuthFailure, 7).ConfigureAwait(false);
            Check.Equal(7, records.Count, "seven failures audited");
            string json = System.Text.Json.JsonSerializer.Serialize(records);
            Check.False(json.Contains(wrongPassword, StringComparison.Ordinal), "no password in any record");
            Check.False(json.Contains(wrongSecret, StringComparison.Ordinal), "no secret key in any record");
            Check.False(json.Contains("not-a-token", StringComparison.Ordinal), "no token in any record");
            Check.False(json.Contains("wrong-api-key-do-not-store", StringComparison.Ordinal), "no API key in any record");

            AuditRecord admin = Single(records, r => r.DenialReason == "administrator password" && r.StatusDescription != null && !r.StatusDescription.Contains("forged", StringComparison.Ordinal), "administrator password failure");
            Check.True(admin.StatusDescription!.Contains("attempted email target@example.com", StringComparison.Ordinal), "names the administrator's email: " + admin.StatusDescription);
            Check.True(admin.TenantId == null, "an administrator failure has no tenant");

            AuditRecord user = Single(records, r => r.DenialReason == "user password", "user password failure");
            Check.True(user.StatusDescription!.Contains("attempted email owner@example.com", StringComparison.Ordinal), "names the user's email: " + user.StatusDescription);

            AuditRecord secret = Single(records, r => r.DenialReason == "secret mismatch", "wrong secret failure");
            Check.True(secret.StatusDescription!.Contains("attempted access key " + credential.Credential.AccessKey, StringComparison.Ordinal), "names the access key: " + secret.StatusDescription);
            Check.Equal(tenant.Id, secret.TenantId, "a known access key puts the failure in its credential's tenant");
            Check.Equal(2L, (await audit.EnumerateAsync(tenant.Id, new AuditFilter { EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.AuthFailure } }, null).ConfigureAwait(false)).TotalRecords, "the tenant sees the attempts on its credential and its user");
            Check.Equal(credential.Credential.Id, secret.CredentialId, "names the credential");
            Check.Equal(tenant.Id, user.TenantId, "an existing user puts the failure in its tenant");
            Check.Equal(owner.Id, user.UserId, "names the user");
            Check.True(user.PrincipalId == null && secret.PrincipalId == null, "nobody signed in");

            AuditRecord unknown = Single(records, r => r.DenialReason == "unknown access key", "unknown key failure");
            Check.True(unknown.StatusDescription!.Contains("attempted access key access_unknown0000000000000000000000", StringComparison.Ordinal), "names the unknown access key: " + unknown.StatusDescription);
            Check.True(unknown.TenantId == null, "an unknown key has no tenant");

            AuditRecord forged = Single(records, r => r.StatusDescription != null && r.StatusDescription.Contains("forged@example.com", StringComparison.Ordinal), "control characters failure");
            Check.False(forged.StatusDescription!.Contains('\n') || forged.StatusDescription.Contains('\r'), "control characters are replaced: " + forged.StatusDescription);

            AuditRecord token = Single(records, r => r.DenialReason == "token does not decrypt", "bad token failure");
            Check.False(token.StatusDescription!.Contains("attempted", StringComparison.Ordinal), "a token names no identity: " + token.StatusDescription);
            AuditRecord apiKey = Single(records, r => r.DenialReason == "administrator API key", "bad API key failure");
            Check.False(apiKey.StatusDescription!.Contains("attempted", StringComparison.Ordinal), "an API key names no identity: " + apiKey.StatusDescription);
        }

        private static AuditRecord Single(List<AuditRecord> records, Predicate<AuditRecord> match, string what)
        {
            List<AuditRecord> found = records.FindAll(match);
            if (found.Count != 1) throw new Exception("Assertion failed: expected one record for " + what + ", found " + found.Count);
            return found[0];
        }

        private static void Bad(AuthenticationRequest request, string message)
        {
            PresentedCredentials found = SchemeDetector.Detect(request);
            Check.True(found.Error != null && found.Scheme == null, "400 expected: " + message);
        }

        private static AuthenticationRequest PasswordRequest(string email, string password, string? tenantId, string ip)
        {
            AuthenticationRequest request = tenantId == null
                ? WardenAuthFixture.Request(ProtocolEnum.Management, "x-email", email, "x-password", password)
                : WardenAuthFixture.Request(ProtocolEnum.Rest, "x-email", email, "x-password", password, "x-tenant-guid", tenantId);
            request.Method = "POST";
            request.Path = "/v1.0/token";
            request.SourceIp = ip;
            return request;
        }

        private static async Task<TokenIssue> IssuePasswordAsync(WardenAuthFixture f, string email, string password, string? tenantId)
        {
            TokenResult result = await f.Auth.IssueTokenAsync(PasswordRequest(email, password, tenantId, "10.0.0.1"), new RequestContext()).ConfigureAwait(false);
            if (result.Issue == null) throw new Exception("Assertion failed: token issue for " + email + " returned " + result.Outcome.StatusCode + " " + result.Outcome.Message);
            return result.Issue;
        }

        private static async Task<TokenIssue> ReissueAsync(WardenAuthFixture f, string sessionId, string tokenId, string tenantId, DateTime expiresUtc)
        {
            AuthSession? session = await f.Identity.Database.Sessions.ReadAsync(sessionId).ConfigureAwait(false);
            if (session == null) throw new Exception("Assertion failed: session missing");
            TokenPayload payload = new TokenPayload();
            payload.SessionId = sessionId;
            payload.PrincipalType = session.PrincipalType;
            payload.UserId = session.UserId;
            payload.TenantId = tenantId;
            payload.IssuedUtc = f.Now;
            payload.ExpiresUtc = expiresUtc;
            payload.Nonce = tokenId;
            payload.Scheme = session.AuthScheme;
            return new TokenIssue(new TokenCodec(f.TokenKey).Encode(payload), expiresUtc, session);
        }

        private static async Task ExpectIssueFailureAsync(WardenAuthFixture f, string email, string password, string? tenantId, int status)
        {
            TokenResult result = await f.Auth.IssueTokenAsync(PasswordRequest(email, password, tenantId, "10.0.0.1"), new RequestContext()).ConfigureAwait(false);
            Check.Equal(status, result.Outcome.StatusCode, "issue for " + email + " in " + (tenantId ?? "no tenant"));
            Check.True(result.Issue == null, "no token for " + email);
            if (status == 401) Check.Equal("Authentication failed.", result.Outcome.Message, "failures do not say which part failed");
        }

        private static async Task<RequestContext> ExpectTokenAsync(WardenAuthFixture f, string token, ProtocolEnum protocol)
        {
            return await ExpectAsync(f, WardenAuthFixture.Request(protocol, "Authorization", "Bearer " + token)).ConfigureAwait(false);
        }

        private static async Task ExpectTokenFailureAsync(WardenAuthFixture f, string token, AuthenticationResultEnum result, string message)
        {
            await ExpectFailureAsync(f, WardenAuthFixture.Request(ProtocolEnum.Rest, "x-token", token), 401, result, message).ConfigureAwait(false);
        }

        private static async Task<RequestContext> ExpectAsync(WardenAuthFixture f, AuthenticationRequest request)
        {
            RequestContext context = new RequestContext();
            AuthenticationOutcome outcome = await f.Auth.AuthenticateAsync(request, context).ConfigureAwait(false);
            if (!outcome.Continue || !context.IsAuthenticated)
            {
                throw new Exception("Assertion failed: expected success, got " + outcome.StatusCode + " " + outcome.Result + " (" + context.Authentication.FailureReason + ")");
            }

            return context;
        }

        private static async Task ExpectFailureAsync(WardenAuthFixture f, AuthenticationRequest request, int status, AuthenticationResultEnum result, string message)
        {
            RequestContext context = new RequestContext();
            AuthenticationOutcome outcome = await f.Auth.AuthenticateAsync(request, context).ConfigureAwait(false);
            Check.Equal(status, outcome.StatusCode, message + " status (" + context.Authentication.FailureReason + ")");
            Check.Equal(result, outcome.Result, message + " result (" + context.Authentication.FailureReason + ")");
            Check.False(context.IsAuthenticated, message + " left the context unauthenticated");
        }

        private static AuthenticationRequest Signed(WardenAuthFixture f, CredentialSecret credential, string tenantId, DateTime when, string nonce, string? bodyHash)
        {
            string date = when.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            string content = bodyHash ?? RequestSigner.UnsignedPayload;
            AuthenticationRequest request = WardenAuthFixture.Request(ProtocolEnum.Rest);
            request.Method = "PUT";
            request.Path = "/v1.0/containers/orders/objects/a%20b";
            request.Host = "api.example.test";
            request.Query = new Dictionary<string, string> { { "z", "1" }, { "a", "x y" } };
            string canonical = RequestSigner.Canonical(request.Method, request.Path, request.Query, request.Host, date, nonce, tenantId, content);
            string signature = RequestSigner.Sign(canonical, credential.SecretKey);
            request.Headers = new Dictionary<string, string>
            {
                { "x-access-key", credential.Credential.AccessKey },
                { "x-signature", signature },
                { "x-date", date },
                { "x-nonce", nonce },
                { "x-tenant-guid", tenantId },
                { "x-content-sha256", content }
            };
            return request;
        }

        private static string NewNonce()
        {
            return Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        }
    }
}
