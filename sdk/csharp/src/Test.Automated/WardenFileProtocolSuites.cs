namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;
    using PepperX.Sdk.Warden;
    using Touchstone.Core;

    /// <summary>
    /// Unit tests for the NFS-through-Warden and SMB-through-Warden management calls of <see cref="WardenManagementClient"/>: tenant file-protocol
    /// settings, client certificates on credentials, Kerberos realms with keytabs and principal mappings, POSIX ids on
    /// users and credentials, the new enum members, and the files and NFS listener settings. A recording HTTP handler
    /// checks each request line and body and answers with canned JSON.
    /// </summary>
    public static class WardenFileProtocolSuites
    {
        #region Private-Members

        private const string U = "SdkWardenFileProtocolsUnit";
        private const string BaseUrl = "http://127.0.0.1:1";
        private const string TenantId = "ten_1";
        private const string TenantPath = "/v1.0/tenants/ten_1";
        private const int Ok = 200;
        private const int Created = 201;
        private const int NoContent = 204;
        private const int NotFound = 404;
        private const int Conflict = 409;
        private const long PosixUid = 100001;
        private const long PosixGid = 100000;
        private const int NfsPort = 2049;
        private const int PageSize = 10;
        private const int KeyVersion = 3;
        private const int Aes256 = 18;

        private const string FileProtocolsJson = "{\"tenantId\":\"ten_1\",\"nfs\":{\"enabled\":true,\"tls\":\"allowed\",\"kerberos\":\"required\",\"kerberosMinimumFlavor\":\"krb5i\",\"kerberosFlavors\":[\"krb5i\",\"krb5p\"]},\"smb\":{\"enabled\":true,\"accessKey\":true,\"password\":false,\"kerberos\":false,\"encryption\":\"preferred\"},\"system\":{\"smbListening\":true,\"allowedSmbMethods\":[\"accessKey\",\"password\",\"kerberos\"],\"smbKerberosAvailable\":true,\"smbHostnames\":[\"files.example.com\"],\"smbPort\":445,\"smbMinDialect\":\"2.0.2\",\"nfsListening\":true,\"allowedNfsMethods\":[\"tls\",\"kerberos\"],\"nfsHostnames\":[\"nfs.example.com\"],\"nfsPort\":2049},\"createdUtc\":\"2026-01-02T03:04:05Z\",\"lastUpdateUtc\":\"2026-01-03T03:04:05Z\"}";

        private const string CertificateJson = "{\"id\":\"ccr_1\",\"tenantId\":\"ten_1\",\"credentialId\":\"cred 1\",\"userId\":\"usr_1\",\"name\":\"laptop\",\"thumbprint\":\"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef\",\"subject\":\"CN=laptop\",\"issuer\":\"CN=ca\",\"serialNumber\":\"01AF\",\"notBeforeUtc\":\"2026-01-01T00:00:00Z\",\"notAfterUtc\":\"2027-01-01T00:00:00Z\",\"certificatePem\":\"-----BEGIN CERTIFICATE-----\\nMIIB\\n-----END CERTIFICATE-----\\n\",\"active\":true,\"lastUsedUtc\":null,\"createdUtc\":\"2026-01-02T00:00:00Z\",\"lastUpdateUtc\":\"2026-01-02T00:00:00Z\"}";

        private const string RealmJson = "{\"id\":\"krb_1\",\"tenantId\":\"ten_1\",\"realm\":\"CORP.EXAMPLE\",\"kdcs\":[\"kdc1.corp.example\",\"kdc2.corp.example:88\"],\"mappingRule\":\"nameAtDomain\",\"mappingDomain\":\"corp.example\",\"hasKeytab\":true,\"keytabEntries\":[{\"principal\":\"nfs/nfs.example.com@CORP.EXAMPLE\",\"keyVersion\":3,\"encryptionType\":18,\"encryptionTypeName\":\"aes256-cts-hmac-sha1-96\",\"supported\":true}],\"keytabUploadedUtc\":\"2026-01-04T00:00:00Z\",\"active\":true,\"createdUtc\":\"2026-01-02T00:00:00Z\",\"lastUpdateUtc\":\"2026-01-04T00:00:00Z\"}";

        private const string PrincipalJson = "{\"id\":\"kpm_1\",\"tenantId\":\"ten_1\",\"realmId\":\"krb_1\",\"principal\":\"alice\",\"userId\":\"usr_1\",\"createdUtc\":\"2026-01-02T00:00:00Z\",\"lastUpdateUtc\":\"2026-01-02T00:00:00Z\"}";

        private const string NotFoundJson = "{\"error\":\"NotFound\",\"message\":\"Not found.\"}";
        private const string ConflictJson = "{\"error\":\"Conflict\",\"message\":\"A certificate with this thumbprint is registered.\"}";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the unit suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(U, "SDK: Warden file protocols (unit)", new List<TestCaseDescriptor>
            {
                Unit("FileProtocolsRead", "FileProtocols.ReadAsync GETs the tenant's settings and maps NFS, flavors, and system limits", FileProtocolsReadAsync),
                Unit("FileProtocolsUpdate", "FileProtocols.UpdateAsync PUTs only the fields set, enums camelCase", FileProtocolsUpdateAsync),
                Unit("FileProtocolsConnect", "FileProtocols.ReadConnectAsync GETs what connecting needs", FileProtocolsConnectAsync),
                Unit("ContainerFileAccess", "Containers.SetFileAccessAsync PUTs only the fields set and maps the container's file access", ContainerFileAccessAsync),
                Unit("Certificates", "Client certificates: list, enumerate, register, read, read missing, update, delete under an escaped credential", CertificatesAsync),
                Unit("CertificatesAll", "Certificates AllAsync follows continuation tokens", CertificatesAllAsync),
                Unit("CertificateConflict", "A duplicate thumbprint is a WardenException with 409 Conflict", CertificateConflictAsync),
                Unit("KerberosRealms", "Kerberos realms: list, enumerate, create, read, update, delete with keytab entries mapped", KerberosRealmsAsync),
                Unit("Keytab", "UploadKeytabAsync sends bytes as keytabBase64; the base64 overload sends text as is; RemoveKeytabAsync DELETEs", KeytabAsync),
                Unit("Principals", "Principal mappings: list, enumerate, create, read, delete under the realm", PrincipalsAsync),
                Unit("PosixIds", "posixUid and posixGid round trip on users and credentials and travel on their requests", PosixIdsAsync),
                Unit("SmbPassword", "SetSmbPasswordAsync PUTs the password under the escaped user; RemoveSmbPasswordAsync DELETEs; the answer says when it was set", SmbPasswordAsync),
                Unit("SmbListener", "SMB listener settings: typed read, and an update sends only the fields set under dataPlane.smb", SmbListenerAsync),
                Unit("Enums", "New audit event types, protocol nfs, and auth schemes clientCertificate and kerberos read and write camelCase", EnumsAsync),
                Unit("Settings", "Files and NFS listener settings: typed reads, and updates send only the fields set under files and dataPlane.nfs", SettingsAsync)
            });
        }

        #endregion

        #region Private-Methods-Helpers

        private static TestCaseDescriptor Unit(string caseId, string displayName, Func<Task> body)
        {
            return new TestCaseDescriptor(U, caseId, displayName, _ => body());
        }

        private static WardenManagementClient Client(RecordingHandler handler)
        {
            return new WardenManagementClient(BaseUrl, new HttpClient(handler));
        }

        private static string Page(string objectJson, string? continuationToken)
        {
            string token = continuationToken == null ? "null" : "\"" + continuationToken + "\"";
            string end = continuationToken == null ? "true" : "false";
            return "{\"success\":true,\"maxResults\":10,\"continuationToken\":" + token + ",\"endOfResults\":" + end + ",\"totalRecords\":1,\"objects\":[" + objectJson + "]}";
        }

        private static void CheckBody(string expected, JsonNode? actual, string what)
        {
            JsonNode? expectedNode = JsonNode.Parse(expected);
            SdkSuites.Assert(JsonNode.DeepEquals(expectedNode, actual), what + ": expected " + expected + ", got " + actual?.ToJsonString());
        }

        private static DateTime Utc(string text)
        {
            return DateTime.Parse(text).ToUniversalTime();
        }

        private static async Task<T> ExpectAsync<T>(Func<Task> action, string what) where T : Exception
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (T ex)
            {
                return ex;
            }

            throw new Exception("expected " + typeof(T).Name + ": " + what);
        }

        #endregion

        #region Private-Methods-Cases

        private static async Task FileProtocolsReadAsync()
        {
            RecordingHandler handler = new RecordingHandler(_ => Ok, _ => FileProtocolsJson);
            using (WardenManagementClient client = Client(handler))
            {
                WardenTenantFileProtocols settings = await client.Tenant(TenantId).FileProtocols.ReadAsync().ConfigureAwait(false);
                SdkSuites.AssertEqual("GET " + TenantPath + "/file-protocols", handler.Lines[0], "request line");
                SdkSuites.Assert(handler.Bodies[0] == null, "no body");
                SdkSuites.AssertEqual(TenantId, settings.TenantId, "tenant");
                SdkSuites.Assert(settings.Nfs.Enabled, "enabled");
                SdkSuites.AssertEqual(WardenFileAuthModeEnum.Allowed, settings.Nfs.Tls, "tls");
                SdkSuites.AssertEqual(WardenFileAuthModeEnum.Required, settings.Nfs.Kerberos, "kerberos");
                SdkSuites.AssertEqual(WardenKerberosFlavorEnum.Krb5i, settings.Nfs.KerberosMinimumFlavor, "minimum flavor");
                SdkSuites.AssertEqual("Krb5i,Krb5p", String.Join(",", settings.Nfs.KerberosFlavors), "flavors");
                SdkSuites.Assert(settings.System != null, "system limits");
                SdkSuites.Assert(settings.System!.NfsListening, "listening");
                SdkSuites.AssertEqual("Tls,Kerberos", String.Join(",", settings.System.AllowedNfsMethods), "allowed methods");
                SdkSuites.AssertEqual("nfs.example.com", String.Join(",", settings.System.NfsHostnames), "host names");
                SdkSuites.AssertEqual(NfsPort, settings.System.NfsPort, "port");
                SdkSuites.Assert(settings.Smb.Enabled && settings.Smb.AccessKey && !settings.Smb.Password && !settings.Smb.Kerberos, "smb methods");
                SdkSuites.AssertEqual(WardenSmbEncryptionEnum.Preferred, settings.Smb.Encryption, "smb encryption");
                SdkSuites.Assert(settings.System.SmbListening && settings.System.SmbKerberosAvailable, "smb listening, with Kerberos");
                SdkSuites.AssertEqual("AccessKey,Password,Kerberos", String.Join(",", settings.System.AllowedSmbMethods), "allowed smb methods");
                SdkSuites.AssertEqual("files.example.com", String.Join(",", settings.System.SmbHostnames), "smb host names");
                SdkSuites.AssertEqual(445, settings.System.SmbPort, "smb port");
                SdkSuites.AssertEqual("2.0.2", settings.System.SmbMinDialect, "smb lowest dialect");
                SdkSuites.AssertEqual(Utc("2026-01-02T03:04:05Z"), settings.CreatedUtc?.ToUniversalTime(), "created");
                SdkSuites.AssertEqual(Utc("2026-01-03T03:04:05Z"), settings.LastUpdateUtc?.ToUniversalTime(), "updated");
            }
        }

        private static async Task FileProtocolsUpdateAsync()
        {
            RecordingHandler handler = new RecordingHandler(_ => Ok, _ => FileProtocolsJson);
            using (WardenManagementClient client = Client(handler))
            {
                WardenTenantFileProtocolsRequest request = new WardenTenantFileProtocolsRequest
                {
                    Nfs = new WardenNfsTenantSettingsRequest { Enabled = true, Kerberos = WardenFileAuthModeEnum.Required, KerberosMinimumFlavor = WardenKerberosFlavorEnum.Krb5p }
                };
                WardenTenantFileProtocols updated = await client.Tenant(TenantId).FileProtocols.UpdateAsync(request).ConfigureAwait(false);
                SdkSuites.AssertEqual("PUT " + TenantPath + "/file-protocols", handler.Lines[0], "request line");
                CheckBody("{\"nfs\":{\"enabled\":true,\"kerberos\":\"required\",\"kerberosMinimumFlavor\":\"krb5p\"}}", handler.Bodies[0], "body");
                SdkSuites.Assert(updated.Nfs.Enabled, "answer mapped");

                await client.Tenant(TenantId).FileProtocols.UpdateAsync(new WardenTenantFileProtocolsRequest()).ConfigureAwait(false);
                CheckBody("{}", handler.Bodies[1], "an empty request sends an empty object");
                await client.Tenant(TenantId).FileProtocols.UpdateAsync(new WardenTenantFileProtocolsRequest { Smb = new WardenSmbTenantSettingsRequest { Enabled = true, AccessKey = true, Encryption = WardenSmbEncryptionEnum.Required } }).ConfigureAwait(false);
                CheckBody("{\"smb\":{\"enabled\":true,\"accessKey\":true,\"encryption\":\"required\"}}", handler.Bodies[2], "smb body");
                await ExpectAsync<ArgumentNullException>(() => client.Tenant(TenantId).FileProtocols.UpdateAsync(null!), "null request").ConfigureAwait(false);
            }
        }

        private static async Task FileProtocolsConnectAsync()
        {
            RecordingHandler handler = new RecordingHandler(_ => Ok, _ => "{\"tenantId\":\"ten_1\",\"nfs\":{\"enabled\":true,\"listening\":true,\"tls\":\"required\",\"kerberos\":\"allowed\",\"kerberosFlavors\":[\"krb5p\"],\"hostnames\":[\"nfs.example.com\"],\"port\":2049},\"smb\":{\"enabled\":true,\"listening\":true,\"accessKey\":true,\"password\":false,\"kerberos\":false,\"encryption\":\"required\",\"hostnames\":[\"files.example.com\"],\"port\":445,\"minDialect\":\"3.0\"}}");
            using (WardenManagementClient client = Client(handler))
            {
                WardenFileProtocolsConnect connect = await client.Tenant(TenantId).FileProtocols.ReadConnectAsync().ConfigureAwait(false);
                SdkSuites.AssertEqual("GET " + TenantPath + "/file-protocols/connect", handler.Lines[0], "request line");
                SdkSuites.AssertEqual(TenantId, connect.TenantId, "tenant");
                SdkSuites.Assert(connect.Nfs.Enabled && connect.Nfs.Listening, "nfs on");
                SdkSuites.AssertEqual(WardenFileAuthModeEnum.Required, connect.Nfs.Tls, "tls");
                SdkSuites.AssertEqual(WardenFileAuthModeEnum.Allowed, connect.Nfs.Kerberos, "kerberos");
                SdkSuites.AssertEqual("Krb5p", String.Join(",", connect.Nfs.KerberosFlavors), "flavors");
                SdkSuites.AssertEqual("nfs.example.com:2049", connect.Nfs.Hostnames[0] + ":" + connect.Nfs.Port, "nfs address");
                SdkSuites.Assert(connect.Smb.Enabled && connect.Smb.Listening && connect.Smb.AccessKey && !connect.Smb.Password && !connect.Smb.Kerberos, "smb methods");
                SdkSuites.AssertEqual(WardenSmbEncryptionEnum.Required, connect.Smb.Encryption, "smb encryption");
                SdkSuites.AssertEqual("files.example.com:445 3.0", connect.Smb.Hostnames[0] + ":" + connect.Smb.Port + " " + connect.Smb.MinDialect, "smb address");
            }
        }

        private static async Task ContainerFileAccessAsync()
        {
            RecordingHandler handler = new RecordingHandler(_ => Ok, _ => "{\"id\":\"ctr_1\",\"name\":\"media\",\"fileAccess\":{\"nfs\":true,\"smb\":false,\"readOnly\":true}}");
            using (WardenManagementClient client = Client(handler))
            {
                WardenContainer changed = await client.Tenant(TenantId).Containers.SetFileAccessAsync("ctr_1", new WardenContainerFileAccessRequest { Smb = false, ReadOnly = true }).ConfigureAwait(false);
                SdkSuites.AssertEqual("PUT " + TenantPath + "/containers/ctr_1/file-access", handler.Lines[0], "request line");
                CheckBody("{\"smb\":false,\"readOnly\":true}", handler.Bodies[0], "body");
                SdkSuites.Assert(changed.FileAccess!.Nfs && !changed.FileAccess.Smb && changed.FileAccess.ReadOnly, "answer mapped");
                await ExpectAsync<ArgumentNullException>(() => client.Tenant(TenantId).Containers.SetFileAccessAsync("ctr_1", null!), "null request").ConfigureAwait(false);
            }
        }

        private static async Task CertificatesAsync()
        {
            string[] bodies = new string[]
            {
                Page(CertificateJson, null),
                Page(CertificateJson, null),
                CertificateJson,
                CertificateJson,
                NotFoundJson,
                CertificateJson.Replace("\"active\":true", "\"active\":false"),
                String.Empty
            };
            int[] statuses = new int[] { Ok, Ok, Created, Ok, NotFound, Ok, NoContent };
            RecordingHandler handler = new RecordingHandler(i => statuses[i], i => bodies[i]);
            using (WardenManagementClient client = Client(handler))
            {
                WardenClientCertificateCollection certificates = client.Tenant(TenantId).Credentials.Certificates("cred 1");
                string basePath = TenantPath + "/credentials/cred%201/certificates";
                SdkSuites.AssertEqual(basePath, certificates.Path, "path");
                SdkSuites.AssertEqual("cred 1", certificates.CredentialId, "credential ID");

                WardenEnumerationResult<WardenClientCertificate> listed = await certificates.ListAsync(new WardenEnumerationQuery { MaxResults = PageSize }).ConfigureAwait(false);
                SdkSuites.AssertEqual("GET " + basePath + "?maxResults=10", handler.Lines[0], "list line");
                SdkSuites.AssertEqual(1, listed.Objects.Count, "listed");

                WardenClientCertificate first = listed.Objects[0];
                SdkSuites.AssertEqual("ccr_1", first.Id, "id");
                SdkSuites.AssertEqual("cred 1", first.CredentialId, "credential");
                SdkSuites.AssertEqual("usr_1", first.UserId, "user");
                SdkSuites.AssertEqual("laptop", first.Name, "name");
                SdkSuites.AssertEqual(64, first.Thumbprint.Length, "thumbprint length");
                SdkSuites.AssertEqual("CN=laptop", first.Subject, "subject");
                SdkSuites.AssertEqual("CN=ca", first.Issuer, "issuer");
                SdkSuites.AssertEqual("01AF", first.SerialNumber, "serial");
                SdkSuites.AssertEqual(Utc("2026-01-01T00:00:00Z"), first.NotBeforeUtc?.ToUniversalTime(), "not before");
                SdkSuites.AssertEqual(Utc("2027-01-01T00:00:00Z"), first.NotAfterUtc?.ToUniversalTime(), "not after");
                SdkSuites.Assert(first.CertificatePem.StartsWith("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal), "pem");
                SdkSuites.Assert(first.Active, "active");
                SdkSuites.Assert(first.LastUsedUtc == null, "never used");

                await certificates.EnumerateAsync(new WardenEnumerationQuery { MaxResults = PageSize }).ConfigureAwait(false);
                SdkSuites.AssertEqual("POST " + basePath + "/enumerate", handler.Lines[1], "enumerate line");
                CheckBody("{\"maxResults\":10}", handler.Bodies[1], "enumerate body");

                string pem = "-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----\n";
                WardenClientCertificate created = await certificates.CreateAsync(new WardenClientCertificateRequest { Name = "laptop", CertificatePem = pem }).ConfigureAwait(false);
                SdkSuites.AssertEqual("PUT " + basePath, handler.Lines[2], "create line");
                CheckBody("{\"name\":\"laptop\",\"certificatePem\":" + JsonSerializer.Serialize(pem) + "}", handler.Bodies[2], "create body");
                SdkSuites.AssertEqual("ccr_1", created.Id, "created");

                WardenClientCertificate? read = await certificates.ReadAsync("ccr_1").ConfigureAwait(false);
                SdkSuites.AssertEqual("GET " + basePath + "/ccr_1", handler.Lines[3], "read line");
                SdkSuites.Assert(read != null && read.Id == "ccr_1", "read");

                WardenClientCertificate? missing = await certificates.ReadAsync("ccr_missing").ConfigureAwait(false);
                SdkSuites.Assert(missing == null, "a missing certificate reads as null");

                WardenClientCertificate updated = await certificates.UpdateAsync("ccr_1", new WardenClientCertificateRequest { Active = false }).ConfigureAwait(false);
                SdkSuites.AssertEqual("PUT " + basePath + "/ccr_1", handler.Lines[5], "update line");
                CheckBody("{\"active\":false}", handler.Bodies[5], "update body");
                SdkSuites.Assert(!updated.Active, "updated inactive");

                await certificates.DeleteAsync("ccr_1").ConfigureAwait(false);
                SdkSuites.AssertEqual("DELETE " + basePath + "/ccr_1", handler.Lines[6], "delete line");

                await ExpectAsync<ArgumentNullException>(() => Task.FromResult(client.Tenant(TenantId).Credentials.Certificates(String.Empty)), "empty credential ID").ConfigureAwait(false);
            }
        }

        private static async Task CertificatesAllAsync()
        {
            string second = CertificateJson.Replace("ccr_1", "ccr_2");
            string[] bodies = new string[] { Page(CertificateJson, "next"), Page(second, null) };
            RecordingHandler handler = new RecordingHandler(_ => Ok, i => bodies[i]);
            using (WardenManagementClient client = Client(handler))
            {
                List<string> ids = new List<string>();
                await foreach (WardenClientCertificate certificate in client.Tenant(TenantId).Credentials.Certificates("cred_1").AllAsync().ConfigureAwait(false))
                {
                    ids.Add(certificate.Id);
                }

                SdkSuites.AssertEqual("ccr_1,ccr_2", String.Join(",", ids), "every certificate once");
                SdkSuites.AssertEqual("POST " + TenantPath + "/credentials/cred_1/certificates/enumerate", handler.Lines[1], "second page line");
                CheckBody("{\"continuationToken\":\"next\"}", handler.Bodies[1], "second page body");
            }
        }

        private static async Task CertificateConflictAsync()
        {
            RecordingHandler handler = new RecordingHandler(_ => Conflict, _ => ConflictJson);
            using (WardenManagementClient client = Client(handler))
            {
                WardenException ex = await ExpectAsync<WardenException>(() => client.Tenant(TenantId).Credentials.Certificates("cred_1").CreateAsync(new WardenClientCertificateRequest { CertificatePem = "pem" }), "duplicate thumbprint").ConfigureAwait(false);
                SdkSuites.AssertEqual(Conflict, ex.StatusCode, "status");
                SdkSuites.AssertEqual("Conflict", ex.Code, "code");
            }
        }

        private static async Task KerberosRealmsAsync()
        {
            string[] bodies = new string[] { Page(RealmJson, null), Page(RealmJson, null), RealmJson, RealmJson, RealmJson, String.Empty };
            int[] statuses = new int[] { Ok, Ok, Created, Ok, Ok, NoContent };
            RecordingHandler handler = new RecordingHandler(i => statuses[i], i => bodies[i]);
            using (WardenManagementClient client = Client(handler))
            {
                WardenKerberosRealmCollection realms = client.Tenant(TenantId).KerberosRealms;
                string basePath = TenantPath + "/kerberos-realms";
                SdkSuites.AssertEqual(basePath, realms.Path, "path");

                WardenEnumerationResult<WardenKerberosRealm> listed = await realms.ListAsync().ConfigureAwait(false);
                SdkSuites.AssertEqual("GET " + basePath, handler.Lines[0], "list line");
                WardenKerberosRealm realm = listed.Objects[0];
                SdkSuites.AssertEqual("krb_1", realm.Id, "id");
                SdkSuites.AssertEqual(TenantId, realm.TenantId, "tenant");
                SdkSuites.AssertEqual("CORP.EXAMPLE", realm.Realm, "realm");
                SdkSuites.AssertEqual("kdc1.corp.example,kdc2.corp.example:88", String.Join(",", realm.Kdcs), "kdcs");
                SdkSuites.AssertEqual(WardenPrincipalMappingRuleEnum.NameAtDomain, realm.MappingRule, "rule");
                SdkSuites.AssertEqual("corp.example", realm.MappingDomain, "domain");
                SdkSuites.Assert(realm.HasKeytab, "has keytab");
                SdkSuites.AssertEqual(1, realm.KeytabEntries.Count, "keytab entries");
                WardenKerberosKeytabEntry entry = realm.KeytabEntries[0];
                SdkSuites.AssertEqual("nfs/nfs.example.com@CORP.EXAMPLE", entry.Principal, "entry principal");
                SdkSuites.AssertEqual((long)KeyVersion, entry.KeyVersion, "entry kvno");
                SdkSuites.AssertEqual(Aes256, entry.EncryptionType, "entry enctype");
                SdkSuites.AssertEqual("aes256-cts-hmac-sha1-96", entry.EncryptionTypeName, "entry enctype name");
                SdkSuites.Assert(entry.Supported, "entry supported");
                SdkSuites.AssertEqual(Utc("2026-01-04T00:00:00Z"), realm.KeytabUploadedUtc?.ToUniversalTime(), "uploaded");
                SdkSuites.Assert(realm.Active, "active");

                await realms.EnumerateAsync().ConfigureAwait(false);
                SdkSuites.AssertEqual("POST " + basePath + "/enumerate", handler.Lines[1], "enumerate line");

                WardenKerberosRealmRequest create = new WardenKerberosRealmRequest
                {
                    Realm = "CORP.EXAMPLE",
                    Kdcs = new List<string> { "kdc1.corp.example" },
                    MappingRule = WardenPrincipalMappingRuleEnum.PrincipalAsEmail
                };
                await realms.CreateAsync(create).ConfigureAwait(false);
                SdkSuites.AssertEqual("PUT " + basePath, handler.Lines[2], "create line");
                CheckBody("{\"realm\":\"CORP.EXAMPLE\",\"kdcs\":[\"kdc1.corp.example\"],\"mappingRule\":\"principalAsEmail\"}", handler.Bodies[2], "create body");

                await realms.ReadAsync("krb_1").ConfigureAwait(false);
                SdkSuites.AssertEqual("GET " + basePath + "/krb_1", handler.Lines[3], "read line");

                await realms.UpdateAsync("krb_1", new WardenKerberosRealmRequest { MappingRule = WardenPrincipalMappingRuleEnum.NameAtDomain, MappingDomain = "corp.example", Active = true }).ConfigureAwait(false);
                SdkSuites.AssertEqual("PUT " + basePath + "/krb_1", handler.Lines[4], "update line");
                CheckBody("{\"mappingRule\":\"nameAtDomain\",\"mappingDomain\":\"corp.example\",\"active\":true}", handler.Bodies[4], "update body");

                await realms.DeleteAsync("krb_1").ConfigureAwait(false);
                SdkSuites.AssertEqual("DELETE " + basePath + "/krb_1", handler.Lines[5], "delete line");
            }
        }

        private static async Task KeytabAsync()
        {
            int[] statuses = new int[] { Ok, Ok, NoContent };
            RecordingHandler handler = new RecordingHandler(i => statuses[i], i => i == 2 ? String.Empty : RealmJson);
            using (WardenManagementClient client = Client(handler))
            {
                WardenKerberosRealmCollection realms = client.Tenant(TenantId).KerberosRealms;
                string keytabPath = TenantPath + "/kerberos-realms/krb_1/keytab";
                byte[] keytab = new byte[] { 0x05, 0x02, 0x00, 0x00, 0xFF, 0x10 };

                WardenKerberosRealm realm = await realms.UploadKeytabAsync("krb_1", keytab).ConfigureAwait(false);
                SdkSuites.AssertEqual("PUT " + keytabPath, handler.Lines[0], "upload line");
                CheckBody("{\"keytabBase64\":\"" + Convert.ToBase64String(keytab) + "\"}", handler.Bodies[0], "upload body");
                SdkSuites.AssertEqual("BQIAAP8Q", handler.Bodies[0]!["keytabBase64"]!.GetValue<string>(), "base64 of the bytes");
                SdkSuites.Assert(realm.HasKeytab, "answer mapped");

                string text = Convert.ToBase64String(Encoding.ASCII.GetBytes("keytab"));
                await realms.UploadKeytabBase64Async("krb_1", text).ConfigureAwait(false);
                SdkSuites.AssertEqual("PUT " + keytabPath, handler.Lines[1], "base64 upload line");
                CheckBody("{\"keytabBase64\":\"" + text + "\"}", handler.Bodies[1], "base64 upload body");

                await realms.RemoveKeytabAsync("krb_1").ConfigureAwait(false);
                SdkSuites.AssertEqual("DELETE " + keytabPath, handler.Lines[2], "remove line");

                await ExpectAsync<ArgumentNullException>(() => realms.UploadKeytabAsync("krb_1", Array.Empty<byte>()), "empty keytab").ConfigureAwait(false);
                await ExpectAsync<ArgumentNullException>(() => realms.UploadKeytabBase64Async("krb_1", String.Empty), "empty base64").ConfigureAwait(false);
                await ExpectAsync<ArgumentNullException>(() => realms.UploadKeytabAsync(String.Empty, keytab), "empty realm ID").ConfigureAwait(false);
                SdkSuites.AssertEqual(3, handler.Lines.Count, "refused arguments send nothing");
            }
        }

        private static async Task PrincipalsAsync()
        {
            string[] bodies = new string[] { Page(PrincipalJson, null), Page(PrincipalJson, null), PrincipalJson, PrincipalJson, String.Empty, NotFoundJson };
            int[] statuses = new int[] { Ok, Ok, Created, Ok, NoContent, NotFound };
            RecordingHandler handler = new RecordingHandler(i => statuses[i], i => bodies[i]);
            using (WardenManagementClient client = Client(handler))
            {
                WardenKerberosPrincipalMapCollection principals = client.Tenant(TenantId).KerberosRealms.Principals("krb_1");
                string basePath = TenantPath + "/kerberos-realms/krb_1/principals";
                SdkSuites.AssertEqual(basePath, principals.Path, "path");
                SdkSuites.AssertEqual("krb_1", principals.RealmId, "realm ID");

                WardenEnumerationResult<WardenKerberosPrincipalMap> listed = await principals.ListAsync().ConfigureAwait(false);
                SdkSuites.AssertEqual("GET " + basePath, handler.Lines[0], "list line");
                WardenKerberosPrincipalMap map = listed.Objects[0];
                SdkSuites.AssertEqual("kpm_1", map.Id, "id");
                SdkSuites.AssertEqual(TenantId, map.TenantId, "tenant");
                SdkSuites.AssertEqual("krb_1", map.RealmId, "realm");
                SdkSuites.AssertEqual("alice", map.Principal, "principal");
                SdkSuites.AssertEqual("usr_1", map.UserId, "user");
                SdkSuites.AssertEqual(Utc("2026-01-02T00:00:00Z"), map.CreatedUtc?.ToUniversalTime(), "created");

                await principals.EnumerateAsync().ConfigureAwait(false);
                SdkSuites.AssertEqual("POST " + basePath + "/enumerate", handler.Lines[1], "enumerate line");

                await principals.CreateAsync(new WardenKerberosPrincipalMapRequest { Principal = "alice", UserId = "usr_1" }).ConfigureAwait(false);
                SdkSuites.AssertEqual("PUT " + basePath, handler.Lines[2], "create line");
                CheckBody("{\"principal\":\"alice\",\"userId\":\"usr_1\"}", handler.Bodies[2], "create body");

                WardenKerberosPrincipalMap? read = await principals.ReadAsync("kpm_1").ConfigureAwait(false);
                SdkSuites.AssertEqual("GET " + basePath + "/kpm_1", handler.Lines[3], "read line");
                SdkSuites.Assert(read != null && read.Principal == "alice", "read");

                await principals.DeleteAsync("kpm_1").ConfigureAwait(false);
                SdkSuites.AssertEqual("DELETE " + basePath + "/kpm_1", handler.Lines[4], "delete line");

                WardenException ex = await ExpectAsync<WardenException>(() => principals.DeleteAsync("kpm_missing"), "delete missing").ConfigureAwait(false);
                SdkSuites.AssertEqual(NotFound, ex.StatusCode, "a missing mapping is 404 on delete");
                await ExpectAsync<ArgumentNullException>(() => Task.FromResult(client.Tenant(TenantId).KerberosRealms.Principals(String.Empty)), "empty realm ID").ConfigureAwait(false);
            }
        }

        private static async Task PosixIdsAsync()
        {
            string userJson = "{\"id\":\"usr_1\",\"tenantId\":\"ten_1\",\"email\":\"a@example.com\",\"active\":true,\"posixUid\":100001,\"posixGid\":100000}";
            string credentialJson = "{\"id\":\"cred_1\",\"tenantId\":\"ten_1\",\"userId\":\"usr_1\",\"active\":true,\"posixUid\":100002,\"posixGid\":100000}";
            string unallocatedJson = "{\"id\":\"usr_2\",\"tenantId\":\"ten_1\",\"posixUid\":null,\"posixGid\":null}";
            string[] bodies = new string[] { userJson, credentialJson, unallocatedJson };
            RecordingHandler handler = new RecordingHandler(_ => Ok, i => bodies[i]);
            using (WardenManagementClient client = Client(handler))
            {
                WardenUser user = await client.Tenant(TenantId).Users.UpdateAsync("usr_1", new WardenUserRequest { PosixUid = PosixUid, PosixGid = PosixGid }).ConfigureAwait(false);
                SdkSuites.AssertEqual("PUT " + TenantPath + "/users/usr_1", handler.Lines[0], "user update line");
                CheckBody("{\"posixUid\":100001,\"posixGid\":100000}", handler.Bodies[0], "user update body");
                SdkSuites.AssertEqual((long?)PosixUid, user.PosixUid, "user uid");
                SdkSuites.AssertEqual((long?)PosixGid, user.PosixGid, "user gid");

                WardenCredential credential = await client.Tenant(TenantId).Credentials.UpdateAsync("cred_1", new WardenCredentialRequest { PosixUid = PosixUid + 1 }).ConfigureAwait(false);
                SdkSuites.AssertEqual("PUT " + TenantPath + "/credentials/cred_1", handler.Lines[1], "credential update line");
                CheckBody("{\"posixUid\":100002}", handler.Bodies[1], "credential update body; an unset gid is left out");
                SdkSuites.AssertEqual((long?)(PosixUid + 1), credential.PosixUid, "credential uid");
                SdkSuites.AssertEqual((long?)PosixGid, credential.PosixGid, "credential gid");

                WardenUser? unallocated = await client.Tenant(TenantId).Users.ReadAsync("usr_2").ConfigureAwait(false);
                SdkSuites.Assert(unallocated != null && unallocated.PosixUid == null && unallocated.PosixGid == null, "unallocated ids read as null");
            }
        }

        private static async Task SmbPasswordAsync()
        {
            string userJson = "{\"id\":\"usr 1\",\"tenantId\":\"ten_1\",\"smbPasswordSetUtc\":\"2026-01-02T03:04:05Z\"}";
            RecordingHandler handler = new RecordingHandler(i => i == 0 ? Ok : NoContent, _ => userJson);
            using (WardenManagementClient client = Client(handler))
            {
                WardenUser user = await client.Tenant(TenantId).Users.SetSmbPasswordAsync("usr 1", "an smb password").ConfigureAwait(false);
                SdkSuites.AssertEqual("PUT " + TenantPath + "/users/usr%201/smb-password", handler.Lines[0], "set line");
                CheckBody("{\"password\":\"an smb password\"}", handler.Bodies[0], "set body");
                SdkSuites.AssertEqual(Utc("2026-01-02T03:04:05Z"), user.SmbPasswordSetUtc?.ToUniversalTime(), "set time");
                await client.Tenant(TenantId).Users.RemoveSmbPasswordAsync("usr 1").ConfigureAwait(false);
                SdkSuites.AssertEqual("DELETE " + TenantPath + "/users/usr%201/smb-password", handler.Lines[1], "remove line");
                await ExpectAsync<ArgumentNullException>(() => client.Tenant(TenantId).Users.SetSmbPasswordAsync("usr 1", String.Empty), "empty password").ConfigureAwait(false);
            }
        }

        private static async Task SmbListenerAsync()
        {
            string settingsJson = "{\"files\":{\"allowedSmbMethods\":[\"password\"]},\"dataPlane\":{\"smb\":{\"enabled\":true,\"hostname\":\"*\",\"serverHostnames\":[\"files.example.com\"],\"port\":445,\"minDialect\":\"3.0\",\"maxDialect\":\"3.1.1\",\"maxConnections\":1024,\"nodeTimeoutMs\":30000,\"nodeConnections\":64,\"proxyProtocol\":{\"enabled\":true,\"trustedProxies\":[\"10.0.0.0/8\"]}}}}";
            string[] bodies = new string[] { settingsJson, settingsJson, "{\"success\":true}", "{}" };
            RecordingHandler handler = new RecordingHandler(_ => Ok, i => bodies[i]);
            using (WardenManagementClient client = Client(handler))
            {
                SdkSuites.AssertEqual("Password", String.Join(",", (await client.GetFilesSettingsAsync().ConfigureAwait(false)).AllowedSmbMethods!), "allowed methods");
                WardenSmbListenerSettings smb = await client.GetSmbListenerSettingsAsync().ConfigureAwait(false);
                SdkSuites.Assert(smb.Enabled == true && smb.Port == 445 && smb.MaxConnections == 1024 && smb.NodeTimeoutMs == 30000 && smb.NodeConnections == 64, "numbers");
                SdkSuites.AssertEqual("3.0", smb.MinDialect, "lowest dialect");
                SdkSuites.AssertEqual("3.1.1", smb.MaxDialect, "highest dialect");
                SdkSuites.AssertEqual("files.example.com", String.Join(",", smb.ServerHostnames!), "names");
                SdkSuites.AssertEqual("10.0.0.0/8", String.Join(",", smb.ProxyProtocol!.TrustedProxies!), "trusted load balancers");
                await client.UpdateSmbListenerSettingsAsync(new WardenSmbListenerSettings { MinDialect = "3.1.1" }).ConfigureAwait(false);
                SdkSuites.AssertEqual("PUT /v1.0/settings", handler.Lines[2], "update line");
                CheckBody("{\"dataPlane\":{\"smb\":{\"minDialect\":\"3.1.1\"}}}", handler.Bodies[2], "update body");
                SdkSuites.Assert((await client.GetSmbListenerSettingsAsync().ConfigureAwait(false)).Enabled == null, "no smb section reads as all null");
                await ExpectAsync<ArgumentNullException>(() => client.UpdateSmbListenerSettingsAsync(null!), "null settings").ConfigureAwait(false);
            }
        }

        private static async Task EnumsAsync()
        {
            string[] auditTypes = new string[]
            {
                "fileProtocolsUpdated", "fileHoldsReleased", "clientCertificateRegistered", "clientCertificateUpdated", "clientCertificateRemoved",
                "kerberosRealmCreated", "kerberosRealmUpdated", "kerberosRealmDeleted", "kerberosKeytabUploaded",
                "kerberosKeytabRemoved", "kerberosPrincipalMapped", "kerberosPrincipalUnmapped", "posixIdsChanged",
                "smbPasswordSet", "smbPasswordRemoved", "containerFileAccessUpdated"
            };
            foreach (string text in auditTypes)
            {
                WardenAuditEventTypeEnum value = Enum.Parse<WardenAuditEventTypeEnum>(text, true);
                SdkSuites.AssertEqual(text, JsonNamingPolicy.CamelCase.ConvertName(value.ToString()), "audit event type " + text);
            }

            SdkSuites.AssertEqual("nfs", JsonNamingPolicy.CamelCase.ConvertName(WardenProtocolEnum.Nfs.ToString()), "protocol nfs");
            SdkSuites.AssertEqual("clientCertificate", JsonNamingPolicy.CamelCase.ConvertName(WardenAuthSchemeEnum.ClientCertificate.ToString()), "scheme clientCertificate");
            SdkSuites.AssertEqual("smb", JsonNamingPolicy.CamelCase.ConvertName(WardenProtocolEnum.Smb.ToString()), "protocol smb");
            SdkSuites.AssertEqual("ntlmAccessKey", JsonNamingPolicy.CamelCase.ConvertName(WardenAuthSchemeEnum.NtlmAccessKey.ToString()), "scheme ntlmAccessKey");
            SdkSuites.AssertEqual("ntlmSmbPassword", JsonNamingPolicy.CamelCase.ConvertName(WardenAuthSchemeEnum.NtlmSmbPassword.ToString()), "scheme ntlmSmbPassword");
            SdkSuites.AssertEqual("kerberos", JsonNamingPolicy.CamelCase.ConvertName(WardenAuthSchemeEnum.Kerberos.ToString()), "scheme kerberos");

            string auditJson = "{\"objects\":[{\"id\":\"aud_1\",\"eventType\":\"kerberosKeytabUploaded\",\"protocol\":\"nfs\",\"authScheme\":\"kerberos\"}],\"endOfResults\":true}";
            RecordingHandler handler = new RecordingHandler(_ => Ok, _ => auditJson);
            using (WardenManagementClient client = Client(handler))
            {
                WardenEnumerationResult<WardenAuditRecord> page = await client.Tenant(TenantId).Audit.ListAsync().ConfigureAwait(false);
                WardenAuditRecord record = page.Objects[0];
                SdkSuites.AssertEqual((WardenAuditEventTypeEnum?)WardenAuditEventTypeEnum.KerberosKeytabUploaded, record.EventType, "audit record event type");
                SdkSuites.AssertEqual((WardenProtocolEnum?)WardenProtocolEnum.Nfs, record.Protocol, "audit record protocol");
                SdkSuites.AssertEqual((WardenAuthSchemeEnum?)WardenAuthSchemeEnum.Kerberos, record.AuthScheme, "audit record scheme");
            }
        }

        private static async Task SettingsAsync()
        {
            string settingsJson = "{\"files\":{\"allowedNfsMethods\":[\"kerberos\"],\"enforceModeBits\":false,\"posixIdFirst\":100000,\"posixIdLast\":2147483646},"
                + "\"dataPlane\":{\"nfs\":{\"enabled\":true,\"hostname\":\"*\",\"serverHostnames\":[\"nfs.example.com\"],\"port\":2049,\"mountPort\":20048,\"lockManagerPort\":32803,\"rpcBindPort\":111,\"nsmPort\":662,\"enableNsmUdp\":true,"
                + "\"enableV3\":true,\"enableV40\":true,\"enableV41\":true,\"enableV42\":false,\"pemCertificateFile\":\"server.pem\",\"pemPrivateKeyFile\":null,\"clientCaPemFile\":null,\"requireTls\":false,"
                + "\"maxConnections\":1024,\"maxIoBytes\":1048576,\"attributeCacheMs\":1000,\"nodeTimeoutMs\":30000,\"nodeConnections\":64,\"lockClientTimeoutSeconds\":600,\"snapshotDirectory\":false,"
                + "\"proxyProtocol\":{\"enabled\":false,\"trustedProxies\":[\"10.0.0.0/8\"],\"headerTimeoutMs\":5000}}}}";
            string updateJson = "{\"success\":true}";
            string[] bodies = new string[] { settingsJson, settingsJson, updateJson, updateJson, "{}", "{}" };
            RecordingHandler handler = new RecordingHandler(_ => Ok, i => bodies[i]);
            using (WardenManagementClient client = Client(handler))
            {
                WardenFilesSettings files = await client.GetFilesSettingsAsync().ConfigureAwait(false);
                SdkSuites.AssertEqual("GET /v1.0/settings", handler.Lines[0], "files read line");
                SdkSuites.AssertEqual("Kerberos", String.Join(",", files.AllowedNfsMethods!), "allowed methods");
                SdkSuites.AssertEqual((bool?)false, files.EnforceModeBits, "enforce mode bits");
                SdkSuites.AssertEqual((long?)PosixGid, files.PosixIdFirst, "posix first");
                SdkSuites.AssertEqual((long?)2147483646, files.PosixIdLast, "posix last");

                WardenNfsListenerSettings nfs = await client.GetNfsListenerSettingsAsync().ConfigureAwait(false);
                SdkSuites.AssertEqual((bool?)true, nfs.Enabled, "nfs enabled");
                SdkSuites.AssertEqual("*", nfs.Hostname, "hostname");
                SdkSuites.AssertEqual("nfs.example.com", String.Join(",", nfs.ServerHostnames!), "server host names");
                SdkSuites.AssertEqual((int?)NfsPort, nfs.Port, "port");
                SdkSuites.AssertEqual((int?)20048, nfs.MountPort, "mount port");
                SdkSuites.AssertEqual((int?)32803, nfs.LockManagerPort, "nlm port");
                SdkSuites.AssertEqual((int?)111, nfs.RpcBindPort, "rpcbind port");
                SdkSuites.AssertEqual((int?)662, nfs.NsmPort, "nsm port");
                SdkSuites.AssertEqual((bool?)true, nfs.EnableNsmUdp, "nsm over udp");
                SdkSuites.AssertEqual((bool?)false, nfs.EnableV42, "v4.2");
                SdkSuites.AssertEqual("server.pem", nfs.PemCertificateFile, "certificate file");
                SdkSuites.Assert(nfs.PemPrivateKeyFile == null && nfs.ClientCaPemFile == null, "null files");
                SdkSuites.AssertEqual((int?)1048576, nfs.MaxIoBytes, "max io");
                SdkSuites.AssertEqual((int?)600, nfs.LockClientTimeoutSeconds, "lock client timeout");
                SdkSuites.AssertEqual((bool?)false, nfs.SnapshotDirectory, "snapshot directory");
                SdkSuites.Assert(nfs.ProxyProtocol != null && nfs.ProxyProtocol.Enabled == false, "proxy protocol");
                SdkSuites.AssertEqual("10.0.0.0/8", String.Join(",", nfs.ProxyProtocol!.TrustedProxies!), "trusted proxies");
                SdkSuites.AssertEqual((int?)5000, nfs.ProxyProtocol.HeaderTimeoutMs, "header timeout");

                await client.UpdateFilesSettingsAsync(new WardenFilesSettings { AllowedNfsMethods = new List<WardenNfsAuthMethodEnum> { WardenNfsAuthMethodEnum.Tls }, EnforceModeBits = true }).ConfigureAwait(false);
                SdkSuites.AssertEqual("PUT /v1.0/settings", handler.Lines[2], "files update line");
                CheckBody("{\"files\":{\"allowedNfsMethods\":[\"tls\"],\"enforceModeBits\":true}}", handler.Bodies[2], "files update body");

                await client.UpdateNfsListenerSettingsAsync(new WardenNfsListenerSettings { ServerHostnames = new List<string> { "a.example", "b.example" } }).ConfigureAwait(false);
                SdkSuites.AssertEqual("PUT /v1.0/settings", handler.Lines[3], "nfs update line");
                CheckBody("{\"dataPlane\":{\"nfs\":{\"serverHostnames\":[\"a.example\",\"b.example\"]}}}", handler.Bodies[3], "nfs update body");

                WardenFilesSettings absent = await client.GetFilesSettingsAsync().ConfigureAwait(false);
                SdkSuites.Assert(absent.AllowedNfsMethods == null && absent.PosixIdFirst == null, "no files section reads as all null");
                WardenNfsListenerSettings absentNfs = await client.GetNfsListenerSettingsAsync().ConfigureAwait(false);
                SdkSuites.Assert(absentNfs.Enabled == null && absentNfs.Port == null, "no nfs section reads as all null");

                await ExpectAsync<ArgumentNullException>(() => client.UpdateFilesSettingsAsync(null!), "null files settings").ConfigureAwait(false);
                await ExpectAsync<ArgumentNullException>(() => client.UpdateNfsListenerSettingsAsync(null!), "null nfs settings").ConfigureAwait(false);
            }
        }

        #endregion
    }
}
