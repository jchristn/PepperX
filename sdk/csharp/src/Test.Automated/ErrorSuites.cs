namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using Touchstone.Core;

    /// <summary>
    /// Unit tests for error classification: PepperX's own codes, PepperX.Warden's codes, and the status fallback for
    /// codes the SDK does not know. No node is needed.
    /// </summary>
    public static class ErrorSuites
    {
        #region Private-Members

        private const string S = "SdkErrors";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the unit suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(S, "SDK: error classification (unit)", new List<TestCaseDescriptor>
            {
                Unit("PepperXCodes", "PepperX classifications are kept", () =>
                {
                    SdkSuites.AssertEqual(ApiErrorEnum.CommandError, PepperXErrorMap.Classify("CommandError", 400), "CommandError");
                    SdkSuites.AssertEqual(ApiErrorEnum.NotSupportedInMode, PepperXErrorMap.Classify("NotSupportedInMode", 409), "NotSupportedInMode");
                    SdkSuites.AssertEqual(ApiErrorEnum.InternalError, PepperXErrorMap.Classify("InternalError", 500), "InternalError");
                    SdkSuites.AssertEqual(ApiErrorEnum.NotAuthorized, PepperXErrorMap.Classify("NotAuthorized", 401), "NotAuthorized");
                    return Task.CompletedTask;
                }),

                Unit("WardenCodes", "Warden's codes are mapped; AuthorizationDenied at 401 is NotAuthorized", () =>
                {
                    Check("AuthenticationFailed", 401, ApiErrorEnum.NotAuthorized);
                    Check("Unauthorized", 401, ApiErrorEnum.NotAuthorized);
                    Check("AuthorizationDenied", 403, ApiErrorEnum.Forbidden);
                    Check("AuthorizationDenied", 401, ApiErrorEnum.NotAuthorized);
                    Check("AuthorizationFailed", 403, ApiErrorEnum.Forbidden);
                    Check("TenantRequired", 400, ApiErrorEnum.BadRequest);
                    Check("TenantConflict", 400, ApiErrorEnum.BadRequest);
                    Check("ConfirmationRequired", 400, ApiErrorEnum.BadRequest);
                    Check("TooManyContainers", 400, ApiErrorEnum.BadRequest);
                    Check("LengthRequired", 411, ApiErrorEnum.BadRequest);
                    Check("UpgradeRequired", 426, ApiErrorEnum.BadRequest);
                    Check("BackendContainerNotFound", 404, ApiErrorEnum.NotFound);
                    Check("Protected", 409, ApiErrorEnum.Conflict);
                    Check("BuiltIn", 409, ApiErrorEnum.Conflict);
                    Check("TenantHasContainers", 409, ApiErrorEnum.Conflict);
                    Check("IndexInUse", 409, ApiErrorEnum.Conflict);
                    Check("PayloadTooLarge", 413, ApiErrorEnum.TooLarge);
                    Check("TenantNukeIncomplete", 503, ApiErrorEnum.InternalError);
                    Check("BackendUnavailable", 503, ApiErrorEnum.InternalError);
                    Check("BadGateway", 502, ApiErrorEnum.InternalError);
                    SdkSuites.Assert(PepperXErrorMap.WardenErrorTypes.ContainsKey("AuthenticationFailed"), "the table names AuthenticationFailed");
                    return Task.CompletedTask;
                }),

                Unit("StatusFallback", "A missing or unknown code is classified by the HTTP status", () =>
                {
                    int[] statuses = new int[] { 400, 401, 403, 404, 409, 413, 429, 501, 500, 503, 418 };
                    ApiErrorEnum[] expected = new ApiErrorEnum[]
                    {
                        ApiErrorEnum.BadRequest, ApiErrorEnum.NotAuthorized, ApiErrorEnum.Forbidden, ApiErrorEnum.NotFound,
                        ApiErrorEnum.Conflict, ApiErrorEnum.TooLarge, ApiErrorEnum.TooManyRequests, ApiErrorEnum.NotImplemented,
                        ApiErrorEnum.InternalError, ApiErrorEnum.InternalError, ApiErrorEnum.InternalError
                    };
                    for (int i = 0; i < statuses.Length; i++)
                    {
                        Check("SomethingNew", statuses[i], expected[i]);
                        Check(null, statuses[i], expected[i]);
                        SdkSuites.AssertEqual(expected[i], PepperXErrorMap.ForStatus(statuses[i]), "status " + statuses[i]);
                    }

                    Check("", 404, ApiErrorEnum.NotFound);
                    Check("12", 403, ApiErrorEnum.Forbidden);
                    return Task.CompletedTask;
                }),

                Unit("ReadCode", "The code is read from a REST body and from a WebSocket envelope", () =>
                {
                    SdkSuites.AssertEqual("AuthenticationFailed", PepperXErrorMap.ReadCode("{\"error\":\"AuthenticationFailed\",\"message\":\"x\"}"), "camelCase");
                    SdkSuites.AssertEqual("NotSupportedInMode", PepperXErrorMap.ReadCode("{\"Error\":\"NotSupportedInMode\",\"Message\":\"x\"}"), "PascalCase");
                    SdkSuites.AssertEqual("AuthorizationDenied", PepperXErrorMap.ReadCode("{\"RequestId\":\"r\",\"Success\":false,\"StatusCode\":403,\"Error\":{\"Error\":\"AuthorizationDenied\"}}", true), "envelope");
                    SdkSuites.Assert(PepperXErrorMap.ReadCode("not json") == null, "not JSON");
                    SdkSuites.Assert(PepperXErrorMap.ReadCode("") == null, "empty");
                    SdkSuites.Assert(PepperXErrorMap.ReadCode("{\"error\":7}") == null, "not a string");
                    SdkSuites.Assert(PepperXErrorMap.ReadCode("{\"Success\":false}", true) == null, "no error object");
                    return Task.CompletedTask;
                }),

                Unit("RestWarden", "The REST client classifies Warden's camelCase errors", async () =>
                {
                    PepperXException bad = await RestErrorAsync(401, "{\"error\":\"AuthenticationFailed\",\"message\":\"Authentication failed.\",\"requestId\":\"r1\"}").ConfigureAwait(false);
                    SdkSuites.AssertEqual(ApiErrorEnum.NotAuthorized, bad.ErrorType, "AuthenticationFailed");
                    SdkSuites.AssertEqual(401, bad.StatusCode, "status");
                    SdkSuites.AssertEqual("Authentication failed.", bad.Message, "message");
                    PepperXException denied = await RestErrorAsync(403, "{\"error\":\"AuthorizationDenied\",\"message\":\"The request is not permitted.\"}").ConfigureAwait(false);
                    SdkSuites.AssertEqual(ApiErrorEnum.Forbidden, denied.ErrorType, "AuthorizationDenied");
                    PepperXException anonymous = await RestErrorAsync(401, "{\"error\":\"AuthorizationDenied\",\"message\":\"The request is not permitted.\"}").ConfigureAwait(false);
                    SdkSuites.AssertEqual(ApiErrorEnum.NotAuthorized, anonymous.ErrorType, "AuthorizationDenied at 401");
                    PepperXException tenant = await RestErrorAsync(400, "{\"error\":\"TenantRequired\",\"message\":\"x\"}").ConfigureAwait(false);
                    SdkSuites.AssertEqual(ApiErrorEnum.BadRequest, tenant.ErrorType, "TenantRequired");
                }),

                Unit("PreconditionFailed", "412 maps to PreconditionFailedException from the code and from the status alone", async () =>
                {
                    SdkSuites.AssertEqual(ApiErrorEnum.PreconditionFailed, PepperXErrorMap.Classify("PreconditionFailed", 412), "code");
                    SdkSuites.AssertEqual(ApiErrorEnum.PreconditionFailed, PepperXErrorMap.Classify(null, 412), "status");
                    SdkSuites.Assert(PepperXException.Create(ApiErrorEnum.PreconditionFailed, 412, "x") is PreconditionFailedException, "Create");
                    PepperXException coded = await RestErrorAsync(412, "{\"Error\":\"PreconditionFailed\",\"Message\":\"If-Match did not hold.\",\"StatusCode\":412}").ConfigureAwait(false);
                    SdkSuites.Assert(coded is PreconditionFailedException, "typed from the code");
                    SdkSuites.AssertEqual(ApiErrorEnum.PreconditionFailed, coded.ErrorType, "classification");
                    SdkSuites.AssertEqual(412, coded.StatusCode, "status");
                    SdkSuites.AssertEqual("If-Match did not hold.", coded.Message, "message");
                    PepperXException bare = await RestErrorAsync(412, "").ConfigureAwait(false);
                    SdkSuites.Assert(bare is PreconditionFailedException, "typed from the status alone (a HEAD 412 has no body)");
                }),

                Unit("RestFallback", "The REST client keeps PepperX's errors and falls back to the status", async () =>
                {
                    PepperXException mode = await RestErrorAsync(409, "{\"Error\":\"NotSupportedInMode\",\"Message\":\"No backups in Memory mode.\"}").ConfigureAwait(false);
                    SdkSuites.Assert(mode is NotSupportedInModeException, "NotSupportedInMode subclass");
                    SdkSuites.AssertEqual(ApiErrorEnum.Forbidden, (await RestErrorAsync(403, "{\"error\":\"SomethingNew\",\"message\":\"x\"}").ConfigureAwait(false)).ErrorType, "unknown code");
                    SdkSuites.AssertEqual(ApiErrorEnum.NotAuthorized, (await RestErrorAsync(401, "").ConfigureAwait(false)).ErrorType, "no body");
                    SdkSuites.AssertEqual(ApiErrorEnum.TooManyRequests, (await RestErrorAsync(429, "not json").ConfigureAwait(false)).ErrorType, "not JSON");
                    SdkSuites.AssertEqual(ApiErrorEnum.InternalError, (await RestErrorAsync(500, "").ConfigureAwait(false)).ErrorType, "500");
                })
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Unit(string caseId, string displayName, Func<Task> body)
        {
            return new TestCaseDescriptor(S, caseId, displayName, _ => body());
        }

        private static void Check(string? code, int status, ApiErrorEnum expected)
        {
            SdkSuites.AssertEqual(expected, PepperXErrorMap.Classify(code, status), (code ?? "null") + " at " + status);
        }

        private static async Task<PepperXException> RestErrorAsync(int status, string body)
        {
            using (HttpClient http = new HttpClient(new CannedResponseHandler(status, body)))
            using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http))
            {
                try
                {
                    await client.EnumerateContainersAsync().ConfigureAwait(false);
                }
                catch (PepperXException ex)
                {
                    return ex;
                }
            }

            throw new Exception("Assertion failed: status " + status + " must throw");
        }

        #endregion
    }
}
