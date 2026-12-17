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
        /// Bind every column of a record as a parameter. Calls <see cref="Fit"/> first.
        /// </summary>
        /// <param name="statement">Statement.</param>
        /// <param name="obj">Record.</param>
        /// <returns>The statement.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static SqlStatement Bind(SqlStatement statement, AuditRecord obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            Fit(obj);
            return statement
                .With("guid", obj.Id)
                .With("eventtype", obj.EventType)
                .With("requestid", obj.RequestId)
                .With("correlationid", obj.CorrelationId)
                .With("traceid", obj.TraceId)
                .With("protocol", obj.Protocol)
                .With("authscheme", obj.AuthScheme)
                .With("principaltype", obj.PrincipalType)
                .With("principalguid", obj.PrincipalId)
                .With("sessionguid", obj.SessionId)
                .With("tenantguid", obj.TenantId)
                .With("resourceguid", obj.ResourceId)
                .With("userguid", obj.UserId)
                .With("credentialguid", obj.CredentialId)
                .With("requesttype", obj.RequestType)
                .With("httpmethod", obj.HttpMethod)
                .With("urlpath", obj.UrlPath)
                .With("sourceip", obj.SourceIp)
                .With("authenticationresult", obj.AuthenticationResult)
                .With("authorizationresult", obj.AuthorizationResult)
                .With("denialreason", obj.DenialReason)
                .With("bypassreason", obj.BypassReason)
                .With("requiredpermission", obj.RequiredPermission)
                .With("resourcetype", obj.ResourceType)
                .With("statuscode", obj.StatusCode)
                .With("statusdescription", obj.StatusDescription)
                .With("details", obj.Details)
                .With("active", true)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.CreatedUtc);
        }

        /// <summary>
        /// Make every text of a record fit its column (<see cref="Clip"/>).
        /// </summary>
        /// <param name="record">Record.</param>
        /// <returns>Characters of all texts together.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="record"/> is null.</exception>
        public static int Fit(AuditRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);
            int length = 0;
            record.RequestId = Clip(record.RequestId, 64);
            length += record.RequestId?.Length ?? 0;
            record.CorrelationId = Clip(record.CorrelationId, 128);
            length += record.CorrelationId?.Length ?? 0;
            record.TraceId = Clip(record.TraceId, 64);
            length += record.TraceId?.Length ?? 0;
            record.PrincipalId = Clip(record.PrincipalId, 64);
            length += record.PrincipalId?.Length ?? 0;
            record.SessionId = Clip(record.SessionId, 64);
            length += record.SessionId?.Length ?? 0;
            record.TenantId = Clip(record.TenantId, 64);
            length += record.TenantId?.Length ?? 0;
            record.ResourceId = Clip(record.ResourceId, 64);
            length += record.ResourceId?.Length ?? 0;
            record.UserId = Clip(record.UserId, 64);
            length += record.UserId?.Length ?? 0;
            record.CredentialId = Clip(record.CredentialId, 64);
            length += record.CredentialId?.Length ?? 0;
            record.RequestType = Clip(record.RequestType, 64);
            length += record.RequestType?.Length ?? 0;
            record.HttpMethod = Clip(record.HttpMethod, 16);
            length += record.HttpMethod?.Length ?? 0;
            record.UrlPath = Clip(record.UrlPath, 2048);
            length += record.UrlPath?.Length ?? 0;
            record.SourceIp = Clip(record.SourceIp, 64);
            length += record.SourceIp?.Length ?? 0;
            record.DenialReason = Clip(record.DenialReason, 1024);
            length += record.DenialReason?.Length ?? 0;
            record.BypassReason = Clip(record.BypassReason, 1024);
            length += record.BypassReason?.Length ?? 0;
            record.RequiredPermission = Clip(record.RequiredPermission, 64);
            length += record.RequiredPermission?.Length ?? 0;
            record.ResourceType = Clip(record.ResourceType, 64);
            length += record.ResourceType?.Length ?? 0;
            record.StatusDescription = Clip(record.StatusDescription, 256);
            length += record.StatusDescription?.Length ?? 0;
            record.Details = Clip(record.Details, AuditRecord.MaxDetailsLength);
            length += record.Details?.Length ?? 0;
            return length;
        }

        /// <summary>
        /// Cut text to a column length, and replace what a database may refuse: NUL characters and halves of surrogate
        /// pairs become U+FFFD.
        /// </summary>
        /// <param name="value">Text, or null.</param>
        /// <param name="max">Column length.</param>
        /// <returns>The text, or null.</returns>
        public static string? Clip(string? value, int max)
        {
            if (value == null) return null;
            int length = Math.Min(value.Length, max);
            int bad = FirstBad(value, 0, length);
            if (bad == length) return length == value.Length ? value : value.Substring(0, length);
            char[] clean = value.ToCharArray(0, length);
            while (bad < length)
            {
                clean[bad] = '\uFFFD';
                bad = FirstBad(value, bad + 1, length);
            }

            return new string(clean);
        }

        private static int FirstBad(string value, int start, int end)
        {
            for (int i = start; i < end; i++)
            {
                char c = value[i];
                if (c == '\0') return i;
                if (!Char.IsSurrogate(c)) continue;
                if (!Char.IsHighSurrogate(c) || i + 1 >= end || !Char.IsLowSurrogate(value[i + 1])) return i;
                i++;
            }

            return end;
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
