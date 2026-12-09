namespace PepperX.Warden.Core.Database.Converters
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Globalization;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Maps <c>requesthistory</c> rows (and their <c>requesthistoryheaders</c> rows) to <see cref="RequestHistoryEntry"/>
    /// and binds them as statement parameters. Header rows carry a direction: <c>Request</c>, <c>Response</c>, or
    /// <c>Session</c> (a TCP connection's command and denial counts). Provider-neutral. Thread-safe.
    /// </summary>
    public static class RequestHistoryConverter
    {
        /// <summary>
        /// Direction of a request header row.
        /// </summary>
        public const string RequestDirection = "Request";

        /// <summary>
        /// Direction of a response header row.
        /// </summary>
        public const string ResponseDirection = "Response";

        /// <summary>
        /// Direction of a TCP connection's counter rows.
        /// </summary>
        public const string SessionDirection = "Session";

        /// <summary>
        /// Most header rows stored per direction: 128. Further headers are dropped.
        /// </summary>
        public const int MaxHeadersPerDirection = 128;

        /// <summary>
        /// Map a row. Body columns are optional: enumeration selects without them.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <returns>The entry, without headers. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="row"/> is null.</exception>
        public static RequestHistoryEntry FromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            RequestHistoryEntry obj = new RequestHistoryEntry();
            obj.Id = RowReader.GetRequiredString(row, "guid");
            obj.TenantId = RowReader.GetString(row, "tenantguid");
            obj.UserId = RowReader.GetString(row, "userguid");
            obj.PrincipalName = RowReader.GetString(row, "principalname");
            ProtocolEnum protocol;
            obj.Protocol = Enum.TryParse(RowReader.GetString(row, "protocol"), true, out protocol) ? protocol : ProtocolEnum.Management;
            obj.Method = RowReader.GetRequiredString(row, "method");
            obj.Path = RowReader.GetRequiredString(row, "path");
            obj.Url = RowReader.GetRequiredString(row, "url");
            obj.StatusCode = RowReader.GetInt32(row, "statuscode");
            obj.DurationMs = RowReader.GetDouble(row, "durationms");
            obj.SourceIp = RowReader.GetString(row, "sourceip");
            if (row.Table.Columns.Contains("requestbody")) obj.RequestBody = RowReader.GetString(row, "requestbody");
            obj.RequestBodyBytes = RowReader.GetInt64(row, "requestbodybytes");
            obj.RequestBodyTruncated = RowReader.GetBoolean(row, "requestbodytruncated");
            if (row.Table.Columns.Contains("responsebody")) obj.ResponseBody = RowReader.GetString(row, "responsebody");
            obj.ResponseBodyBytes = RowReader.GetInt64(row, "responsebodybytes");
            obj.ResponseBodyTruncated = RowReader.GetBoolean(row, "responsebodytruncated");
            obj.CompletedUtc = RowReader.GetNullableDateTime(row, "completedutc");
            obj.CreatedUtc = RowReader.GetDateTime(row, "createdutc");
            return obj;
        }

        /// <summary>
        /// Add header rows (<c>direction</c>, <c>name</c>, <c>value</c>) to an entry.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <param name="headers">Header rows.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static void ApplyHeaders(RequestHistoryEntry entry, DataTable headers)
        {
            ArgumentNullException.ThrowIfNull(entry);
            ArgumentNullException.ThrowIfNull(headers);
            foreach (DataRow row in headers.Rows)
            {
                string direction = RowReader.GetRequiredString(row, "direction");
                string name = RowReader.GetRequiredString(row, "name");
                string value = RowReader.GetString(row, "value") ?? String.Empty;
                if (String.Equals(direction, RequestDirection, StringComparison.Ordinal)) entry.RequestHeaders[name] = value;
                else if (String.Equals(direction, ResponseDirection, StringComparison.Ordinal)) entry.ResponseHeaders[name] = value;
                else if (String.Equals(direction, SessionDirection, StringComparison.Ordinal))
                {
                    long count;
                    if (!Int64.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out count)) continue;
                    if (name == "commands") entry.SessionCommands = count;
                    else if (name == "denials") entry.SessionDenials = count;
                }
            }
        }

        /// <summary>
        /// Bind every column of an entry as a parameter.
        /// </summary>
        /// <param name="statement">Statement.</param>
        /// <param name="obj">Entry.</param>
        /// <returns>The statement.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static SqlStatement Bind(SqlStatement statement, RequestHistoryEntry obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("guid", obj.Id)
                .With("tenantguid", AuditRecordConverter.Clip(obj.TenantId, 64))
                .With("userguid", AuditRecordConverter.Clip(obj.UserId, 64))
                .With("principalname", AuditRecordConverter.Clip(obj.PrincipalName, 256))
                .With("protocol", obj.Protocol)
                .With("method", AuditRecordConverter.Clip(obj.Method ?? String.Empty, 16))
                .With("path", AuditRecordConverter.Clip(obj.Path ?? String.Empty, 2048))
                .With("url", obj.Url ?? String.Empty)
                .With("statuscode", obj.StatusCode)
                .With("durationms", obj.DurationMs)
                .With("sourceip", AuditRecordConverter.Clip(obj.SourceIp, 64))
                .With("requestbody", obj.RequestBody)
                .With("requestbodybytes", obj.RequestBodyBytes)
                .With("requestbodytruncated", obj.RequestBodyTruncated)
                .With("responsebody", obj.ResponseBody)
                .With("responsebodybytes", obj.ResponseBodyBytes)
                .With("responsebodytruncated", obj.ResponseBodyTruncated)
                .With("completedutc", obj.CompletedUtc)
                .With("active", true)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.CompletedUtc ?? obj.CreatedUtc);
        }

        /// <summary>
        /// Build the header row inserts of an entry.
        /// </summary>
        /// <param name="insertSql">The provider's header insert statement.</param>
        /// <param name="obj">Entry.</param>
        /// <returns>One statement per header row. Never null.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static List<SqlStatement> HeaderStatements(string insertSql, RequestHistoryEntry obj)
        {
            ArgumentNullException.ThrowIfNull(insertSql);
            ArgumentNullException.ThrowIfNull(obj);
            List<SqlStatement> statements = new List<SqlStatement>();
            AddHeaders(statements, insertSql, obj, RequestDirection, obj.RequestHeaders);
            AddHeaders(statements, insertSql, obj, ResponseDirection, obj.ResponseHeaders);
            if (obj.SessionCommands != null) statements.Add(Header(insertSql, obj, SessionDirection, "commands", obj.SessionCommands.Value.ToString(CultureInfo.InvariantCulture)));
            if (obj.SessionDenials != null) statements.Add(Header(insertSql, obj, SessionDirection, "denials", obj.SessionDenials.Value.ToString(CultureInfo.InvariantCulture)));
            return statements;
        }

        private static void AddHeaders(List<SqlStatement> statements, string insertSql, RequestHistoryEntry obj, string direction, Dictionary<string, string> headers)
        {
            int count = 0;
            foreach (KeyValuePair<string, string> header in headers)
            {
                if (String.IsNullOrEmpty(header.Key)) continue;
                if (count++ >= MaxHeadersPerDirection) break;
                statements.Add(Header(insertSql, obj, direction, header.Key, header.Value));
            }
        }

        private static SqlStatement Header(string insertSql, RequestHistoryEntry obj, string direction, string name, string? value)
        {
            return new SqlStatement(insertSql)
                .With("requestguid", obj.Id)
                .With("tenantguid", AuditRecordConverter.Clip(obj.TenantId, 64))
                .With("direction", direction)
                .With("name", AuditRecordConverter.Clip(name, 256))
                .With("value", value)
                .With("createdutc", obj.CreatedUtc);
        }
    }
}
