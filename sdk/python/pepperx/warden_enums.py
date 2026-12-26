"""String enums for PepperX.Warden's JSON, shared by the management models and the token helpers.

Warden writes every enum value camelCase (``"administrator"``, ``"adminApiKey"``) and reads them in any case. Each
enum here looks values up without regard to case, so a record parses the same whether the server says
``"administrator"`` or ``"Administrator"``, and a value the SDK does not know stays the raw string.
"""

from __future__ import annotations

from enum import Enum
from typing import Any, Callable, TypeVar

E = TypeVar("E", bound=Enum)


# ------------------------------------------------------------------------------------------- enums


class _CaseInsensitiveEnum(str, Enum):
    """A string enum whose lookup ignores case, as Warden's parser does."""

    @classmethod
    def _missing_(cls, value: object) -> Any:
        if isinstance(value, str):
            lowered = value.lower()
            for member in cls:
                if member.value.lower() == lowered:
                    return member
        return None


class WardenEnumerationOrder(_CaseInsensitiveEnum):
    """Ordering of an enumeration."""

    CREATED_ASCENDING = "createdAscending"
    CREATED_DESCENDING = "createdDescending"
    NAME_ASCENDING = "nameAscending"
    NAME_DESCENDING = "nameDescending"


class WardenAuthMode(_CaseInsensitiveEnum):
    """How a credential may authenticate."""

    DIRECT_HEADER = "directHeader"
    SIGNED_REQUEST = "signedRequest"
    SESSION_EXCHANGE = "sessionExchange"
    HYBRID = "hybrid"


class WardenPermissionType(_CaseInsensitiveEnum):
    """Whether a permission grants or denies."""

    PERMIT = "permit"
    DENY = "deny"


class WardenResourceScope(_CaseInsensitiveEnum):
    """Whether an assignment covers the whole tenant or one resource."""

    TENANT = "tenant"
    RESOURCE = "resource"


class WardenResourceType(_CaseInsensitiveEnum):
    """A resource type a permission or scope covers.

    ``OBJECT_VERSION`` with ``DELETE`` permits permanently deleting an object version or delete marker in a
    versioned container; reading and listing versions need ``OBJECT`` with ``READ``. ``SCRIPT`` covers Lua scripts and functions
    over RESP and is tenant-wide.
    """

    ALL = "all"
    ACCOUNT = "account"
    TENANT = "tenant"
    ADMIN = "admin"
    USER = "user"
    CREDENTIAL = "credential"
    SESSION = "session"
    ROLE = "role"
    PERMISSION = "permission"
    ASSIGNMENT = "assignment"
    AUDIT = "audit"
    CONTAINER = "container"
    OBJECT = "object"
    SEARCH_INDEX = "searchIndex"
    CHANNEL = "channel"
    BACKUP = "backup"
    ANALYTICS = "analytics"
    REQUEST_HISTORY = "requestHistory"
    NODE = "node"
    PROXY = "proxy"
    SETTINGS = "settings"
    OBJECT_VERSION = "objectVersion"
    SCRIPT = "script"
    SNAPSHOT = "snapshot"
    SNAPSHOT_CONTENT = "snapshotContent"


class WardenOperationType(_CaseInsensitiveEnum):
    """An operation a permission or scope covers."""

    ALL = "all"
    CREATE = "create"
    READ = "read"
    WRITE = "write"
    UPDATE = "update"
    DELETE = "delete"
    EXECUTE = "execute"
    ADMIN = "admin"


class WardenPrincipalType(_CaseInsensitiveEnum):
    """Who a session or audit record belongs to."""

    ADMINISTRATOR = "administrator"
    USER = "user"
    CREDENTIAL = "credential"


class WardenProtocol(_CaseInsensitiveEnum):
    """The protocol a request arrived on."""

    MANAGEMENT = "management"
    REST = "rest"
    S3 = "s3"
    WEBSOCKET = "webSocket"
    MCP_HTTP = "mcpHttp"
    MCP_TCP = "mcpTcp"
    RESP = "resp"
    NFS = "nfs"
    SMB = "smb"


class WardenContainerState(_CaseInsensitiveEnum):
    """Lifecycle state of a registered container."""

    PROVISIONING = "provisioning"
    ACTIVE = "active"
    DELETING = "deleting"


class WardenPublicationScope(_CaseInsensitiveEnum):
    """Who may choose a protection policy, system administrators aside."""

    NONE = "none"
    ALL = "all"
    TENANTS = "tenants"


class WardenReconcileFindingKind(_CaseInsensitiveEnum):
    """What the container reconciler found."""

    ORPHANED = "orphaned"
    MISSING_BACKEND = "missingBackend"
    PROVISION_COMPLETED = "provisionCompleted"
    PROVISION_ROLLED_BACK = "provisionRolledBack"
    DELETE_COMPLETED = "deleteCompleted"
    DELETE_ROLLED_BACK = "deleteRolledBack"


class WardenAuditEventType(_CaseInsensitiveEnum):
    """The kind of an audit record."""

    AUTH_SUCCESS = "authSuccess"
    AUTH_FAILURE = "authFailure"
    ADMIN_API_KEY_USED = "adminApiKeyUsed"
    RATE_LIMITED = "rateLimited"
    TENANT_CONFLICT = "tenantConflict"
    SESSION_ISSUED = "sessionIssued"
    SESSION_REFRESHED = "sessionRefreshed"
    SESSION_REVOKED = "sessionRevoked"
    SESSION_EXPIRED = "sessionExpired"
    LOGOUT = "logout"
    CREDENTIAL_CREATED = "credentialCreated"
    CREDENTIAL_ROTATED = "credentialRotated"
    CREDENTIAL_DISABLED = "credentialDisabled"
    CREDENTIAL_ENABLED = "credentialEnabled"
    CREDENTIAL_DELETED = "credentialDeleted"
    CREDENTIAL_USED = "credentialUsed"
    USER_CREATED = "userCreated"
    USER_UPDATED = "userUpdated"
    USER_DISABLED = "userDisabled"
    USER_DELETED = "userDeleted"
    PASSWORD_CHANGED = "passwordChanged"
    ADMINISTRATOR_CREATED = "administratorCreated"
    ADMINISTRATOR_UPDATED = "administratorUpdated"
    ADMINISTRATOR_DELETED = "administratorDeleted"
    TENANT_CREATED = "tenantCreated"
    TENANT_UPDATED = "tenantUpdated"
    TENANT_DELETED = "tenantDeleted"
    ROLE_CREATED = "roleCreated"
    ROLE_UPDATED = "roleUpdated"
    ROLE_DELETED = "roleDeleted"
    PERMISSION_CREATED = "permissionCreated"
    PERMISSION_UPDATED = "permissionUpdated"
    PERMISSION_DELETED = "permissionDeleted"
    ROLE_PERMISSION_MAPPED = "rolePermissionMapped"
    ROLE_PERMISSION_UNMAPPED = "rolePermissionUnmapped"
    ROLE_ASSIGNED = "roleAssigned"
    ROLE_UNASSIGNED = "roleUnassigned"
    CREDENTIAL_SCOPE_GRANTED = "credentialScopeGranted"
    CREDENTIAL_SCOPE_REVOKED = "credentialScopeRevoked"
    AUTHORIZATION_DENIED = "authorizationDenied"
    AUTHORIZATION_BYPASS = "authorizationBypass"
    SETTINGS_CHANGED = "settingsChanged"
    CONFIGURATION_WARNING = "configurationWarning"
    RESTART_REQUESTED = "restartRequested"
    CONTAINER_PROVISIONED = "containerProvisioned"
    CONTAINER_PROVISION_FAILED = "containerProvisionFailed"
    CONTAINER_DELETED = "containerDeleted"
    CONTAINER_ADOPTED = "containerAdopted"
    CONTAINER_RELEASED = "containerReleased"
    RECONCILE_FINDING = "reconcileFinding"
    AUDIT_PURGED = "auditPurged"
    ACCOUNT_CREATED = "accountCreated"
    ACCOUNT_UPDATED = "accountUpdated"
    ACCOUNT_DELETED = "accountDeleted"
    TENANT_NUKED = "tenantNuked"
    TENANT_NUKE_INCOMPLETE = "tenantNukeIncomplete"
    USER_NUKED = "userNuked"
    OBJECT_VERSION_DELETED = "objectVersionDeleted"
    SCRIPT_MANAGED = "scriptManaged"
    CONTAINER_POLICY_CHANGED = "containerPolicyChanged"
    PROTECTION_POLICY_PUBLISHED = "protectionPolicyPublished"
    STORAGE_NODE_STATE_CHANGED = "storageNodeStateChanged"
    FILE_PROTOCOLS_UPDATED = "fileProtocolsUpdated"
    FILE_HOLDS_RELEASED = "fileHoldsReleased"
    CLIENT_CERTIFICATE_REGISTERED = "clientCertificateRegistered"
    CLIENT_CERTIFICATE_UPDATED = "clientCertificateUpdated"
    CLIENT_CERTIFICATE_REMOVED = "clientCertificateRemoved"
    KERBEROS_REALM_CREATED = "kerberosRealmCreated"
    KERBEROS_REALM_UPDATED = "kerberosRealmUpdated"
    KERBEROS_REALM_DELETED = "kerberosRealmDeleted"
    KERBEROS_KEYTAB_UPLOADED = "kerberosKeytabUploaded"
    KERBEROS_KEYTAB_REMOVED = "kerberosKeytabRemoved"
    KERBEROS_PRINCIPAL_MAPPED = "kerberosPrincipalMapped"
    KERBEROS_PRINCIPAL_UNMAPPED = "kerberosPrincipalUnmapped"
    POSIX_IDS_CHANGED = "posixIdsChanged"
    SMB_PASSWORD_SET = "smbPasswordSet"
    SMB_PASSWORD_REMOVED = "smbPasswordRemoved"
    CONTAINER_FILE_ACCESS_UPDATED = "containerFileAccessUpdated"


class WardenAuthScheme(_CaseInsensitiveEnum):
    """How a request authenticated."""

    BEARER_TOKEN = "bearerToken"
    X_TOKEN = "xToken"
    PASSWORD_HEADERS = "passwordHeaders"
    ACCESS_KEY_SECRET = "accessKeySecret"
    ACCESS_KEY_SIGNATURE = "accessKeySignature"
    ADMIN_API_KEY = "adminApiKey"
    CLIENT_CERTIFICATE = "clientCertificate"
    KERBEROS = "kerberos"
    NTLM_ACCESS_KEY = "ntlmAccessKey"
    NTLM_SMB_PASSWORD = "ntlmSmbPassword"


class WardenFileAuthMode(_CaseInsensitiveEnum):
    """Whether a tenant accepts an NFS authentication method: not at all, as one choice, or as the only one."""

    OFF = "off"
    ALLOWED = "allowed"
    REQUIRED = "required"


class WardenKerberosFlavor(_CaseInsensitiveEnum):
    """An RPCSEC_GSS Kerberos flavor: authentication only, with integrity, or with privacy (encryption)."""

    KRB5 = "krb5"
    KRB5I = "krb5i"
    KRB5P = "krb5p"


class WardenNfsAuthMethod(_CaseInsensitiveEnum):
    """An NFS authentication method: mutual TLS with a registered client certificate, or Kerberos."""

    TLS = "tls"
    KERBEROS = "kerberos"


class WardenSmbAuthMethod(_CaseInsensitiveEnum):
    """An SMB sign-in method: a credential's access key and secret key, a user's ID and SMB password, or a Kerberos
    ticket."""

    ACCESS_KEY = "accessKey"
    PASSWORD = "password"
    KERBEROS = "kerberos"


class WardenSmbEncryption(_CaseInsensitiveEnum):
    """A tenant's encryption policy for SMB 3. SMB 2 sessions are signed and never encrypted."""

    OFF = "off"
    PREFERRED = "preferred"
    REQUIRED = "required"


class WardenFileHoldKind(_CaseInsensitiveEnum):
    """What a client of NFS or SMB holds: a file it has open, or the byte ranges one lock owner has locked in one
    file."""

    OPEN = "open"
    LOCK = "lock"


class WardenFileHoldReleaseOutcome(_CaseInsensitiveEnum):
    """What became of an open file or lock an administrator released: gone, still to be done by the server that serves
    the client (which has the order), or still held."""

    RELEASED = "released"
    PENDING = "pending"
    FAILED = "failed"


class WardenFileStateProtocol(_CaseInsensitiveEnum):
    """File protocol that an open file or a lock belongs to."""

    NFS = "nfs"
    SMB = "smb"


class WardenFileShareMode(_CaseInsensitiveEnum):
    """What an open does with a file, or does not let others do with it."""

    NONE = "none"
    READ = "read"
    WRITE = "write"
    BOTH = "both"


class WardenPrincipalMappingRule(_CaseInsensitiveEnum):
    """How a Kerberos realm maps a principal to a user: by explicit mapping only, by taking the principal as the
    user's email, or as ``name@mappingDomain``."""

    EXPLICIT = "explicit"
    PRINCIPAL_AS_EMAIL = "principalAsEmail"
    NAME_AT_DOMAIN = "nameAtDomain"


class WardenAuthenticationResult(_CaseInsensitiveEnum):
    """The outcome of authentication on an audit record."""

    NONE = "none"
    SUCCESS = "success"
    NOT_FOUND = "notFound"
    INACTIVE = "inactive"
    INVALID = "invalid"
    CONFLICT = "conflict"


class WardenAuthorizationResult(_CaseInsensitiveEnum):
    """The outcome of authorization on an audit record."""

    NONE = "none"
    PERMITTED = "permitted"
    DENIED_EXPLICIT = "deniedExplicit"
    DENIED_IMPLICIT = "deniedImplicit"
    NOT_FOUND = "notFound"
    CONFLICT = "conflict"


# ------------------------------------------------------------------------------------------- parsing


def _enum_or_raw(cls: type[E]) -> Callable[[Any], E | str]:
    def convert(value: Any) -> E | str:
        try:
            return cls(value)
        except ValueError:
            return str(value)

    return convert


def _enum_list(cls: type[E]) -> Callable[[Any], list[E | str]]:
    one = _enum_or_raw(cls)
    return lambda values: [one(v) for v in (values or [])]
