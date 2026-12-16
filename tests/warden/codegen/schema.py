# Emits the four provider schema query classes for Warden (W2.4, W2.5). Run from repo root.
import os, sys
ROOT = sys.argv[1]

# column kinds: k64 (varchar 64), s(n) (varchar n), text, bool, dt, int, bigint, dbl
def C(name, kind, null=False, default=None): return (name, kind, null, default)
BASE = [C('guid','k64')]
TAIL = [C('active','bool',default='1'), C('createdutc','dt'), C('lastupdateutc','dt')]
PROT = [C('isprotected','bool',default='0')]

T = []  # (table, columns, indexes[(name, cols, unique)])
def table(name, cols, idx, prot=True, base=True, tail=True):
    full = (BASE if base else []) + cols + (PROT if prot else []) + (TAIL if tail else [])
    if base: idx = [('ux_' + name + '_guid', ['guid'], True)] + idx
    T.append((name, full, idx))

table('accounts', [C('name','s256')], [('ix_accounts_created',['createdutc','id'],False),('ix_accounts_name',['name','id'],False)])
table('tenants', [C('accountguid','k64',True),C('parentguid','k64',True),C('name','s256'),C('region','s64',True),C('s3basedomain','s256',True),C('restbasedomain','s256',True)],
      [('ix_tenants_created',['createdutc','id'],False),('ix_tenants_name',['name','id'],False),('ix_tenants_account',['accountguid'],False)])
pw = [C('passwordsha256','s128'),C('passwordsalt','s64'),C('passwordalgorithm','s32')]
table('admins', [C('accountguid','k64',True),C('firstname','s128'),C('lastname','s128'),C('email','s256')]+pw+[C('telephone','s64',True),C('additionaldata','text',True)],
      [('ux_admins_email',['email'],True),('ix_admins_created',['createdutc','id'],False)])
table('users', [C('tenantguid','k64'),C('firstname','s128'),C('lastname','s128'),C('email','s256')]+pw+[C('isadmin','bool',default='0'),C('istenantadmin','bool',default='0')],
      [('ux_users_tenant_email',['tenantguid','email'],True),('ix_users_tenant_created',['tenantguid','createdutc','id'],False),('ix_users_tenant_email',['tenantguid','email','id'],False)])
table('credentials', [C('tenantguid','k64'),C('userguid','k64',True),C('name','s256'),C('accesskey','k64'),C('secretkeyencrypted','text'),C('secretkeylast4','s8'),C('authmode','s32'),C('lastusedutc','dt',True),C('expiresutc','dt',True)],
      [('ux_credentials_accesskey',['accesskey'],True),('ux_credentials_tenant_accesskey',['tenantguid','accesskey'],True),('ix_credentials_tenant_created',['tenantguid','createdutc','id'],False),('ix_credentials_tenant_name',['tenantguid','name','id'],False),('ix_credentials_tenant_user',['tenantguid','userguid'],False)])
table('authsessions', [C('tenantguid','k64',True),C('accountguid','k64',True),C('administratorguid','k64',True),C('userguid','k64',True),C('credentialguid','k64',True),C('principaltype','s32'),C('authscheme','s32'),C('tokenid','k64'),C('sourceip','s64',True),C('useragent','s512',True),C('expiresutc','dt'),C('lastusedutc','dt',True),C('revokedutc','dt',True),C('revocationreason','s512',True)],
      [('ux_authsessions_tokenid',['tokenid'],True),('ix_authsessions_tenant_created',['tenantguid','createdutc','id'],False),('ix_authsessions_user',['tenantguid','userguid'],False),('ix_authsessions_credential',['tenantguid','credentialguid'],False),('ix_authsessions_expires',['expiresutc'],False)])
table('userroles', [C('tenantguid','k64',True),C('name','s128'),C('description','s512',True),C('isbuiltin','bool',default='0')],
      [('ix_userroles_tenant_created',['tenantguid','createdutc','id'],False),('ix_userroles_tenant_name',['tenantguid','name','id'],False)])
table('userroleassignments', [C('tenantguid','k64'),C('userguid','k64'),C('roleguid','k64',True),C('rolename','s128',True),C('resourcescope','s32'),C('resourceguid','k64',True),C('inheritstochildren','bool',default='1')],
      [('ix_ura_tenant_created',['tenantguid','createdutc','id'],False),('ix_ura_tenant_user',['tenantguid','userguid'],False),('ix_ura_tenant_role',['tenantguid','roleguid'],False),('ix_ura_tenant_resource',['tenantguid','resourceguid'],False)])
table('userrolemaps', [C('tenantguid','k64'),C('userguid','k64'),C('roleguid','k64')],
      [('ix_urm_tenant_created',['tenantguid','createdutc','id'],False),('ix_urm_tenant_user',['tenantguid','userguid'],False),('ix_urm_tenant_role',['tenantguid','roleguid'],False)])
table('credentialscopeassignments', [C('tenantguid','k64'),C('credentialguid','k64'),C('roleguid','k64',True),C('rolename','s128',True),C('resourcescope','s32'),C('resourceguid','k64',True)],
      [('ix_csa_tenant_created',['tenantguid','createdutc','id'],False),('ix_csa_tenant_credential',['tenantguid','credentialguid'],False),('ix_csa_tenant_resource',['tenantguid','resourceguid'],False)])
table('credentialscopeoperations', [C('tenantguid','k64'),C('assignmentguid','k64'),C('operationtype','s32')],
      [('ux_cso',['tenantguid','assignmentguid','operationtype'],True)])
table('credentialscoperesourcetypes', [C('tenantguid','k64'),C('assignmentguid','k64'),C('resourcetype','s64')],
      [('ux_csr',['tenantguid','assignmentguid','resourcetype'],True)])
table('permissions', [C('tenantguid','k64',True),C('name','s256'),C('permissiontype','s16')],
      [('ix_permissions_tenant_created',['tenantguid','createdutc','id'],False),('ix_permissions_tenant_name',['tenantguid','name','id'],False)])
table('permissionresourcetypes', [C('tenantguid','k64',True),C('permissionguid','k64'),C('resourcetype','s64')],
      [('ux_prt',['permissionguid','resourcetype'],True),('ix_prt_tenant',['tenantguid','permissionguid'],False)])
table('permissionoperationtypes', [C('tenantguid','k64',True),C('permissionguid','k64'),C('operationtype','s32')],
      [('ux_pot',['permissionguid','operationtype'],True),('ix_pot_tenant',['tenantguid','permissionguid'],False)])
table('rolepermissionmaps', [C('tenantguid','k64',True),C('roleguid','k64'),C('permissionguid','k64')],
      [('ix_rpm_tenant_created',['tenantguid','createdutc','id'],False),('ix_rpm_role',['roleguid'],False),('ix_rpm_permission',['permissionguid'],False)])
table('auditrecords', [C('eventtype','s64'),C('requestid','k64',True),C('correlationid','s128',True),C('traceid','s64',True),C('protocol','s16',True),C('authscheme','s32',True),C('principaltype','s32',True),C('principalguid','k64',True),C('sessionguid','k64',True),C('tenantguid','k64',True),C('resourceguid','k64',True),C('userguid','k64',True),C('credentialguid','k64',True),C('requesttype','s64',True),C('httpmethod','s16',True),C('urlpath','s2048',True),C('sourceip','s64',True),C('authenticationresult','s32',True),C('authorizationresult','s32',True),C('denialreason','s1024',True),C('bypassreason','s1024',True),C('requiredpermission','s64',True),C('resourcetype','s64',True),C('statuscode','int',True),C('statusdescription','s256',True)],
      [('ix_audit_tenant_created',['tenantguid','createdutc','id'],False),('ix_audit_created',['createdutc','id'],False),('ix_audit_tenant_event',['tenantguid','eventtype','createdutc'],False),('ix_audit_principal',['tenantguid','principalguid'],False)], prot=False)
table('requesthistory', [C('tenantguid','k64',True),C('userguid','k64',True),C('principalname','s256',True),C('protocol','s16'),C('method','s16'),C('path','s2048'),C('url','text'),C('statuscode','int',default='0'),C('durationms','dbl',default='0'),C('sourceip','s64',True),C('requestbody','text',True),C('requestbodybytes','bigint',default='0'),C('requestbodytruncated','bool',default='0'),C('responsebody','text',True),C('responsebodybytes','bigint',default='0'),C('responsebodytruncated','bool',default='0'),C('completedutc','dt',True)],
      [('ix_rh_tenant_created',['tenantguid','createdutc','id'],False),('ix_rh_created',['createdutc','id'],False),('ix_rh_tenant_status',['tenantguid','statuscode','createdutc'],False)], prot=False)
table('requesthistoryheaders', [C('requestguid','k64'),C('tenantguid','k64',True),C('direction','s16'),C('name','s256'),C('value','text',True),C('createdutc','dt')],
      [('ix_rhh_request',['requestguid'],False)], prot=False, base=False, tail=False)
table('requestnonces', [C('tenantguid','k64'),C('accesskey','k64'),C('nonce','s128'),C('expiresutc','dt'),C('createdutc','dt')],
      [('ux_nonces',['tenantguid','accesskey','nonce'],True),('ix_nonces_expires',['expiresutc'],False)], prot=False, base=False, tail=False)
table('containers', [C('tenantguid','k64'),C('name','k64'),C('backendname','k64'),C('createdbyguid','k64',True),C('state','s16')],
      [('ux_containers_tenant_name',['tenantguid','name'],True),('ux_containers_backend',['backendname'],True),('ix_containers_tenant_created',['tenantguid','createdutc','id'],False),('ix_containers_tenant_name',['tenantguid','name','id'],False)], prot=False)
table('containerrespindexes', [C('tenantguid','k64'),C('respindex','int'),C('containerguid','k64')],
      [('ux_cri_tenant_index',['tenantguid','respindex'],True),('ix_cri_container',['tenantguid','containerguid'],False)], prot=False)
table('backupownership', [C('backupid','k64'),C('tenantguid','k64'),C('containerguid','k64',True)],
      [('ux_backupownership_backup',['backupid'],True),('ix_backupownership_tenant_created',['tenantguid','createdutc','id'],False)], prot=False)
table('mcpsessions', [C('mcpsessionid','s128'),C('tenantguid','k64'),C('principaltype','s32'),C('principalguid','k64'),C('sessionguid','k64',True),C('expiresutc','dt')],
      [('ux_mcpsessions_id',['mcpsessionid'],True),('ix_mcpsessions_tenant',['tenantguid','createdutc','id'],False),('ix_mcpsessions_expires',['expiresutc'],False)], prot=False)
table('leases', [C('name','k64'),C('holder','s128'),C('expiresutc','dt'),C('createdutc','dt'),C('lastupdateutc','dt')],
      [('ux_leases_name',['name'],True)], prot=False, base=False, tail=False)
table('authzversion', [C('scope','k64'),C('version','bigint',default='0'),C('createdutc','dt'),C('lastupdateutc','dt')],
      [('ux_authzversion_scope',['scope'],True)], prot=False, base=False, tail=False)

P = {
 'Sqlite': dict(ns='Sqlite', id='id INTEGER PRIMARY KEY AUTOINCREMENT', k64='TEXT', s=lambda n:'TEXT', text='TEXT', bool='INTEGER', dt='TEXT', int='INTEGER', bigint='INTEGER', dbl='REAL',
                tbl='CREATE TABLE IF NOT EXISTS', idx=lambda u,n,t,c: f"CREATE {'UNIQUE ' if u else ''}INDEX IF NOT EXISTS {n} ON {t} ({', '.join(c)})", tf=lambda b:b),
 'Postgresql': dict(ns='Postgresql', id='id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY', k64='VARCHAR(64)', s=lambda n:f'VARCHAR({n})', text='TEXT', bool='BOOLEAN', dt='TIMESTAMP', int='INTEGER', bigint='BIGINT', dbl='DOUBLE PRECISION',
                tbl='CREATE TABLE IF NOT EXISTS', idx=lambda u,n,t,c: f"CREATE {'UNIQUE ' if u else ''}INDEX IF NOT EXISTS {n} ON {t} ({', '.join(c)})", tf=lambda b:'TRUE' if b=='1' else 'FALSE'),
 'Mysql': dict(ns='Mysql', id='id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY', k64='VARCHAR(64)', s=lambda n:(f'VARCHAR({n})' if n<=1024 else 'TEXT'), text='LONGTEXT', bool='TINYINT(1)', dt='DATETIME(6)', int='INT', bigint='BIGINT', dbl='DOUBLE',
                tbl='CREATE TABLE IF NOT EXISTS', idx=None, tf=lambda b:b),
 'SqlServer': dict(ns='SqlServer', id='id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY', k64='NVARCHAR(64)', s=lambda n:(f'NVARCHAR({n})' if n<=4000 else 'NVARCHAR(MAX)'), text='NVARCHAR(MAX)', bool='BIT', dt='DATETIME2(7)', int='INT', bigint='BIGINT', dbl='FLOAT',
                tbl=None, idx=None, tf=lambda b:b),
}

def coltype(p, kind):
    if kind.startswith('s') and kind[1:].isdigit(): return p['s'](int(kind[1:]))
    return p[kind]

def ddl(pname):
    p = P[pname]; out = []
    for (t, cols, idx) in T:
        lines = [p['id']]
        for (n,k,null,d) in cols:
            line = f"{n} {coltype(p,k)}"
            line += ' NULL' if null else ' NOT NULL'
            if d is not None:
                dv = p['tf'](d) if k=='bool' else d
                line += f" DEFAULT {dv}"
            lines.append(line)
        body = ',\n    '.join(lines)
        if pname == 'SqlServer':
            out.append(f"IF OBJECT_ID(N'{t}', N'U') IS NULL CREATE TABLE {t} (\n    {body}\n)")
        elif pname == 'Mysql':
            out.append(f"CREATE TABLE IF NOT EXISTS {t} (\n    {body}\n) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin")
        else:
            out.append(f"{p['tbl']} {t} (\n    {body}\n)")
        for (n, c, u) in idx:
            if pname == 'SqlServer':
                out.append(f"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'{n}' AND object_id = OBJECT_ID(N'{t}')) CREATE {'UNIQUE ' if u else ''}INDEX {n} ON {t} ({', '.join(c)})" + (f" WHERE {' AND '.join(x+' IS NOT NULL' for x in c if colnull(cols,x))}" if u and any(colnull(cols,x) for x in c) else ''))
            elif pname == 'Mysql':
                out.append(f"CREATE {'UNIQUE ' if u else ''}INDEX {n} ON {t} ({', '.join(c)})")
            else:
                out.append(p['idx'](u, n, t, c))
    return out

def colnull(cols, name):
    for (n,k,null,d) in cols:
        if n == name: return null
    return False

MIG = {
 'Sqlite': "CREATE TABLE IF NOT EXISTS schema_migrations (version INTEGER NOT NULL PRIMARY KEY, description TEXT NOT NULL, appliedutc TEXT NOT NULL)",
 'Postgresql': "CREATE TABLE IF NOT EXISTS schema_migrations (version INTEGER NOT NULL PRIMARY KEY, description VARCHAR(256) NOT NULL, appliedutc TIMESTAMP NOT NULL)",
 'Mysql': "CREATE TABLE IF NOT EXISTS schema_migrations (version INT NOT NULL PRIMARY KEY, description VARCHAR(256) NOT NULL, appliedutc DATETIME(6) NOT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4",
 'SqlServer': "IF OBJECT_ID(N'schema_migrations', N'U') IS NULL CREATE TABLE schema_migrations (version INT NOT NULL PRIMARY KEY, description NVARCHAR(256) NOT NULL, appliedutc DATETIME2(7) NOT NULL)",
}

def cs_string(s):
    return '"' + s.replace('\\','\\\\').replace('"','\\"').replace('\n','\\n') + '"'

for pname in P:
    stmts = ddl(pname)
    body = ',\n'.join('                ' + cs_string(x) for x in stmts)
    note = {'Mysql':"            // MySQL has no CREATE INDEX IF NOT EXISTS and commits DDL implicitly, so this migration runs under the\n            // GET_LOCK migration lock and is recorded only after every statement succeeds.\n",
            'SqlServer':"            // Unique indexes over nullable columns are filtered (WHERE ... IS NOT NULL) so several NULLs are allowed, as\n            // on the other providers.\n"}.get(pname,'')
    cs = f'''namespace PepperX.Warden.Core.Database.{pname}.Queries
{{
    using System.Collections.Generic;

    /// <summary>
    /// {pname} schema for Warden: the <c>schema_migrations</c> table and every migration, as handwritten SQL.
    /// Tables and columns follow <c>AUTHENTICATION.md</c> (Database Schema Summary) and <c>archive/WARDEN_PLAN.md</c> W2.4.
    /// </summary>
    public static class {pname}SchemaQueries
    {{
        /// <summary>
        /// Creates <c>schema_migrations</c> when it does not exist.
        /// </summary>
        public const string CreateMigrationsTable = {cs_string(MIG[pname])};

        /// <summary>
        /// Every migration, in ascending version order.
        /// </summary>
        /// <returns>The migrations. Never null.</returns>
        public static List<SchemaMigration> Migrations()
        {{
{note}            return new List<SchemaMigration>
            {{
                new SchemaMigration(1, "Initial schema: identity, RBAC, audit, request history, containers, sessions, leases", Version1())
            }};
        }}

        private static List<string> Version1()
        {{
            return new List<string>
            {{
{body}
            }};
        }}
    }}
}}
'''
    path = os.path.join(ROOT, 'src/PepperX.Warden.Core/Database', pname, 'Queries', pname + 'SchemaQueries.cs')
    open(path,'w').write(cs)
    print(pname, len(stmts), 'statements')
print(len(T), 'tables')
