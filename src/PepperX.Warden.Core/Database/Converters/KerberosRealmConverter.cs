namespace PepperX.Warden.Core.Database.Converters
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Text.Json;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Maps <c>kerberosrealms</c> and <c>kerberosprincipalmaps</c> rows. The KDC list and the keytab's entry summary are
    /// stored as JSON text.
    /// </summary>
    public static class KerberosRealmConverter
    {
        /// <summary>
        /// Read a realm row.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <returns>The realm.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="row"/> is null.</exception>
        public static KerberosRealm FromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            KerberosRealm obj = new KerberosRealm();
            obj.Id = RowReader.GetRequiredString(row, "guid");
            obj.TenantId = RowReader.GetRequiredString(row, "tenantguid");
            obj.Realm = RowReader.GetRequiredString(row, "realm");
            obj.Kdcs = ReadJson<List<string>>(RowReader.GetString(row, "kdcs")) ?? new List<string>();
            obj.MappingRule = Enum.Parse<PrincipalMappingRuleEnum>(RowReader.GetRequiredString(row, "mappingrule"), true);
            obj.MappingDomain = RowReader.GetString(row, "mappingdomain");
            obj.KeytabEncrypted = RowReader.GetString(row, "keytabencrypted");
            obj.KeytabEntries = ReadJson<List<KerberosKeytabEntry>>(RowReader.GetString(row, "keytabentries")) ?? new List<KerberosKeytabEntry>();
            obj.KeytabUploadedUtc = RowReader.GetNullableDateTime(row, "keytabuploadedutc");
            obj.Active = RowReader.GetBoolean(row, "active");
            obj.CreatedUtc = RowReader.GetDateTime(row, "createdutc");
            obj.LastUpdateUtc = RowReader.GetDateTime(row, "lastupdateutc");
            return obj;
        }

        /// <summary>
        /// Bind every realm column.
        /// </summary>
        /// <param name="statement">Statement.</param>
        /// <param name="obj">Realm.</param>
        /// <returns>The same statement.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static SqlStatement Bind(SqlStatement statement, KerberosRealm obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("guid", obj.Id)
                .With("tenantguid", obj.TenantId)
                .With("realm", obj.Realm)
                .With("kdcs", JsonSerializer.Serialize(obj.Kdcs))
                .With("mappingrule", obj.MappingRule.ToString())
                .With("mappingdomain", obj.MappingDomain)
                .With("keytabencrypted", obj.KeytabEncrypted)
                .With("keytabentries", JsonSerializer.Serialize(obj.KeytabEntries))
                .With("keytabuploadedutc", obj.KeytabUploadedUtc)
                .With("active", obj.Active)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.LastUpdateUtc);
        }

        /// <summary>
        /// Read a mapping row.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <returns>The mapping.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="row"/> is null.</exception>
        public static KerberosPrincipalMap MapFromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            KerberosPrincipalMap obj = new KerberosPrincipalMap();
            obj.Id = RowReader.GetRequiredString(row, "guid");
            obj.TenantId = RowReader.GetRequiredString(row, "tenantguid");
            obj.RealmId = RowReader.GetRequiredString(row, "realmguid");
            obj.Principal = RowReader.GetRequiredString(row, "principal");
            obj.UserId = RowReader.GetRequiredString(row, "userguid");
            obj.CreatedUtc = RowReader.GetDateTime(row, "createdutc");
            obj.LastUpdateUtc = RowReader.GetDateTime(row, "lastupdateutc");
            return obj;
        }

        /// <summary>
        /// Bind every mapping column.
        /// </summary>
        /// <param name="statement">Statement.</param>
        /// <param name="obj">Mapping.</param>
        /// <returns>The same statement.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static SqlStatement BindMap(SqlStatement statement, KerberosPrincipalMap obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("guid", obj.Id)
                .With("tenantguid", obj.TenantId)
                .With("realmguid", obj.RealmId)
                .With("principal", obj.Principal)
                .With("userguid", obj.UserId)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.LastUpdateUtc);
        }

        private static T? ReadJson<T>(string? text) where T : class
        {
            if (String.IsNullOrWhiteSpace(text)) return null;
            try
            {
                return JsonSerializer.Deserialize<T>(text);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
