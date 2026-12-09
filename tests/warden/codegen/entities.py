# Generates Warden's identity data layer: models, method interfaces, row converters, and per-provider queries and
# implementations. Run: python3 entities.py ~/Code/PepperX
import os, re, sys
ROOT = sys.argv[1]
CORE = os.path.join(ROOT, 'src/PepperX.Warden.Core')
PROVIDERS = ['Sqlite', 'Mysql', 'Postgresql', 'SqlServer']
PNAME = {'Sqlite': 'SQLite', 'Mysql': 'MySQL', 'Postgresql': 'PostgreSQL', 'SqlServer': 'SQL Server'}
PAGING = {'Sqlite': 'LIMIT @take OFFSET @skip', 'Mysql': 'LIMIT @take OFFSET @skip', 'Postgresql': 'LIMIT @take OFFSET @skip',
          'SqlServer': 'OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY'}
BUMP = {
 'Sqlite': "INSERT INTO authzversion (scope, version, createdutc, lastupdateutc) VALUES (@scope, 1, @now, @now) ON CONFLICT (scope) DO UPDATE SET version = authzversion.version + 1, lastupdateutc = excluded.lastupdateutc",
 'Postgresql': "INSERT INTO authzversion (scope, version, createdutc, lastupdateutc) VALUES (@scope, 1, @now, @now) ON CONFLICT (scope) DO UPDATE SET version = authzversion.version + 1, lastupdateutc = excluded.lastupdateutc",
 'Mysql': "INSERT INTO authzversion (scope, version, createdutc, lastupdateutc) VALUES (@scope, 1, @now, @now) AS incoming ON DUPLICATE KEY UPDATE version = authzversion.version + 1, lastupdateutc = incoming.lastupdateutc",
 'SqlServer': "MERGE authzversion WITH (HOLDLOCK) AS t USING (SELECT @scope AS scope) AS s ON t.scope = s.scope WHEN MATCHED THEN UPDATE SET version = t.version + 1, lastupdateutc = @now WHEN NOT MATCHED THEN INSERT (scope, version, createdutc, lastupdateutc) VALUES (@scope, 1, @now, @now);",
}

# Columns per table, from the SQLite migration, to check the spec.
schema = open(os.path.join(CORE, 'Database/Sqlite/Queries/SqliteSchemaQueries.cs')).read()
TABLES = {}
for m in re.finditer(r'CREATE TABLE IF NOT EXISTS (\w+) \(\\n(.*?)\\n\)"', schema):
    TABLES[m.group(1)] = [c.strip().split()[0] for c in m.group(2).split('\\n')]

class F:
    def __init__(s, prop, col, ctype, null=False, ignore=False, doc='', default=None):
        s.prop, s.col, s.ctype, s.null, s.ignore, s.doc, s.default = prop, col, ctype, null, ignore, doc, default

class Child:
    def __init__(s, prop, table, fk, col, enum, prefix, doc):
        s.prop, s.table, s.fk, s.col, s.enum, s.prefix, s.doc = prop, table, fk, col, enum, prefix, doc

class E:
    def __init__(s, **k):
        s.__dict__.update(dict(protected=True, namecol=None, search=[], lookups=[], customs=[], cascade=[], cascade_builtin=[], children=[], bump='tenant', extra_usings=[]))
        s.__dict__.update(k)

def esc(x): return x.replace('\\', '\\\\').replace('"', '\\"')

ENTITIES = [
 E(name='Account', plural='Accounts', table='accounts', idm='AccountId', scope='global', desc='an account, the optional organization above tenants',
   fields=[F('Name', 'name', 'string', doc='Display name.')], namecol='name', search=['name'], bump='global',
   cascade=[
     "DELETE FROM {t} WHERE tenantguid IN (SELECT guid FROM tenants WHERE accountguid = @guid)" ,
     "DELETE FROM authsessions WHERE accountguid = @guid",
     "DELETE FROM authsessions WHERE administratorguid IN (SELECT guid FROM admins WHERE accountguid = @guid)",
     "DELETE FROM admins WHERE accountguid = @guid",
     "DELETE FROM tenants WHERE accountguid = @guid"]),
 E(name='Tenant', plural='Tenants', table='tenants', idm='TenantId', scope='global', desc='a tenant',
   fields=[F('AccountId', 'accountguid', 'string', null=True, doc='Owning account, or null.'),
           F('ParentId', 'parentguid', 'string', null=True, doc='Parent tenant, or null.'),
           F('Name', 'name', 'string', doc='Display name.'),
           F('Region', 'region', 'string', null=True, doc='Region label, or null.'),
           F('S3BaseDomain', 's3basedomain', 'string', null=True, doc='Host that selects this tenant on the S3 port (virtual-host style), or null.'),
           F('RestBaseDomain', 'restbasedomain', 'string', null=True, doc='Host that selects this tenant on the REST port, or null.')],
   namecol='name', search=['name'], bump='self',
   lookups=[('one', 'ReadByDomainAsync', [('string', 'host', None)], '(restbasedomain = @host OR s3basedomain = @host)', 'Read the tenant whose REST or S3 base domain is <paramref name="host"/>. A system method: the host comes before any tenant is known.'),
            ('many', 'EnumerateByAccountAsync', [('string', 'accountId', 'accountguid')], None, 'Enumerate the tenants of one account.')],
   cascade=["DELETE FROM {t} WHERE tenantguid = @guid"]),
 E(name='Administrator', plural='Administrators', table='admins', idm='AdministratorId', scope='global', desc='a system administrator',
   fields=[F('AccountId', 'accountguid', 'string', null=True, doc='Account this administrator manages, or null for every account.'),
           F('FirstName', 'firstname', 'string', doc='First name.'), F('LastName', 'lastname', 'string', doc='Last name.'),
           F('Email', 'email', 'string', doc='Email address, stored lowercase; unique.'),
           F('PasswordHash', 'passwordsha256', 'string', ignore=True, doc='Password hash (PBKDF2-SHA256, Q2). Never serialized.'),
           F('PasswordSalt', 'passwordsalt', 'string', ignore=True, doc='Password salt. Never serialized.'),
           F('PasswordAlgorithm', 'passwordalgorithm', 'string', ignore=True, doc='Password algorithm and parameters. Never serialized.'),
           F('Telephone', 'telephone', 'string', null=True, doc='Telephone, or null.'),
           F('AdditionalData', 'additionaldata', 'string', null=True, doc='Unmanaged JSON the operator keeps with the record (<c>AUTHENTICATION.md</c>, Administrator); Warden never reads inside it.')],
   namecol='email', search=['firstname', 'lastname', 'email'], bump='global',
   lookups=[('one', 'ReadByEmailAsync', [('string', 'email', 'email')], None, 'Read an administrator by email (lowercase).')],
   cascade=["DELETE FROM authsessions WHERE administratorguid = @guid"]),
 E(name='User', plural='Users', table='users', idm='UserId', scope='tenant', desc='a tenant user',
   fields=[F('FirstName', 'firstname', 'string', doc='First name.'), F('LastName', 'lastname', 'string', doc='Last name.'),
           F('Email', 'email', 'string', doc='Email address, stored lowercase; unique within the tenant.'),
           F('PasswordHash', 'passwordsha256', 'string', ignore=True, doc='Password hash (PBKDF2-SHA256, Q2). Never serialized.'),
           F('PasswordSalt', 'passwordsalt', 'string', ignore=True, doc='Password salt. Never serialized.'),
           F('PasswordAlgorithm', 'passwordalgorithm', 'string', ignore=True, doc='Password algorithm and parameters. Never serialized.'),
           F('IsAdmin', 'isadmin', 'bool', doc='System-wide administrator privileges (bypasses tenant and permission checks).'),
           F('IsTenantAdmin', 'istenantadmin', 'bool', doc='Full access within the user\'s own tenant (bypasses RBAC there).')],
   namecol='email', search=['firstname', 'lastname', 'email'],
   lookups=[('one', 'ReadByEmailAsync', [('string', 'email', 'email')], None, 'Read a user by email (lowercase) within a tenant.')],
   cascade=[
     "DELETE FROM credentialscopeoperations WHERE tenantguid = @tenantguid AND assignmentguid IN (SELECT guid FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND credentialguid IN (SELECT guid FROM credentials WHERE tenantguid = @tenantguid AND userguid = @guid))",
     "DELETE FROM credentialscoperesourcetypes WHERE tenantguid = @tenantguid AND assignmentguid IN (SELECT guid FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND credentialguid IN (SELECT guid FROM credentials WHERE tenantguid = @tenantguid AND userguid = @guid))",
     "DELETE FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND credentialguid IN (SELECT guid FROM credentials WHERE tenantguid = @tenantguid AND userguid = @guid)",
     "DELETE FROM authsessions WHERE tenantguid = @tenantguid AND credentialguid IN (SELECT guid FROM credentials WHERE tenantguid = @tenantguid AND userguid = @guid)",
     "DELETE FROM credentials WHERE tenantguid = @tenantguid AND userguid = @guid",
     "DELETE FROM userroleassignments WHERE tenantguid = @tenantguid AND userguid = @guid",
     "DELETE FROM userrolemaps WHERE tenantguid = @tenantguid AND userguid = @guid",
     "DELETE FROM authsessions WHERE tenantguid = @tenantguid AND userguid = @guid"]),
 E(name='Credential', plural='Credentials', table='credentials', idm='CredentialId', scope='tenant', desc='a credential (API key), a non-interactive principal owned by a user',
   extra_usings=['PepperX.Warden.Core.Enums'],
   fields=[F('UserId', 'userguid', 'string', doc='Owning user.'), F('Name', 'name', 'string', doc='Display name.'),
           F('AccessKey', 'accesskey', 'string', doc='Public access key (<c>access_</c> plus 32 alphanumerics); unique.'),
           F('SecretKeyEncrypted', 'secretkeyencrypted', 'string', ignore=True, doc='The secret key, AES-256-GCM encrypted (D10). Never serialized.'),
           F('SecretKeyLast4', 'secretkeylast4', 'string', doc='The secret key\'s last 4 characters, the only part shown after creation.'),
           F('AuthMode', 'authmode', 'enum:AuthModeEnum', doc='How the credential authenticates.', default='AuthModeEnum.Hybrid'),
           F('LastUsedUtc', 'lastusedutc', 'DateTime', null=True, doc='Last use (UTC), or null.'),
           F('ExpiresUtc', 'expiresutc', 'DateTime', null=True, doc='Expiry (UTC), or null for none.')],
   namecol='name', search=['name', 'accesskey'],
   lookups=[('one', 'ReadByAccessKeyAsync', [('string', 'accessKey', 'accesskey')], 'global', 'Read a credential by access key in any tenant. A system method: authentication finds the tenant from the credential.'),
            ('many', 'EnumerateByUserAsync', [('string', 'userId', 'userguid')], None, 'Enumerate one user\'s credentials.')],
   customs=[('TouchAsync', [('DateTime', 'lastUsedUtc', 'lastusedutc')], "UPDATE credentials SET lastusedutc = @lastusedutc WHERE tenantguid = @tenantguid AND guid = @guid", False, 'Record a use. Does not change the authorization version.')],
   cascade=[
     "DELETE FROM credentialscopeoperations WHERE tenantguid = @tenantguid AND assignmentguid IN (SELECT guid FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND credentialguid = @guid)",
     "DELETE FROM credentialscoperesourcetypes WHERE tenantguid = @tenantguid AND assignmentguid IN (SELECT guid FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND credentialguid = @guid)",
     "DELETE FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND credentialguid = @guid",
     "DELETE FROM authsessions WHERE tenantguid = @tenantguid AND credentialguid = @guid"]),
 E(name='AuthSession', plural='Sessions', table='authsessions', idm='SessionId', scope='session', desc='a revocable authentication session',
   extra_usings=['PepperX.Warden.Core.Enums'],
   fields=[F('AccountId', 'accountguid', 'string', null=True, doc='Account, or null.'),
           F('AdministratorId', 'administratorguid', 'string', null=True, doc='Administrator principal, or null.'),
           F('UserId', 'userguid', 'string', null=True, doc='User principal, or null.'),
           F('CredentialId', 'credentialguid', 'string', null=True, doc='Credential principal, or null.'),
           F('PrincipalType', 'principaltype', 'enum:PrincipalTypeEnum', doc='Principal type.', default='PrincipalTypeEnum.User'),
           F('AuthScheme', 'authscheme', 'enum:AuthSchemeEnum', doc='How the session was created.', default='AuthSchemeEnum.PasswordHeaders'),
           F('TokenId', 'tokenid', 'string', ignore=True, doc='Random token nonce bound into the token; unique. Never serialized.'),
           F('SourceIp', 'sourceip', 'string', null=True, doc='Client address at creation, or null.'),
           F('UserAgent', 'useragent', 'string', null=True, doc='User agent at creation, or null.'),
           F('ExpiresUtc', 'expiresutc', 'DateTime', doc='Expiry (UTC).'),
           F('LastUsedUtc', 'lastusedutc', 'DateTime', null=True, doc='Last use (UTC), or null.'),
           F('RevokedUtc', 'revokedutc', 'DateTime', null=True, doc='Revocation time (UTC), or null.'),
           F('RevocationReason', 'revocationreason', 'string', null=True, doc='Why the session was revoked, or null.')],
   search=['sourceip', 'useragent'],
   lookups=[('one', 'ReadAsync', [], 'global', 'Read a session by ID in any tenant. A system method: token validation has the ID from a decrypted token.')],
   customs=[('TouchAsync', [('DateTime', 'lastUsedUtc', 'lastusedutc')], "UPDATE authsessions SET lastusedutc = @lastusedutc WHERE guid = @guid", 'globalid', 'Record a use. Does not change the authorization version.'),
            ('RenewAsync', [('string', 'tokenId', 'tokenid'), ('DateTime', 'expiresUtc', 'expiresutc')], "UPDATE authsessions SET tokenid = @tokenid, expiresutc = @expiresutc WHERE guid = @guid AND revokedutc IS NULL", 'globalid', 'Replace a live session\'s token ID and expiry (token refresh, a system method), so earlier tokens for the session stop working. Does not change the authorization version.')],
   revokes=True),
 E(name='UserRole', plural='Roles', table='userroles', idm='RoleId', scope='builtin', desc='a role: a named set of permissions',
   fields=[F('Name', 'name', 'string', doc='Role name.'), F('Description', 'description', 'string', null=True, doc='Description, or null.'),
           F('IsBuiltIn', 'isbuiltin', 'bool', doc='Whether this is a built-in role (null tenant, refreshed at startup, not editable through tenant APIs).')],
   namecol='name', search=['name'],
   lookups=[('one', 'ReadByNameAsync', [('string', 'name', 'name')], None, 'Read a role by name.')],
   cascade=[
     "DELETE FROM rolepermissionmaps WHERE tenantguid = @tenantguid AND roleguid = @guid",
     "DELETE FROM userroleassignments WHERE tenantguid = @tenantguid AND roleguid = @guid",
     "DELETE FROM userrolemaps WHERE tenantguid = @tenantguid AND roleguid = @guid",
     "DELETE FROM credentialscopeoperations WHERE tenantguid = @tenantguid AND assignmentguid IN (SELECT guid FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND roleguid = @guid)",
     "DELETE FROM credentialscoperesourcetypes WHERE tenantguid = @tenantguid AND assignmentguid IN (SELECT guid FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND roleguid = @guid)",
     "DELETE FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND roleguid = @guid"],
   cascade_builtin=["DELETE FROM rolepermissionmaps WHERE tenantguid IS NULL AND roleguid = @guid"]),
 E(name='Permission', plural='Permissions', table='permissions', idm='PermissionId', scope='builtin', desc='a permission: resource types and operations it permits or denies',
   extra_usings=['PepperX.Warden.Core.Enums'],
   fields=[F('Name', 'name', 'string', doc='Permission name.'),
           F('PermissionType', 'permissiontype', 'enum:PermissionTypeEnum', doc='Permit or deny.', default='PermissionTypeEnum.Permit')],
   children=[Child('ResourceTypes', 'permissionresourcetypes', 'permissionguid', 'resourcetype', 'ResourceTypeEnum', 'prt_', 'Resource types covered; <c>All</c> is the wildcard.'),
             Child('OperationTypes', 'permissionoperationtypes', 'permissionguid', 'operationtype', 'OperationTypeEnum', 'pot_', 'Operations covered; <c>All</c> is the wildcard.')],
   namecol='name', search=['name'],
   cascade=["DELETE FROM rolepermissionmaps WHERE tenantguid = @tenantguid AND permissionguid = @guid"],
   cascade_builtin=["DELETE FROM rolepermissionmaps WHERE tenantguid IS NULL AND permissionguid = @guid"]),
 E(name='RolePermissionMap', plural='RolePermissionMaps', table='rolepermissionmaps', idm='RolePermissionMapId', scope='builtin', desc='a role-to-permission mapping',
   fields=[F('RoleId', 'roleguid', 'string', doc='Role.'), F('PermissionId', 'permissionguid', 'string', doc='Permission.')],
   lookups=[('many', 'EnumerateByRoleAsync', [('string', 'roleId', 'roleguid')], None, 'Enumerate one role\'s mappings.'),
            ('many', 'EnumerateByPermissionAsync', [('string', 'permissionId', 'permissionguid')], None, 'Enumerate one permission\'s mappings.')]),
 E(name='UserRoleAssignment', plural='UserRoleAssignments', table='userroleassignments', idm='UserRoleAssignmentId', scope='tenant', desc='a role assignment binding a user to a role at a scope',
   extra_usings=['PepperX.Warden.Core.Enums'],
   fields=[F('UserId', 'userguid', 'string', doc='User.'),
           F('RoleId', 'roleguid', 'string', null=True, doc='Role by ID, or null when <see cref="RoleName"/> is used.'),
           F('RoleName', 'rolename', 'string', null=True, doc='Role by name (the fallback for built-ins), or null.'),
           F('ResourceScope', 'resourcescope', 'enum:ResourceScopeEnum', doc='Tenant or resource scope.', default='ResourceScopeEnum.Tenant'),
           F('ResourceId', 'resourceguid', 'string', null=True, doc='The resource for a resource-scoped assignment, or null.'),
           F('InheritsToChildren', 'inheritstochildren', 'bool', doc='Whether a tenant-scoped assignment also covers resources inside the tenant.', default='true')],
   lookups=[('many', 'EnumerateByUserAsync', [('string', 'userId', 'userguid')], None, 'Enumerate one user\'s assignments.')]),
 E(name='UserRoleMap', plural='UserRoleMaps', table='userrolemaps', idm='UserRoleMapId', scope='tenant', desc='a legacy tenant-wide user-to-role mapping',
   fields=[F('UserId', 'userguid', 'string', doc='User.'), F('RoleId', 'roleguid', 'string', doc='Role.')],
   lookups=[('many', 'EnumerateByUserAsync', [('string', 'userId', 'userguid')], None, 'Enumerate one user\'s mappings.')]),
 E(name='CredentialScopeAssignment', plural='CredentialScopeAssignments', table='credentialscopeassignments', idm='CredentialScopeAssignmentId', scope='tenant', desc='a scope grant on a credential: a role, or direct resource types and operations, at a scope',
   extra_usings=['PepperX.Warden.Core.Enums'],
   fields=[F('CredentialId', 'credentialguid', 'string', doc='Credential.'),
           F('RoleId', 'roleguid', 'string', null=True, doc='Role by ID, or null.'),
           F('RoleName', 'rolename', 'string', null=True, doc='Role by name, or null.'),
           F('ResourceScope', 'resourcescope', 'enum:ResourceScopeEnum', doc='Tenant or resource scope.', default='ResourceScopeEnum.Tenant'),
           F('ResourceId', 'resourceguid', 'string', null=True, doc='The resource for a resource-scoped grant, or null.')],
   children=[Child('OperationTypes', 'credentialscopeoperations', 'assignmentguid', 'operationtype', 'OperationTypeEnum', 'cso_', 'Direct operations granted (with <see cref="ResourceTypes"/>), for a grant without a role.'),
             Child('ResourceTypes', 'credentialscoperesourcetypes', 'assignmentguid', 'resourcetype', 'ResourceTypeEnum', 'csr_', 'Direct resource types granted, for a grant without a role.')],
   lookups=[('many', 'EnumerateByCredentialAsync', [('string', 'credentialId', 'credentialguid')], None, 'Enumerate one credential\'s grants.')]),
]

TENANT_TABLES = ['credentialscopeoperations', 'credentialscoperesourcetypes', 'credentialscopeassignments', 'rolepermissionmaps',
                 'permissionresourcetypes', 'permissionoperationtypes', 'permissions', 'userroleassignments', 'userrolemaps',
                 'authsessions', 'credentials', 'userroles', 'users']

def expand_cascade(e):
    out = []
    for c in e.cascade:
        if '{t}' in c:
            out += [c.replace('{t}', t) for t in TENANT_TABLES]
        else:
            out.append(c)
    return out

def tenant_nullable(e): return e.scope in ('builtin', 'session')
def has_tenant(e): return e.scope != 'global'

def all_fields(e):
    f = [F('Id', 'guid', 'string', doc='Identifier (<c>' + '' + '</c>).')]
    if has_tenant(e): f.append(F('TenantId', 'tenantguid', 'string', null=tenant_nullable(e), doc='Owning tenant' + (', or null for a built-in record.' if e.scope == 'builtin' else (', or null for an administrator session.' if e.scope == 'session' else '.'))))
    f += e.fields
    if e.protected: f.append(F('IsProtected', 'isprotected', 'bool', doc='Protected records cannot be deleted or renamed.'))
    f += [F('Active', 'active', 'bool', doc='Whether the record is in effect.', default='true'),
          F('CreatedUtc', 'createdutc', 'DateTime', doc='Creation time (UTC).', default='DateTime.UtcNow'),
          F('LastUpdateUtc', 'lastupdateutc', 'DateTime', doc='Last update time (UTC).', default='DateTime.UtcNow')]
    return f

# Validate spec against the schema.
for e in ENTITIES:
    cols = TABLES[e.table]
    for f in all_fields(e):
        assert f.col in cols, (e.table, f.col)
    for f in cols:
        if f == 'id': continue
        assert f in [x.col for x in all_fields(e)], ('unmapped', e.table, f)
    for ch in e.children:
        assert set(TABLES[ch.table]) >= {'guid', 'tenantguid', ch.fk, ch.col, 'active', 'createdutc', 'lastupdateutc'}, ch.table

def cstype(f):
    t = f.ctype
    if t.startswith('enum:'): t = t[5:]
    return t + ('?' if f.null else '')

def write(path, text):
    full = os.path.join(CORE, path)
    os.makedirs(os.path.dirname(full), exist_ok=True)
    assert '\u2014' not in text and '\u2013' not in text
    open(full, 'w').write(text)

def ns_usings(lst):
    return ''.join('    using ' + u + ';\n' for u in lst)

def nspace(path): return 'PepperX.Warden.Core.' + path

# ---------------- Models ----------------
for e in ENTITIES:
    props = []
    for f in all_fields(e):
        if f.prop == 'Id':
            init = 'IdGenerator.' + e.idm + '()'
            doc = 'Identifier, a 24-character PrettyId. Generated on construction.'
        else:
            doc = f.doc
            if f.default: init = f.default
            elif f.null: init = 'null'
            elif f.ctype == 'string': init = 'String.Empty'
            elif f.ctype == 'bool': init = 'false'
            elif f.ctype == 'DateTime': init = 'DateTime.UtcNow'
            else: raise Exception(f.prop)
        attr = '        [JsonIgnore]\n' if f.ignore else ''
        props.append('        /// <summary>\n        /// ' + doc + '\n        /// </summary>\n' + attr + '        public ' + cstype(f) + ' ' + f.prop + ' { get; set; } = ' + init + ';\n')
    for ch in e.children:
        props.append('        /// <summary>\n        /// ' + ch.doc + ' Never null.\n        /// </summary>\n        public List<' + ch.enum + '> ' + ch.prop + '\n        {\n            get\n            {\n                return _' + ch.prop + ';\n            }\n            set\n            {\n                _' + ch.prop + ' = value ?? new List<' + ch.enum + '>();\n            }\n        }\n')
    priv = ''.join('        private List<' + ch.enum + '> _' + ch.prop + ' = new List<' + ch.enum + '>();\n' for ch in e.children)
    us = ['System']
    if e.children: us.append('System.Collections.Generic')
    us.append('System.Text.Json.Serialization')
    if any(f.ctype.startswith('enum:') for f in e.fields) or e.children: us.append('PepperX.Warden.Core.Enums')
    us.append('PepperX.Warden.Core.Helpers')
    body = '\n'.join(props) + ('\n' + priv if priv else '')
    write('Models/' + e.name + '.cs', 'namespace PepperX.Warden.Core.Models\n{\n' + ns_usings(us) + '\n    /// <summary>\n    /// ' + e.desc[0].upper() + e.desc[1:] + ' (<c>' + e.table + '</c>).\n    /// </summary>\n    public class ' + e.name + '\n    {\n' + body + '    }\n}\n')

# ---------------- Converters ----------------
for e in ENTITIES:
    reads = []
    for f in all_fields(e):
        c = '"' + f.col + '"'
        if f.ctype == 'string': r = ('RowReader.GetString(row, ' + c + ')') if f.null else ('RowReader.GetRequiredString(row, ' + c + ')')
        elif f.ctype == 'bool': r = 'RowReader.GetBoolean(row, ' + c + ')'
        elif f.ctype == 'DateTime': r = ('RowReader.GetNullableDateTime(row, ' + c + ')') if f.null else ('RowReader.GetDateTime(row, ' + c + ')')
        elif f.ctype.startswith('enum:'): r = 'Enum.Parse<' + f.ctype[5:] + '>(RowReader.GetRequiredString(row, ' + c + '), true)'
        reads.append('            obj.' + f.prop + ' = ' + r + ';\n')
    binds = ''.join('                .With("' + f.col + '", obj.' + f.prop + ')\n' for f in all_fields(e))
    us = ['System', 'System.Data']
    if any(f.ctype.startswith('enum:') for f in all_fields(e)): us.append('PepperX.Warden.Core.Enums')
    us.append('PepperX.Warden.Core.Models')
    write('Database/Converters/' + e.name + 'Converter.cs', 'namespace PepperX.Warden.Core.Database.Converters\n{\n' + ns_usings(us) + '''
    /// <summary>
    /// Maps <c>''' + e.table + '''</c> rows to <see cref="''' + e.name + '''"/> and binds its columns as statement parameters (named after
    /// the columns). Provider-neutral: <see cref="RowReader"/> absorbs each provider's column types.
    /// </summary>
    public static class ''' + e.name + '''Converter
    {
        /// <summary>
        /// Map a row.
        /// </summary>
        /// <param name="row">Row with every column.</param>
        /// <returns>The record. Never null.</returns>
        public static ''' + e.name + ''' FromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            ''' + e.name + ''' obj = new ''' + e.name + '''();
''' + ''.join(reads) + '''            return obj;
        }

        /// <summary>
        /// Bind every column of a record as a parameter.
        /// </summary>
        /// <param name="statement">Statement.</param>
        /// <param name="obj">Record.</param>
        /// <returns>The statement.</returns>
        public static SqlStatement Bind(SqlStatement statement, ''' + e.name + ''' obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
''' + binds.rstrip('\n') + ''';
        }
    }
}
''')

# ---------------- Interfaces ----------------
def p_tenant(e): return [('string', 'tenantId', 'Tenant ID.')] if has_tenant(e) else []
def sig(params): return ', '.join(t + ' ' + n for t, n, _ in params)

def method(doc, params, ret, name, retdoc, throws=None):
    d = '        /// <summary>\n        /// ' + doc + '\n        /// </summary>\n'
    for t, n, pd in params: d += '        /// <param name="' + n + '">' + pd + '</param>\n'
    d += '        /// <param name="token">Cancellation token.</param>\n        /// <returns>' + retdoc + '</returns>\n'
    if throws: d += throws
    return d, '        Task<' + ret + '> ' + name + '(' + (sig(params) + ', ' if params else '') + 'CancellationToken token = default)'

def interface_methods(e):
    N, ms = e.name, []
    Q = '<see cref="EnumerationQuery"/>'
    tn = 'tenant' if has_tenant(e) else ''
    enum_throw = '        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>\n'
    ms.append(('Create', method('Create a record' + (' (built-in when its tenant is null)' if e.scope == 'builtin' else '') + ' in one transaction' + (' that also increments the authorization version' if e.scope != 'session' else '') + '.', [('' + N, 'obj', 'Record.')], N, 'CreateAsync', 'The stored record. Never null.')))
    if e.scope == 'global':
        ms.append(('Read', method('Read a record by ID.', [('string', 'id', 'ID.')], N + '?', 'ReadAsync', 'The record, or null.')))
    else:
        ms.append(('Read', method('Read a record by ID within a tenant.', p_tenant(e) + [('string', 'id', 'ID.')], N + '?', 'ReadAsync', 'The record, or null when it does not exist in that tenant.')))
    if e.scope == 'builtin':
        ms.append(('ReadBuiltIn', method('Read a built-in record (null tenant) by ID.', [('string', 'id', 'ID.')], N + '?', 'ReadBuiltInAsync', 'The record, or null.')))
    ms.append(('Update', method('Update every column except the ID, tenant, and creation time; sets the last update time. The record is matched by ID ' + ('within its tenant' if has_tenant(e) else '') + '.', [(N, 'obj', 'Record.')], N + '?', 'UpdateAsync', 'The stored record, or null when it does not exist' + (' in that tenant' if has_tenant(e) else '') + '.')))
    if e.scope == 'global':
        ms.append(('Delete', method('Delete a record and everything beneath it, in one transaction.', [('string', 'id', 'ID.')], 'bool', 'DeleteAsync', 'True when the record existed.')))
    else:
        ms.append(('Delete', method('Delete a record and everything beneath it within a tenant, in one transaction.', p_tenant(e) + [('string', 'id', 'ID.')], 'bool', 'DeleteAsync', 'True when the record existed in that tenant.')))
    if e.scope == 'builtin':
        ms.append(('DeleteBuiltIn', method('Delete a built-in record (null tenant) and its built-in mappings.', [('string', 'id', 'ID.')], 'bool', 'DeleteBuiltInAsync', 'True when the record existed.')))
    if e.scope == 'global':
        ms.append(('Enumerate', method('Enumerate every record. A system method.', [('EnumerationQuery', 'query', 'Query.')], 'EnumerationResult<' + N + '>', 'EnumerateAsync', 'One page. Never null.', enum_throw)))
    else:
        ms.append(('Enumerate', method('Enumerate one tenant\'s records.', p_tenant(e) + [('EnumerationQuery', 'query', 'Query.')], 'EnumerationResult<' + N + '>', 'EnumerateAsync', 'One page. Never null.', enum_throw)))
    if e.scope == 'builtin':
        ms.append(('EnumerateBuiltIn', method('Enumerate built-in records (null tenant).', [('EnumerationQuery', 'query', 'Query.')], 'EnumerationResult<' + N + '>', 'EnumerateBuiltInAsync', 'One page. Never null.', enum_throw)))
    for kind, name, params, pred, doc in e.lookups:
        lp = [(t, n, n[0].upper() + n[1:] + '.') for t, n, c in params]
        glob = pred == 'global' or e.scope == 'global'
        pre = [] if glob else p_tenant(e)
        if kind == 'one':
            if not lp: lp = [('string', 'id', 'ID.')]
            ms.append((name, method(doc, pre + lp, N + '?', name, 'The record, or null.')))
            if e.scope == 'builtin':
                ms.append((name.replace('Read', 'ReadBuiltIn'), method(doc.rstrip('.') + ' among built-in records.', lp, N + '?', name.replace('Read', 'ReadBuiltIn'), 'The record, or null.')))
        else:
            ms.append((name, method(doc, pre + lp + [('EnumerationQuery', 'query', 'Query.')], 'EnumerationResult<' + N + '>', name, 'One page. Never null.', enum_throw)))
            if e.scope == 'builtin':
                ms.append((name.replace('Enumerate', 'EnumerateBuiltIn'), method(doc.rstrip('.') + ' among built-in records.', lp + [('EnumerationQuery', 'query', 'Query.')], 'EnumerationResult<' + N + '>', name.replace('Enumerate', 'EnumerateBuiltIn'), 'One page. Never null.', enum_throw)))
    for name, params, sql, scope, doc in e.customs:
        lp = [(t, n, n[0].upper() + n[1:] + '.') for t, n, c in params]
        pre = [('string', 'id', 'ID.')] if scope == 'globalid' else p_tenant(e) + [('string', 'id', 'ID.')]
        ms.append((name, method(doc, pre + lp, 'bool', name, 'True when the record was found.')))
    if getattr(e, 'revokes', False):
        rv = [('string', 'reason', 'Revocation reason.')]
        ms.append(('RevokeAsync', method('Revoke one session by ID in any tenant (a system method). Increments the authorization version.', [('string', 'id', 'ID.')] + rv, 'int', 'RevokeAsync', 'Sessions revoked (0 or 1).')))
        ms.append(('RevokeByUserAsync', method('Revoke every live session of a user.', p_tenant(e) + [('string', 'userId', 'User ID.')] + rv, 'int', 'RevokeByUserAsync', 'Sessions revoked.')))
        ms.append(('RevokeByCredentialAsync', method('Revoke every live session of a credential.', p_tenant(e) + [('string', 'credentialId', 'Credential ID.')] + rv, 'int', 'RevokeByCredentialAsync', 'Sessions revoked.')))
        ms.append(('RevokeByTenantAsync', method('Revoke every live session in a tenant.', p_tenant(e) + rv, 'int', 'RevokeByTenantAsync', 'Sessions revoked.')))
        ms.append(('RevokeByAdministratorAsync', method('Revoke every live session of an administrator (a system method).', [('string', 'administratorId', 'Administrator ID.')] + rv, 'int', 'RevokeByAdministratorAsync', 'Sessions revoked.')))
        ms.append(('DeleteExpiredAsync', method('Delete sessions that expired or were revoked before a time (a system method).', [('DateTime', 'beforeUtc', 'Cutoff (UTC).')], 'int', 'DeleteExpiredAsync', 'Sessions deleted.')))
    return ms

for e in ENTITIES:
    ms = interface_methods(e)
    body = '\n'.join(d + s + ';\n' for _, (d, s) in ms)
    us = ['System', 'System.Threading', 'System.Threading.Tasks', 'PepperX.Warden.Core.Models', 'PepperX.Warden.Core.Requests', 'PepperX.Warden.Core.Responses']
    scope_doc = {'global': 'These records have no tenant; every method is a system method.',
                 'tenant': 'Every method takes the tenant ID first and never reads or writes another tenant\'s rows; methods documented as system methods are the only exceptions.',
                 'builtin': 'Every tenant method takes the tenant ID first and never reads or writes another tenant\'s rows; built-in records (null tenant) have their own <c>BuiltIn</c> methods.',
                 'session': 'Every tenant method takes the tenant ID first and never reads or writes another tenant\'s rows; methods documented as system methods are the only exceptions.'}[e.scope]
    write('Database/Interfaces/I' + e.name + 'Methods.cs', 'namespace PepperX.Warden.Core.Database.Interfaces\n{\n' + ns_usings(us) + '\n    /// <summary>\n    /// Data access for <see cref="' + e.name + '"/> (<c>' + e.table + '</c>). ' + scope_doc + '\n    /// </summary>\n    public interface I' + e.name + 'Methods\n    {\n' + body + '    }\n}\n')

# ---------------- Queries ----------------
def columns(e): return ', '.join(f.col for f in all_fields(e))

def scope_pred(e, builtin=False):
    if e.scope == 'global': return ''
    if builtin: return 'tenantguid IS NULL'
    return 'tenantguid = @tenantguid'

def where(*parts):
    parts = [p for p in parts if p]
    return (' WHERE ' + ' AND '.join(parts)) if parts else ''

def queries(e, P):
    cols = columns(e)
    q = {}
    q['Columns'] = cols
    q['Insert'] = 'INSERT INTO ' + e.table + ' (' + cols + ') VALUES (' + ', '.join('@' + f.col for f in all_fields(e)) + ')'
    upd = ', '.join(f.col + ' = @' + f.col for f in all_fields(e) if f.col not in ('guid', 'tenantguid', 'createdutc'))
    q['Update'] = 'UPDATE ' + e.table + ' SET ' + upd + where(scope_pred(e), 'guid = @guid')
    q['Select'] = 'SELECT ' + cols + ' FROM ' + e.table + where(scope_pred(e), 'guid = @guid')
    q['Delete'] = 'DELETE FROM ' + e.table + where(scope_pred(e), 'guid = @guid')
    if e.scope == 'builtin':
        q['UpdateBuiltIn'] = 'UPDATE ' + e.table + ' SET ' + upd + where(scope_pred(e, True), 'guid = @guid')
        q['SelectBuiltIn'] = 'SELECT ' + cols + ' FROM ' + e.table + where(scope_pred(e, True), 'guid = @guid')
        q['DeleteBuiltIn'] = 'DELETE FROM ' + e.table + where(scope_pred(e, True), 'guid = @guid')
    if e.scope == 'session' or any(l[3] == 'global' and l[1] == 'ReadAsync' for l in e.lookups):
        q['SelectById'] = 'SELECT ' + cols + ' FROM ' + e.table + ' WHERE guid = @guid'
    for kind, name, params, pred, doc in e.lookups:
        if kind != 'one' or not params: continue
        key = name[:-5]
        p2 = pred if pred not in (None, 'global') else ' AND '.join(c + ' = @' + c for t, n, c in params)
        q[key] = 'SELECT ' + cols + ' FROM ' + e.table + where('' if pred == 'global' else scope_pred(e), p2)
        if e.scope == 'builtin':
            q[key.replace('Read', 'ReadBuiltIn')] = 'SELECT ' + cols + ' FROM ' + e.table + where(scope_pred(e, True), p2)
    for name, params, sql, scope, doc in e.customs:
        q[name[:-5]] = sql
    for i, c in enumerate(expand_cascade(e)):
        q['Cascade' + str(i)] = c
    for i, c in enumerate(e.cascade_builtin):
        q['CascadeBuiltIn' + str(i)] = c
    for ch in e.children:
        q['Insert' + ch.prop] = 'INSERT INTO ' + ch.table + ' (guid, tenantguid, ' + ch.fk + ', ' + ch.col + ', active, createdutc, lastupdateutc) VALUES (@guid, @tenantguid, @parent, @value, @active, @now, @now)'
        q['Delete' + ch.prop] = 'DELETE FROM ' + ch.table + ' WHERE ' + ch.fk + ' = @guid'
        q['Select' + ch.prop] = 'SELECT ' + ch.fk + ' AS parent, ' + ch.col + ' AS value FROM ' + ch.table + ' WHERE ' + ch.fk + ' IN ({0}) ORDER BY id'
    if getattr(e, 'revokes', False):
        s = 'UPDATE authsessions SET revokedutc = @now, revocationreason = @reason, active = @inactive, lastupdateutc = @now WHERE revokedutc IS NULL AND '
        q['Revoke'] = s + 'guid = @guid'
        q['RevokeByUser'] = s + 'tenantguid = @tenantguid AND userguid = @userguid'
        q['RevokeByCredential'] = s + 'tenantguid = @tenantguid AND credentialguid = @credentialguid'
        q['RevokeByTenant'] = s + 'tenantguid = @tenantguid'
        q['RevokeByAdministrator'] = s + 'administratorguid = @administratorguid'
        q['CountLive'] = 'SELECT COUNT(*) AS c FROM authsessions WHERE revokedutc IS NULL AND '
        q['DeleteExpired'] = 'DELETE FROM authsessions WHERE expiresutc < @before OR revokedutc < @before'
        q['CountExpired'] = 'SELECT COUNT(*) AS c FROM authsessions WHERE expiresutc < @before OR revokedutc < @before'
    q['Paging'] = PAGING[P]
    return q

for P in PROVIDERS:
    for e in ENTITIES:
        q = queries(e, P)
        body = []
        for k, v in q.items():
            if k.startswith('Cascade'): doc = 'Cascade step ' + k[7:] + ' of a delete (children before parents).'
            elif k == 'Columns': doc = 'Every column, in model order.'
            elif k == 'Paging': doc = 'Paging clause for enumerations.'
            elif k.startswith('Select') and '{0}' in v: doc = 'Children of several parents; <c>{0}</c> is the parameter list.'
            else: doc = k + '.'
            body.append('        /// <summary>\n        /// ' + doc + '\n        /// </summary>\n        public const string ' + k + ' = "' + esc(v) + '";\n')
        write('Database/' + P + '/Queries/' + P + e.name + 'Queries.cs', 'namespace PepperX.Warden.Core.Database.' + P + '.Queries\n{\n    /// <summary>\n    /// ' + PNAME[P] + ' SQL for <c>' + e.table + '</c>. Parameters are named after columns.\n    /// </summary>\n    public static class ' + P + e.name + 'Queries\n    {\n' + '\n'.join(body) + '    }\n}\n')
    write('Database/' + P + '/Queries/' + P + 'AuthzVersionQueries.cs', 'namespace PepperX.Warden.Core.Database.' + P + '''.Queries
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// ''' + PNAME[P] + ''' SQL for <c>authzversion</c>, the monotonic authorization counters (W5.8).
    /// </summary>
    public static class ''' + P + '''AuthzVersionQueries
    {
        /// <summary>
        /// Read one counter.
        /// </summary>
        public const string Select = "SELECT version FROM authzversion WHERE scope = @scope";

        /// <summary>
        /// Increment one counter, creating it at 1.
        /// </summary>
        public const string Increment = "''' + esc(BUMP[P]) + '''";

        /// <summary>
        /// Build the increment statement for a scope.
        /// </summary>
        /// <param name="scope">A tenant ID, or <c>_global</c>.</param>
        /// <returns>The statement.</returns>
        public static SqlStatement IncrementStatement(string scope)
        {
            return new SqlStatement(Increment).With("scope", scope).With("now", DateTime.UtcNow);
        }

        /// <summary>
        /// Most scopes read by one <see cref="SelectManyStatement"/>, well under every provider's parameter limit.
        /// </summary>
        public const int SelectManyBatch = 500;

        /// <summary>
        /// Build a statement that reads several counters (<c>scope</c>, <c>version</c>).
        /// </summary>
        /// <param name="scopes">Scopes; at most <see cref="SelectManyBatch"/>, at least one.</param>
        /// <returns>The statement.</returns>
        public static SqlStatement SelectManyStatement(IReadOnlyList<string> scopes)
        {
            StringBuilder sb = new StringBuilder("SELECT scope, version FROM authzversion WHERE scope IN (");
            for (int i = 0; i < scopes.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append("@s").Append(i);
            }

            sb.Append(')');
            SqlStatement statement = new SqlStatement(sb.ToString());
            for (int i = 0; i < scopes.Count; i++) statement.With("s" + i, scopes[i]);
            return statement;
        }
    }
}
''')

# ---------------- Implementations ----------------
def impl(e, P):
    N, Q = e.name, P + e.name + 'Queries'
    A = P + 'AuthzVersionQueries'
    lines = []
    def m(s): lines.append(s)
    tenant_arg = 'tenantId' if has_tenant(e) else None
    def bump_expr(objexpr):
        if e.bump == 'global': return '"_global"'
        if e.bump == 'self': return objexpr + '.Id'
        if tenant_nullable(e): return objexpr + '.TenantId ?? AuthzScopes.Global'
        return objexpr + '.TenantId'
    plan_cols = 'new EnumerationPlan("' + e.table + '", ' + Q + '.Columns, {pred}, ' + ('"' + e.namecol + '"' if e.namecol else 'null') + ', new string[] { ' + ', '.join('"' + s + '"' for s in e.search) + ' }, ' + Q + '.Paging)'
    ms = interface_methods(e)
    out = []
    for key, (doc, s) in ms:
        decl = s.strip().replace('Task<', 'async Task<', 1)
        decl = '        /// <inheritdoc />\n        public ' + decl
        b = []
        if key == 'Create':
            b.append('ArgumentNullException.ThrowIfNull(obj);')
            if e.scope == 'tenant': b.append('if (String.IsNullOrEmpty(obj.TenantId)) throw new ArgumentException("A tenant ID is required.", nameof(obj));')
            b.append('List<SqlStatement> batch = new List<SqlStatement>();')
            b.append(N + 'Converter.Bind(new SqlStatement(' + Q + '.Insert), obj);'.replace(N + 'Converter.Bind', 'batch.Add(' + N + 'Converter.Bind') .replace(');', '));', 1) if False else 'batch.Add(' + N + 'Converter.Bind(new SqlStatement(' + Q + '.Insert), obj));')
            for ch in e.children: b.append('AddChildren(batch, obj);'); break
            if e.scope != 'session': b.append('batch.Add(' + A + '.IncrementStatement(' + bump_expr('obj') + '));')
            b.append('await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);')
            if e.scope == 'global': rd = 'ReadAsync(obj.Id, token)'
            elif e.scope == 'builtin': rd = '(obj.TenantId == null ? ReadBuiltInAsync(obj.Id, token) : ReadAsync(obj.TenantId, obj.Id, token))'
            elif e.scope == 'session': rd = 'ReadAsync(obj.Id, token)'
            else: rd = 'ReadAsync(obj.TenantId, obj.Id, token)'
            b.append(N + '? created = await ' + rd + '.ConfigureAwait(false);')
            b.append('return created ?? throw new DatabaseException("' + N + ' " + obj.Id + " was not found after insert.");')
        elif key in ('Read', 'ReadBuiltIn') or (key == 'ReadAsync' and False):
            if key == 'Read' and has_tenant(e):
                b.append('return await ReadOneAsync(new SqlStatement(' + Q + '.Select).With("tenantguid", tenantId).With("guid", id), token).ConfigureAwait(false);')
            elif key == 'Read':
                b.append('return await ReadOneAsync(new SqlStatement(' + Q + '.Select).With("guid", id), token).ConfigureAwait(false);')
            else:
                b.append('return await ReadOneAsync(new SqlStatement(' + Q + '.SelectBuiltIn).With("guid", id), token).ConfigureAwait(false);')
        elif key == 'Update':
            b.append('ArgumentNullException.ThrowIfNull(obj);')
            b.append('obj.LastUpdateUtc = DateTime.UtcNow;')
            b.append('List<SqlStatement> batch = new List<SqlStatement>();')
            if e.scope == 'builtin':
                b.append('string sql = obj.TenantId == null ? ' + Q + '.UpdateBuiltIn : ' + Q + '.Update;')
                b.append(N + '? existing = obj.TenantId == null ? await ReadBuiltInAsync(obj.Id, token).ConfigureAwait(false) : await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);')
            elif e.scope == 'global':
                b.append('string sql = ' + Q + '.Update;')
                b.append(N + '? existing = await ReadAsync(obj.Id, token).ConfigureAwait(false);')
            elif e.scope == 'session':
                b.append('if (obj.TenantId == null) throw new ArgumentException("Administrator sessions change only through the revoke and touch methods.", nameof(obj));')
                b.append('string sql = ' + Q + '.Update;')
                b.append(N + '? existing = await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);')
            else:
                b.append('string sql = ' + Q + '.Update;')
                b.append(N + '? existing = await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);')
            b.append('if (existing == null) return null;')
            b.append('batch.Add(' + N + 'Converter.Bind(new SqlStatement(sql), obj));')
            for ch in e.children:
                b.append('batch.Add(new SqlStatement(' + Q + '.Delete' + ch.prop + ').With("guid", obj.Id));')
            if e.children: b.append('AddChildren(batch, obj);')
            if e.scope != 'session' or True: b.append('batch.Add(' + A + '.IncrementStatement(' + bump_expr('obj') + '));')
            b.append('await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);')
            if e.scope == 'global': rd = 'ReadAsync(obj.Id, token)'
            elif e.scope == 'builtin': rd = '(obj.TenantId == null ? ReadBuiltInAsync(obj.Id, token) : ReadAsync(obj.TenantId, obj.Id, token))'
            elif e.scope == 'session': rd = 'ReadAsync(obj.Id, token)'
            else: rd = 'ReadAsync(obj.TenantId, obj.Id, token)'
            b.append('return await ' + rd + '.ConfigureAwait(false);')
        elif key in ('Delete', 'DeleteBuiltIn'):
            bi = key == 'DeleteBuiltIn'
            if e.scope == 'global' or bi:
                b.append(N + '? existing = await ' + ('ReadBuiltInAsync' if bi else 'ReadAsync') + '(id, token).ConfigureAwait(false);')
            else:
                b.append(N + '? existing = await ReadAsync(tenantId, id, token).ConfigureAwait(false);')
            b.append('if (existing == null) return false;')
            b.append('List<SqlStatement> batch = new List<SqlStatement>();')
            casc = e.cascade_builtin if bi else expand_cascade(e)
            pref = 'CascadeBuiltIn' if bi else 'Cascade'
            for i, c in enumerate(casc):
                st = 'new SqlStatement(' + Q + '.' + pref + str(i) + ').With("guid", id)'
                if '@tenantguid' in c: st += '.With("tenantguid", tenantId)'
                b.append('batch.Add(' + st + ');')
            for ch in e.children:
                b.append('batch.Add(new SqlStatement(' + Q + '.Delete' + ch.prop + ').With("guid", id));')
            st = 'new SqlStatement(' + Q + '.' + ('DeleteBuiltIn' if bi else 'Delete') + ').With("guid", id)'
            if has_tenant(e) and not bi: st += '.With("tenantguid", tenantId)'
            b.append('batch.Add(' + st + ');')
            b.append('batch.Add(' + A + '.IncrementStatement(' + bump_expr('existing') + '));')
            b.append('await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);')
            b.append('return true;')
        elif key in ('Enumerate', 'EnumerateBuiltIn'):
            if key == 'EnumerateBuiltIn': pred, w = '"tenantguid IS NULL"', ''
            elif has_tenant(e): pred, w = '"tenantguid = @tenantguid"', '.With("tenantguid", tenantId)'
            else: pred, w = 'String.Empty', ''
            b.append('EnumerationPlan plan = ' + plan_cols.replace('{pred}', pred) + w + ';')
            b.append('return await EnumerateAsync(plan, query, token).ConfigureAwait(false);')
        elif key.startswith('Revoke'):
            arg = {'RevokeAsync': ('Revoke', [('guid', 'id')]), 'RevokeByUserAsync': ('RevokeByUser', [('tenantguid', 'tenantId'), ('userguid', 'userId')]),
                   'RevokeByCredentialAsync': ('RevokeByCredential', [('tenantguid', 'tenantId'), ('credentialguid', 'credentialId')]),
                   'RevokeByTenantAsync': ('RevokeByTenant', [('tenantguid', 'tenantId')]), 'RevokeByAdministratorAsync': ('RevokeByAdministrator', [('administratorguid', 'administratorId')])}[key]
            qn, ps = arg
            withs = ''.join('.With("' + c + '", ' + v + ')' for c, v in ps)
            cond = q_cache[(P, e.name)][qn].split('revokedutc IS NULL AND ', 1)[1]
            b.append('DateTime now = DateTime.UtcNow;')
            b.append('SqlStatement count = new SqlStatement(' + Q + '.CountLive + "' + esc(cond) + '")' + withs + ';')
            b.append('DataTable live = await _Database.ExecuteAsync(count, false, token).ConfigureAwait(false);')
            b.append('int revoked = (int)RowReader.GetInt64(live.Rows[0], "c");')
            b.append('if (revoked == 0) return 0;')
            scope = 'tenantId' if 'tenantguid' in [c for c, v in ps] else 'AuthzScopes.Global'
            if key == 'RevokeAsync':
                b.append(N + '? session = await ReadAsync(id, token).ConfigureAwait(false);')
                scope = 'session?.TenantId ?? AuthzScopes.Global'
            b.append('List<SqlStatement> batch = new List<SqlStatement>();')
            b.append('batch.Add(new SqlStatement(' + Q + '.' + qn + ')' + withs + '.With("now", now).With("reason", reason).With("inactive", false));')
            b.append('batch.Add(' + A + '.IncrementStatement(' + scope + '));')
            b.append('await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);')
            b.append('return revoked;')
        elif key == 'DeleteExpiredAsync':
            b.append('DataTable count = await _Database.ExecuteAsync(new SqlStatement(' + Q + '.CountExpired).With("before", beforeUtc), false, token).ConfigureAwait(false);')
            b.append('int expired = (int)RowReader.GetInt64(count.Rows[0], "c");')
            b.append('if (expired == 0) return 0;')
            b.append('await _Database.ExecuteAsync(new SqlStatement(' + Q + '.DeleteExpired).With("before", beforeUtc), false, token).ConfigureAwait(false);')
            b.append('return expired;')
        else:
            found = False
            for kind, name, params, pred, ldoc in e.lookups:
                bname = name.replace('Read', 'ReadBuiltIn') if kind == 'one' else name.replace('Enumerate', 'EnumerateBuiltIn')
                if key not in (name, bname): continue
                found = True
                bi = key == bname and key != name
                glob = pred == 'global' or e.scope == 'global'
                withs = ''.join('.With("' + (c or n) + '", ' + n + ')' for t, n, c in params)
                if not glob and not bi: withs = '.With("tenantguid", tenantId)' + withs
                if kind == 'one':
                    if not params:
                        b.append('return await ReadOneAsync(new SqlStatement(' + Q + '.SelectById).With("guid", id), token).ConfigureAwait(false);')
                    else:
                        qk = name[:-5]
                        if bi: qk = qk.replace('Read', 'ReadBuiltIn')
                        b.append('return await ReadOneAsync(new SqlStatement(' + Q + '.' + qk + ')' + withs + ', token).ConfigureAwait(false);')
                else:
                    extra = ' AND '.join(c + ' = @' + c for t, n, c in params)
                    if bi: pr = '"tenantguid IS NULL AND ' + extra + '"'
                    elif glob: pr = '"' + extra + '"'
                    else: pr = '"tenantguid = @tenantguid AND ' + extra + '"'
                    b.append('EnumerationPlan plan = ' + plan_cols.replace('{pred}', pr) + withs + ';')
                    b.append('return await EnumerateAsync(plan, query, token).ConfigureAwait(false);')
            for name, params, sql, scope, cdoc in e.customs:
                if key != name: continue
                found = True
                withs = '.With("guid", id)' + ('' if scope == 'globalid' else '.With("tenantguid", tenantId)') + ''.join('.With("' + c + '", ' + n + ')' for t, n, c in params)
                if scope == 'globalid':
                    b.append(N + '? existing = await ReadAsync(id, token).ConfigureAwait(false);')
                else:
                    b.append(N + '? existing = await ReadAsync(tenantId, id, token).ConfigureAwait(false);')
                b.append('if (existing == null) return false;')
                b.append('await _Database.ExecuteAsync(new SqlStatement(' + Q + '.' + name[:-5] + ')' + withs + ', false, token).ConfigureAwait(false);')
                b.append('return true;')
            assert found, (e.name, key)
        if e.scope != 'global' and key in ('Read', 'Delete', 'Enumerate') and has_tenant(e):
            b.insert(0, 'ArgumentException.ThrowIfNullOrEmpty(tenantId);')
        out.append(decl + '\n        {\n' + ''.join('            ' + x + '\n' for x in b) + '        }\n')
    # helpers
    helpers = []
    loadc = ''
    if e.children:
        loadc = '            await LoadChildrenAsync(list, token).ConfigureAwait(false);\n'
    helpers.append('''        private async Task<''' + N + '''?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            List<''' + N + '''> list = new List<''' + N + '''> { ''' + N + '''Converter.FromRow(table.Rows[0]) };
''' + loadc + '''            return list[0];
        }
''')
    helpers.append('''        private async Task<EnumerationResult<''' + N + '''>> EnumerateAsync(EnumerationPlan plan, EnumerationQuery query, CancellationToken token)
        {
            EnumerationResult<''' + N + '''> result = await EnumerationExecutor.RunAsync(_Database, plan, query, ''' + N + '''Converter.FromRow, r => r.Id, token).ConfigureAwait(false);
''' + ('            await LoadChildrenAsync(result.Objects, token).ConfigureAwait(false);\n' if e.children else '') + '''            return result;
        }
''')
    if e.children:
        adds = ''
        loads = ''
        for ch in e.children:
            adds += '''            foreach (''' + ch.enum + ''' value in obj.''' + ch.prop + ''')
            {
                batch.Add(new SqlStatement(''' + Q + '''.Insert''' + ch.prop + ''')
                    .With("guid", IdGenerator.Generate("''' + ch.prefix + '''"))
                    .With("tenantguid", obj.TenantId)
                    .With("parent", obj.Id)
                    .With("value", value)
                    .With("active", true)
                    .With("now", now));
            }
'''
            loads += '''
            DataTable ''' + ch.prop[0].lower() + ch.prop[1:] + ''' = await _Database.ExecuteAsync(InList(''' + Q + '''.Select''' + ch.prop + ''', records), false, token).ConfigureAwait(false);
            foreach (DataRow row in ''' + ch.prop[0].lower() + ch.prop[1:] + '''.Rows)
            {
                ''' + N + '''? owner;
                if (byId.TryGetValue(RowReader.GetRequiredString(row, "parent"), out owner)) owner.''' + ch.prop + '''.Add(Enum.Parse<''' + ch.enum + '''>(RowReader.GetRequiredString(row, "value"), true));
            }
'''
        helpers.append('''        private static void AddChildren(List<SqlStatement> batch, ''' + N + ''' obj)
        {
            DateTime now = DateTime.UtcNow;
''' + adds + '''        }
''')
        helpers.append('''        private async Task LoadChildrenAsync(List<''' + N + '''> records, CancellationToken token)
        {
            if (records.Count == 0) return;
            Dictionary<string, ''' + N + '''> byId = new Dictionary<string, ''' + N + '''>(StringComparer.Ordinal);
            foreach (''' + N + ''' r in records)
            {
''' + ''.join('                r.' + ch.prop + '.Clear();\n' for ch in e.children) + '''                byId[r.Id] = r;
            }
''' + loads + '''        }
''')
        helpers.append('''        private static SqlStatement InList(string template, List<''' + N + '''> records)
        {
            List<string> names = new List<string>(records.Count);
            for (int i = 0; i < records.Count; i++) names.Add("@p" + i.ToString(CultureInfo.InvariantCulture));
            SqlStatement statement = new SqlStatement(String.Format(CultureInfo.InvariantCulture, template, String.Join(", ", names)));
            for (int i = 0; i < records.Count; i++) statement.With("p" + i.ToString(CultureInfo.InvariantCulture), records[i].Id);
            return statement;
        }
''')
    us = ['System', 'System.Collections.Generic', 'System.Data']
    if e.children: us.append('System.Globalization')
    us += ['System.Threading', 'System.Threading.Tasks', 'PepperX.Warden.Core.Database.Converters', 'PepperX.Warden.Core.Database.Interfaces', 'PepperX.Warden.Core.Database.' + P + '.Queries']
    if e.children: us += ['PepperX.Warden.Core.Enums', 'PepperX.Warden.Core.Helpers']
    us += ['PepperX.Warden.Core.Models', 'PepperX.Warden.Core.Requests', 'PepperX.Warden.Core.Responses']
    return 'namespace PepperX.Warden.Core.Database.' + P + '.Implementations\n{\n' + ns_usings(us) + '''
    /// <summary>
    /// ''' + PNAME[P] + ''' implementation of <see cref="I''' + N + '''Methods"/>. Writes run in one transaction with the
    /// authorization version increment. Thread-safe.
    /// </summary>
    public class ''' + P + N + '''Methods : I''' + N + '''Methods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public ''' + P + N + '''Methods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

''' + '\n'.join(out) + '\n' + '\n'.join(helpers) + '''    }
}
'''

q_cache = {}
for P in PROVIDERS:
    for e in ENTITIES:
        q_cache[(P, e.name)] = queries(e, P)
for P in PROVIDERS:
    for e in ENTITIES:
        write('Database/' + P + '/Implementations/' + P + e.name + 'Methods.cs', impl(e, P))
    write('Database/' + P + '/Implementations/' + P + 'AuthzVersionMethods.cs', 'namespace PepperX.Warden.Core.Database.' + P + '''.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Database.''' + P + '''.Queries;

    /// <summary>
    /// ''' + PNAME[P] + ''' implementation of <see cref="IAuthzVersionMethods"/>. Thread-safe.
    /// </summary>
    public class ''' + P + '''AuthzVersionMethods : IAuthzVersionMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public ''' + P + '''AuthzVersionMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<long> ReadAsync(string scope, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(scope);
            DataTable table = await _Database.ExecuteAsync(new SqlStatement(''' + P + '''AuthzVersionQueries.Select).With("scope", scope), false, token).ConfigureAwait(false);
            return table.Rows.Count == 0 ? 0 : RowReader.GetInt64(table.Rows[0], "version");
        }

        /// <inheritdoc />
        public async Task<long> IncrementAsync(string scope, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(scope);
            await _Database.ExecuteAsync(''' + P + '''AuthzVersionQueries.IncrementStatement(scope), false, token).ConfigureAwait(false);
            return await ReadAsync(scope, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Dictionary<string, long>> ReadManyAsync(IEnumerable<string> scopes, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(scopes);
            Dictionary<string, long> result = new Dictionary<string, long>(StringComparer.Ordinal);
            List<string> pending = new List<string>();
            foreach (string scope in scopes)
            {
                if (String.IsNullOrEmpty(scope) || result.ContainsKey(scope)) continue;
                result[scope] = 0;
                pending.Add(scope);
            }

            for (int start = 0; start < pending.Count; start += ''' + P + '''AuthzVersionQueries.SelectManyBatch)
            {
                List<string> batch = pending.GetRange(start, Math.Min(''' + P + '''AuthzVersionQueries.SelectManyBatch, pending.Count - start));
                DataTable table = await _Database.ExecuteAsync(''' + P + '''AuthzVersionQueries.SelectManyStatement(batch), false, token).ConfigureAwait(false);
                foreach (DataRow row in table.Rows)
                {
                    string? scope = RowReader.GetString(row, "scope");
                    if (scope != null && result.ContainsKey(scope)) result[scope] = RowReader.GetInt64(row, "version");
                }
            }

            return result;
        }
    }
}
''')
print('generated', len(ENTITIES), 'entities x', len(PROVIDERS), 'providers')
