namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Finds the one scheme a request presents (W4.2, <c>AUTHENTICATION.md</c>): <c>Authorization: Bearer</c> and
    /// <c>x-token</c> must match if both are sent; <c>x-access-key</c> pairs with exactly one of <c>x-secret-key</c> or
    /// <c>x-signature</c>; <c>x-email</c> and <c>x-password</c> are accepted only on <c>POST /v1.0/token</c>;
    /// <c>x-api-key</c> only on the management port. Anything else ambiguous is an error. Thread-safe.
    /// </summary>
    public static class SchemeDetector
    {
        /// <summary>
        /// Detect the scheme.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The presented credentials; <see cref="PresentedCredentials.Error"/> is set for a 400.</returns>
        public static PresentedCredentials Detect(AuthenticationRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            PresentedCredentials found = new PresentedCredentials();

            string? bearer = null;
            string? authorization = request.Header("Authorization");
            if (authorization != null)
            {
                if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return Fail(found, "Only Bearer tokens are accepted in the Authorization header.");
                bearer = authorization.Substring(7).Trim();
                if (bearer.Length == 0) return Fail(found, "The bearer token is empty.");
            }

            string? xToken = request.Header("x-token");
            string? email = request.Header("x-email");
            string? password = request.Header("x-password");
            string? accessKey = request.Header("x-access-key");
            string? secretKey = request.Header("x-secret-key");
            string? signature = request.Header("x-signature");
            string? apiKey = request.Header("x-api-key");

            List<AuthSchemeEnum> schemes = new List<AuthSchemeEnum>();
            if (bearer != null || xToken != null)
            {
                if (bearer != null && xToken != null && !String.Equals(bearer, xToken, StringComparison.Ordinal)) return Fail(found, "Authorization and x-token carry different tokens.");
                found.Token = bearer ?? xToken;
                schemes.Add(bearer != null ? AuthSchemeEnum.BearerToken : AuthSchemeEnum.XToken);
            }

            if (email != null || password != null)
            {
                if (email == null || password == null) return Fail(found, "x-email and x-password are sent together.");
                if (!request.IsTokenIssue) return Fail(found, "x-email and x-password are accepted only by POST /v1.0/token.");
                found.Email = email;
                found.Password = password;
                schemes.Add(AuthSchemeEnum.PasswordHeaders);
            }

            if (accessKey != null || secretKey != null || signature != null)
            {
                if (accessKey == null) return Fail(found, "x-secret-key and x-signature need x-access-key.");
                if ((secretKey == null) == (signature == null)) return Fail(found, "x-access-key pairs with exactly one of x-secret-key or x-signature.");
                found.AccessKey = accessKey;
                found.SecretKey = secretKey;
                found.Signature = signature;
                schemes.Add(secretKey != null ? AuthSchemeEnum.AccessKeySecret : AuthSchemeEnum.AccessKeySignature);
            }

            if (apiKey != null)
            {
                if (request.Protocol != ProtocolEnum.Management) return Fail(found, "x-api-key is accepted only on the management port.");
                found.ApiKey = apiKey;
                schemes.Add(AuthSchemeEnum.AdminApiKey);
            }

            if (schemes.Count > 1) return Fail(found, "More than one authentication scheme was presented.");
            if (schemes.Count == 1) found.Scheme = schemes[0];
            return found;
        }

        private static PresentedCredentials Fail(PresentedCredentials found, string error)
        {
            found.Error = error;
            found.Scheme = null;
            return found;
        }
    }
}
