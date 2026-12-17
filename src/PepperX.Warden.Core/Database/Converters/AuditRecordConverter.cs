namespace PepperX.Warden.Core.Database.Converters
{
    using System;
    using System.Data;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Maps <c>auditrecords</c> rows to <see cref="AuditRecord"/> and binds its columns as statement parameters (named
    /// after the columns). Text is cut to its column length when bound. Provider-neutral. Thread-safe.
    /// </summary>
    public static class AuditRecordConverter
    {
        /// <summary>
        /// Map a row.
        /// </summary>
        /// <param name="row">Row with every column.</param>
        /// <returns>The record. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="row"/> is null.</exception>
        public static AuditRecord FromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            AuditRecord obj = new AuditRecord();
            obj.Id = RowReader.GetRequiredString(row, "guid");
            obj.EventType = ParseOr(RowReader.GetString(row, "eventtype"), AuditEventTypeEnum.AuthFailure);
            obj.RequestId = RowReader.GetString(row, "requestid");
            obj.CorrelationId = RowReader.GetString(row, "correlationid");
            obj.TraceId = RowReader.GetString(row, "traceid");
            obj.Protocol = ParseNullable<ProtocolEnum>(RowReader.GetString(row, "protocol"));
            obj.AuthScheme = ParseNullable<AuthSchemeEnum>(RowReader.GetString(row, "authscheme"));
            obj.PrincipalType = ParseNullable<PrincipalTypeEnum>(RowReader.GetString(row, "principaltype"));
            obj.PrincipalId = RowReader.GetString(row, "principalguid");
            obj.SessionId = RowReader.GetString(row, "sessionguid");
            obj.TenantId = RowReader.GetString(row, "tenantguid");
            obj.ResourceId = RowReader.GetString(row, "resourceguid");
            obj.UserId = RowReader.GetString(row, "userguid");
            obj.CredentialId = RowReader.GetString(row, "credentialguid");
            obj.RequestType = RowReader.GetString(row, "requesttype");
            obj.HttpMethod = RowReader.GetString(row, "httpmethod");
            obj.UrlPath = RowReader.GetString(row, "urlpath");
            obj.SourceIp = RowReader.GetString(row, "sourceip");
            obj.AuthenticationResult = ParseNullable<AuthenticationResultEnum>(RowReader.GetString(row, "authenticationresult"));
            obj.AuthorizationResult = ParseNullable<AuthorizationResultEnum>(RowReader.GetString(row, "authorizationresult"));
            obj.DenialReason = RowReader.GetString(row, "denialreason");
            obj.BypassReason = RowReader.GetString(row, "bypassreason");
            obj.RequiredPermission = RowReader.GetString(row, "requiredpermission");
            obj.ResourceType = RowReader.GetString(row, "resourcetype");
            obj.StatusCode = row["statuscode"] == DBNull.Value ? null : RowReader.GetInt32(row, "statuscode");
            obj.StatusDescription = RowReader.GetString(row, "statusdescription");
            obj.Details = RowReader.GetString(row, "details");
            obj.Active = RowReader.GetBoolean(row, "active");
            obj.CreatedUtc = RowReader.GetDateTime(row, "createdutc");
            obj.LastUpdateUtc = RowReader.GetDateTime(row, "lastupdateutc");
            return obj;
        }

        /// <summary>
        /// Bind every column of a record as a parameter.
        /// </summary>
        /// <param name="statement">Statement.</param>
        /// <param name="obj">Record.</param>
        /// <returns>The statement.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static SqlStatement Bind(SqlStatement statement, AuditRecord obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("guid", obj.Id)
                .With("eventtype", obj.EventType)
                .With("requestid", Clip(obj.RequestId, 64))
                .With("correlationid", Clip(obj.CorrelationId, 128))
                .With("traceid", Clip(obj.TraceId, 64))
                .With("protocol", obj.Protocol)
                .With("authscheme", obj.AuthScheme)
                .With("principaltype", obj.PrincipalType)
                .With("principalguid", Clip(obj.PrincipalId, 64))
                .With("sessionguid", Clip(obj.SessionId, 64))
                .With("tenantguid", Clip(obj.TenantId, 64))
                .With("resourceguid", Clip(obj.ResourceId, 64))
                .With("userguid", Clip(obj.UserId, 64))
                .With("credentialguid", Clip(obj.CredentialId, 64))
                .With("requesttype", Clip(obj.RequestType, 64))
                .With("httpmethod", Clip(obj.HttpMethod, 16))
                .With("urlpath", Clip(obj.UrlPath, 2048))
                .With("sourceip", Clip(obj.SourceIp, 64))
                .With("authenticationresult", obj.AuthenticationResult)
                .With("authorizationresult", obj.AuthorizationResult)
                .With("denialreason", Clip(obj.DenialReason, 1024))
                .With("bypassreason", Clip(obj.BypassReason, 1024))
                .With("requiredpermission", Clip(obj.RequiredPermission, 64))
                .With("resourcetype", Clip(obj.ResourceType, 64))
                .With("statuscode", obj.StatusCode)
                .With("statusdescription", Clip(obj.StatusDescription, 256))
                .With("details", Clip(obj.Details, AuditRecord.MaxDetailsLength))
                .With("active", true)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.CreatedUtc);
        }

        /// <summary>
        /// Cut text to a column length.
        /// </summary>
        /// <param name="value">Text, or null.</param>
        /// <param name="max">Column length.</param>
        /// <returns>The text, cut to <paramref name="max"/> characters, or null.</returns>
        public static string? Clip(string? value, int max)
        {
            if (value == null || value.Length <= max) return value;
            return value.Substring(0, max);
        }

        private static AuditEventTypeEnum ParseOr(string? value, AuditEventTypeEnum fallback)
        {
            AuditEventTypeEnum parsed;
            if (!String.IsNullOrEmpty(value) && Enum.TryParse(value, true, out parsed)) return parsed;
            return fallback;
        }

        private static T? ParseNullable<T>(string? value) where T : struct, Enum
        {
            T parsed;
            if (!String.IsNullOrEmpty(value) && Enum.TryParse(value, true, out parsed)) return parsed;
            return null;
        }
    }
}
