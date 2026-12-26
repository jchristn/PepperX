/**
 * The typed Warden management API client: every route the dashboard calls, in one table, with the response shapes.
 *
 * Reconciled on 2026-12-09 against the `/openapi.json` of a live Warden (W15, with the W14.5 proxy routes): every
 * route below exists on the management port with the method, path, and shapes shown. A route marked
 * `assumed: true` would be one the server does not register yet; none is now. `__tests__/fixtures/management-routes.json`
 * is the server's route list at reconciliation; a test keeps this table and that list in step. Collections are `GET` list,
 * `POST .../enumerate`, `PUT` create on the collection, and `GET`/`PUT`/`DELETE` on the item.
 *
 * Wire format: camelCase JSON, string enums (`WardenSerializer`). Enum values arrive camelCase everywhere (`hybrid`,
 * `permit`, `tenant`, `active`, `principalType` on token responses, `type` and `scope` on permission summaries,
 * `requiredPermission` as `resourceType:operationType`); earlier builds sent some of them PascalCase.
 * Requests may send either case. Display code goes through `enumLabel` in `../format.js`, which accepts both.
 */

import { createTransport, fillPath } from './transport.js';
import { toFileHold, toReleaseResult } from '../../utils/fileHolds.js';
import { listAll, toEnumerationQuery, toPage } from './enumeration.js';

// ------------------------------------------------------------------------------------------------ shapes

/**
 * @typedef {object} ErrorResponse
 * @property {string} error Stable code the dashboard localizes (`warden.errors.<code>`).
 * @property {string} message
 * @property {string} [requestId]
 * @property {string} [traceId]
 * @property {*} [details]
 */

/**
 * `POST /v1.0/token` and `POST /v1.0/token/refresh` (W4, exists: `TokenResponse`).
 * @typedef {object} TokenResponse
 * @property {string} token `wt1.` plus base64url.
 * @property {string} expiresUtc
 * @property {string} sessionId
 * @property {string} principalType `administrator`, `user`, or `credential`.
 * @property {string} [tenantId]
 */

/**
 * One effective grant in `whoami` (W4 and W5, exists: `PermissionSummary`).
 * @typedef {object} PermissionSummary
 * @property {string} name
 * @property {string} type `permit` or `deny`.
 * @property {string[]} resourceTypes `ResourceTypeEnum` names, camelCase, `all` included.
 * @property {string[]} operationTypes `OperationTypeEnum` names, camelCase, `all` and `write` included.
 * @property {string} scope `tenant` or `resource`.
 * @property {string} [resourceId]
 * @property {string} [role]
 */

/**
 * `GET /v1.0/whoami` and `GET /v1.0/token/details` (W4, exists: `TokenDetailsResponse`; both report `fullAccess`,
 * `roles`, and `permissions`).
 * @typedef {object} WhoAmI
 * @property {string} [principalType]
 * @property {string} [principalId]
 * @property {string} [scheme] `bearerToken`, `accessKeySecret`, ...
 * @property {string} [sessionId]
 * @property {string} [userId]
 * @property {string} [email]
 * @property {string} [tenantId]
 * @property {string} [tenantName]
 * @property {string} [accountId]
 * @property {boolean} isAdmin
 * @property {boolean} isTenantAdmin
 * @property {string} [expiresUtc]
 * @property {string} [issuedUtc]
 * @property {boolean} fullAccess
 * @property {string[]} roles
 * @property {PermissionSummary[]} permissions
 */

/**
 * `GET /v1.0/api/health` (W1, exists: `HealthReport`) and `GET /v1.0/api/ready` (`ReadinessReport`).
 * @typedef {object} HealthReport
 * @property {string} status
 * @property {string} product
 * @property {string} version
 * @property {string} startTimeUtc
 * @property {number} uptimeMs
 */
/**
 * @typedef {object} ReadinessReport
 * @property {boolean} ready
 * @property {boolean} draining
 * @property {string} timestampUtc
 */

/**
 * @template T
 * @typedef {object} EnumerationResult
 * @property {boolean} success
 * @property {number} maxResults
 * @property {number} skip
 * @property {string} [continuationToken]
 * @property {boolean} endOfResults
 * @property {number} totalRecords
 * @property {number} recordsRemaining
 * @property {number} totalMs
 * @property {T[]} objects
 */

/**
 * Request history (W6, exists: `RequestHistoryEntry`). List rows omit headers and bodies.
 * @typedef {object} RequestHistoryEntry
 * @property {string} id
 * @property {string} [tenantId]
 * @property {string} [userId]
 * @property {string} [principalName]
 * @property {string} protocol
 * @property {string} method `SESSION` for a RESP or MCP/TCP connection entry.
 * @property {string} path
 * @property {string} url
 * @property {number} statusCode
 * @property {number} durationMs Latency; for a connection entry (`isConnectionEntry`), how long it was open.
 * @property {string} [sourceIp]
 * @property {Object<string,string>} [requestHeaders]
 * @property {string} [requestBody]
 * @property {number} requestBodyBytes
 * @property {boolean} requestBodyTruncated
 * @property {Object<string,string>} [responseHeaders]
 * @property {string} [responseBody]
 * @property {number} responseBodyBytes
 * @property {boolean} responseBodyTruncated
 * @property {number} [sessionCommands]
 * @property {number} [sessionDenials]
 * @property {string} createdUtc
 * @property {string} [completedUtc]
 */
/**
 * @typedef {object} RequestHistorySummary
 * @property {number} totalCount
 * @property {number} totalSuccess
 * @property {number} totalFailure
 * @property {number} totalConnections Connection entries (RESP and MCP/TCP `SESSION`, accepted WebSocket upgrades).
 * @property {number} averageDurationMs Average request latency; connection entries are left out.
 * @property {{bucketStartUtc: string, bucketEndUtc: string, successCount: number, failureCount: number, connectionCount: number, averageDurationMs: number}[]} buckets
 */

/**
 * W15: the Core models (`PepperX.Warden.Core.Models`) as the management routes return them, without password hashes,
 * salts, or encrypted secrets. Every record also carries `isProtected`, `active`, `createdUtc`, and `lastUpdateUtc`.
 *
 * @typedef {object} Tenant
 * @property {string} id `ten_...` (the bootstrap system tenant is `default`)
 * @property {string} [accountId]
 * @property {string} [parentId]
 * @property {string} name
 * @property {string} [region]
 * @property {string} [restBaseDomain]
 * @property {string} [s3BaseDomain]
 * @property {boolean} isProtected
 * @property {boolean} active
 * @property {string} createdUtc
 * @property {string} lastUpdateUtc
 * Create and update take `TenantRequest`: `name`, `accountId`, `parentId`, `region`, `restBaseDomain`, `s3BaseDomain`,
 * `active`. Only system administrators may change `active` or `accountId`.
 *
 * @typedef {object} Account
 * @property {string} id `acc_...`
 * @property {string} name
 * @property {boolean} isProtected
 * @property {boolean} active
 * @property {string} createdUtc
 * @property {string} lastUpdateUtc
 *
 * @typedef {object} Administrator
 * @property {string} id `adm_...`
 * @property {string} [accountId]
 * @property {string} firstName
 * @property {string} lastName
 * @property {string} email
 * @property {string} [telephone]
 * @property {string} [additionalData]
 * @property {boolean} isProtected
 * @property {boolean} active
 * @property {string} createdUtc
 * @property {string} lastUpdateUtc
 * Create and update take `AdministratorRequest`, which adds a write-only `password`.
 *
 * @typedef {object} User
 * @property {string} id `usr_...`
 * @property {string} tenantId
 * @property {string} firstName
 * @property {string} lastName
 * @property {string} email
 * @property {boolean} isAdmin System administrator. Only a system administrator sets or clears it, or edits a user that has it.
 * @property {boolean} isTenantAdmin Tenant administrator. A system administrator or a tenant administrator of the same tenant sets it.
 * @property {number|null} posixUid The user's POSIX user ID for NFS (FP9.3), allocated on create from `files.posixIdFirst`.
 * @property {number|null} posixGid The user's POSIX group ID (the uid unless changed).
 * @property {string|null} smbPasswordSetUtc When the user's SMB password was set (FP10.2a); the password is never returned.
 * @property {boolean} isProtected
 * @property {boolean} active
 * @property {string} createdUtc
 * @property {string} lastUpdateUtc
 * Create and update take `UserRequest`, which adds a write-only `password` and the optional `posixUid` and
 * `posixGid` (1000 to 2147483646, not 65534; the uid is unique in the tenant: 409 on a clash). A refused flag change answers 403
 * `Forbidden`.
 *
 * @typedef {object} Credential
 * @property {string} id `crd_...`
 * @property {string} tenantId
 * @property {string} userId Owner.
 * @property {string} name
 * @property {string} accessKey
 * @property {string} authMode `directHeader`, `signedRequest`, `sessionExchange`, or `hybrid`.
 * @property {string} [secretKeyLast4] The redacted secret (D10).
 * @property {string} [lastUsedUtc]
 * @property {string} [expiresUtc]
 * @property {number|null} posixUid The credential's POSIX user ID for NFS (FP9.3).
 * @property {number|null} posixGid The credential's POSIX group ID (the owner's gid unless changed).
 * @property {boolean} isProtected
 * @property {boolean} active
 * @property {string} createdUtc
 * @property {string} lastUpdateUtc
 * Create and update take `CredentialRequest`: `userId`, `name`, `authMode`, `expiresUtc`, `active`, and the optional
 * `posixUid` and `posixGid` (as on `UserRequest`).
 *
 * @typedef {object} CredentialSecret The answer to create and rotate: the record plus the secret, shown once.
 * @property {Credential} credential
 * @property {string} secretKey
 *
 * @typedef {object} AuthSession
 * @property {string} id `ses_...`
 * @property {string} [tenantId]
 * @property {string} [accountId]
 * @property {string} [administratorId]
 * @property {string} [userId]
 * @property {string} [credentialId]
 * @property {string} principalType `administrator`, `user`, or `credential`.
 * @property {string} authScheme `bearerToken`, `xToken`, `passwordHeaders`, `accessKeySecret`, `accessKeySignature`, `adminApiKey`.
 * @property {string} [sourceIp]
 * @property {string} [userAgent]
 * @property {string} expiresUtc
 * @property {string} [lastUsedUtc]
 * @property {string} [revokedUtc]
 * @property {string} [revocationReason]
 * @property {boolean} active
 * @property {string} createdUtc
 *
 * @typedef {object} Role `UserRole`.
 * @property {string} id `rol_...`
 * @property {string} [tenantId] Null for built-ins.
 * @property {string} name
 * @property {string} [description]
 * @property {boolean} isBuiltIn
 * @property {boolean} isProtected
 * @property {boolean} active
 * @property {string} createdUtc
 * Create, update, and clone take `RoleRequest`: `name` (required on clone too), `description`, `active`.
 *
 * @typedef {object} Permission
 * @property {string} id `prm_...`
 * @property {string} [tenantId]
 * @property {string} name
 * @property {string} permissionType `permit` or `deny`.
 * @property {string[]} resourceTypes `ResourceTypeEnum` names, camelCase.
 * @property {string[]} operationTypes `OperationTypeEnum` names, camelCase.
 * @property {boolean} isProtected
 * @property {boolean} active
 * @property {string} createdUtc
 *
 * @typedef {object} RolePermissionMap
 * @property {string} id `rpm_...`
 * @property {string} [tenantId]
 * @property {string} roleId
 * @property {string} permissionId
 * @property {string} createdUtc
 *
 * @typedef {object} UserRoleAssignment
 * @property {string} id `ura_...`
 * @property {string} tenantId
 * @property {string} userId
 * @property {string} [roleId]
 * @property {string} [roleName]
 * @property {string} resourceScope `tenant` or `resource`.
 * @property {string} [resourceId]
 * @property {boolean} inheritsToChildren
 * @property {string} createdUtc
 *
 * @typedef {object} UserRoleMap
 * @property {string} id `urm_...`
 * @property {string} tenantId
 * @property {string} userId
 * @property {string} roleId
 * @property {string} createdUtc
 *
 * @typedef {object} CredentialScopeAssignment
 * @property {string} id `csa_...`
 * @property {string} tenantId
 * @property {string} credentialId
 * @property {string} [roleId]
 * @property {string} [roleName]
 * @property {string} resourceScope
 * @property {string} [resourceId]
 * @property {string[]} [resourceTypes] Optional narrowing of the role.
 * @property {string[]} [operationTypes] Optional narrowing of the role.
 * @property {string} createdUtc
 *
 * @typedef {object} EffectivePermissions `EffectivePermissionsResponse`: the `whoami` summary for another principal.
 * @property {string} tenantId
 * @property {string} principalType `user` or `credential`.
 * @property {string} principalId
 * @property {boolean} fullAccess
 * @property {string} [bypass] Why the principal skips the checks (`IsAdmin`, `IsTenantAdmin`), when it does.
 * @property {string[]} roles
 * @property {PermissionSummary[]} permissions
 *
 * @typedef {object} AuditRecord
 * @property {string} id `aud_...`
 * @property {string} eventType `AuditEventTypeEnum`, camelCase (`authFailure`, `tenantNuked`, ...).
 * @property {string} [requestId]
 * @property {string} [correlationId]
 * @property {string} [traceId]
 * @property {string} [protocol]
 * @property {string} [authScheme]
 * @property {string} [principalType]
 * @property {string} [principalId]
 * @property {string} [sessionId]
 * @property {string} [tenantId]
 * @property {string} [resourceId]
 * @property {string} [userId]
 * @property {string} [credentialId]
 * @property {string} [requestType]
 * @property {string} [httpMethod]
 * @property {string} [urlPath]
 * @property {string} [sourceIp]
 * @property {string} [authenticationResult]
 * @property {string} [authorizationResult]
 * @property {string} [denialReason]
 * @property {string} [bypassReason]
 * @property {string} [requiredPermission]
 * @property {string} [resourceType]
 * @property {number} [statusCode]
 * @property {string} [statusDescription]
 * @property {string} createdUtc
 *
 * @typedef {object} ContainerRegistryEntry The W7 registry: a tenant's container and the PepperX container behind it.
 * @property {string} id `wct_...`
 * @property {string} tenantId
 * @property {string} name
 * @property {string} backendName `wx-...`
 * @property {string} [createdBy]
 * @property {string} state `provisioning`, `active`, or `deleting`.
 * @property {number} [respIndex] The tenant's RESP database index, when one is mapped (absent otherwise).
 * @property {{nfs: boolean, smb: boolean, readOnly: boolean}} fileAccess What NFS and SMB clients are offered (FP29.2).
 * @property {boolean} active
 * @property {string} createdUtc
 *
 * @typedef {object} ReconcileFinding (W7.7)
 * @property {string} kind `orphaned`, `missingBackend`, `provisionCompleted`, `provisionRolledBack`, `deleteCompleted`, `deleteRolledBack`.
 * @property {string} [backendName]
 * @property {string} [tenantId]
 * @property {string} [containerId]
 * @property {string} [name]
 * @property {string} detectedUtc
 *
 * @typedef {object} TenantNukeResult `DELETE /v1.0/tenants/{t}/nuke`: 200 when `completed`; a 503
 *   `TenantNukeIncomplete` carries the same object in `ErrorResponse.details`, with `remainingContainers`.
 * @property {string} tenantId
 * @property {string} [tenantName]
 * @property {boolean} completed
 * @property {number} containersDeleted
 * @property {{containerId: string, name: string, backendName: string, state: string, reason: string}[]} remainingContainers
 * @property {number} respIndexesDeleted
 * @property {number} usersDeleted
 * @property {number} credentialsDeleted
 * @property {number} sessionsDeleted
 * @property {number} rolesDeleted
 * @property {number} permissionsDeleted
 * @property {number} rolePermissionMapsDeleted
 * @property {number} userRoleAssignmentsDeleted
 * @property {number} userRoleMapsDeleted
 * @property {number} credentialScopeAssignmentsDeleted
 * @property {number} requestHistoryDeleted
 * @property {number} auditRecordsDeleted
 * @property {string} [auditRecordId] The one system audit record that survives.
 *
 * @typedef {object} UserNukeResult `DELETE /v1.0/tenants/{t}/users/{u}/nuke`.
 * @property {string} tenantId
 * @property {string} userId
 * @property {string} [email]
 * @property {number} credentialsDeleted
 * @property {number} credentialScopeAssignmentsDeleted
 * @property {number} sessionsDeleted
 * @property {number} userRoleAssignmentsDeleted
 * @property {number} userRoleMapsDeleted
 * @property {number} requestHistoryDeleted
 * @property {string} [auditRecordId]
 *
 * @typedef {object} ProxyNode `GET /v1.0/proxy/nodes` (paged) and the drain routes (W14.5): one PepperX node as the
 *   embedded Switchboard of the replica that answered sees it. The counts are that replica's own.
 * @property {string} id The node's address as the node hostname resolves (`172.18.0.5`). The drain routes take it,
 *   or an instance identifier such as `node-rest@172.18.0.5`.
 * @property {string} hostname The address again.
 * @property {number} port The node's REST port.
 * @property {boolean} present False for a node drained in the database that no longer resolves; undrain removes it.
 * @property {boolean} healthy The REST health check passes.
 * @property {boolean} draining No new requests or connections on this replica (drained through Warden, or leaving
 *   the DNS answer).
 * @property {boolean} drainRequested A drain is recorded in Warden's database, so every replica applies it.
 * @property {string|null} drainStartedUtc
 * @property {string|null} drainDeadlineUtc When intercepted WebSockets and TCP sessions to the node are closed: the
 *   drain start plus `Shutdown.DrainTimeoutMs`. Null without a recorded drain.
 * @property {string|null} lastCheckUtc
 * @property {string|null} lastError The last health check error.
 * @property {number} inFlightRequests HTTP requests in flight to the node on this replica, every surface.
 * @property {number} tcpConnections TCP sessions (RESP, MCP over TCP) relayed by this replica.
 * @property {number} webSocketConnections Intercepted WebSocket connections on this replica.
 * @property {boolean} idle Nothing in flight to the node on this replica.
 * @property {ProxyNodeSurface[]} surfaces The node's instance of each surface's origin.
 * @property {string|null} reportedBy The instance ID of the replica that answered.
 *
 * @typedef {object} ProxyNodeSurface
 * @property {string} origin `node-rest`, `node-s3`, `node-resp`, ...
 * @property {string} instance `node-rest@172.18.0.5`.
 * @property {number} port
 * @property {boolean} healthy
 * @property {boolean} draining
 * @property {number} inFlightRequests
 * @property {number} tcpConnections
 *
 * @typedef {object} WardenInstance `GET /v1.0/proxy/instances` (paged, W14.5): a Warden replica, from the heartbeat
 *   lease each renews in the shared database.
 * @property {string} id The lease holder ID (host name plus a random suffix).
 * @property {string} hostname
 * @property {string|null} version Published by every replica with its heartbeat; null only for a build that does not.
 * @property {boolean} self The replica that answered this request, which behind the edge may not be the one that
 *   answered the node list: the Proxy page marks the node list's `reportedBy` instead.
 * @property {boolean} alive The heartbeat lease has not expired.
 * @property {boolean} draining The replica is shutting down (not ready, finishing its work). Not a node drain.
 * @property {string|null} startedUtc
 * @property {string|null} lastHeartbeatUtc
 * @property {string|null} expiresUtc When the heartbeat lease expires.
 * @property {string[]} leases Singleton leases held now (`maintenance`, `reconciler`).
 *
 * @typedef {object} PolicyPublication `GET` and `PUT /v1.0/protection-policies/{policyId}/publication` (ST18.2).
 * @property {string} policyId
 * @property {string} policyName
 * @property {'none'|'all'|'tenants'} scope
 * @property {string[]} tenantIds The chosen tenants, 1 to 1000; empty for the other scopes.
 *
 * @typedef {object} TenantProtectionPolicy `GET /v1.0/tenants/{tenantGuid}/protection-policies` (paged, ST18.2): a
 *   policy published to the tenant. It tells nothing about the storage nodes behind it.
 * @property {string} id
 * @property {string} name
 * @property {'replication'|'erasureCoding'} scheme
 * @property {number} copies
 * @property {number} dataShards
 * @property {number} parityShards
 * @property {'host'|'rack'|'zone'} failureDomainLevel
 * @property {number} storageOverhead Bytes on disk for every byte stored.
 * @property {boolean} isDefault
 * @property {boolean} available The cluster can hold data under it now.
 *
 * @typedef {object} SettingsUpdateResult `PUT /v1.0/settings`. A 400 `InvalidSettings` changes nothing and carries
 *   the per-field errors, `[{ field, message }]`, as `ErrorResponse.details`.
 * @property {object} settings The redacted settings after the update.
 * @property {string[]} appliedLive Dotted paths (PascalCase) applied without a restart.
 * @property {string[]} restartRequired Dotted paths (PascalCase) that need a restart.
 * @property {string[]} warnings For example a field that an environment variable overrides.
 * @property {boolean} persisted Whether the settings file was written.
 *
 * @typedef {object} TenantFileProtocols `GET` and `PUT /v1.0/tenants/{tenantGuid}/file-protocols` (FP9.2b).
 * @property {string} tenantId
 * @property {NfsTenantSettings} nfs
 * @property {SmbTenantSettings} smb (FP10.2c)
 * @property {FileProtocolLimits} system What the system allows (read-only).
 * @property {string} createdUtc
 * @property {string} lastUpdateUtc
 * `PUT` takes `TenantFileProtocolsRequest`, `{ nfs?: { enabled?, tls?, kerberos?, kerberosMinimumFlavor? }, smb?: { enabled?,
 * accessKey?, password?, kerberos?, encryption? } }`; fields left
 * out keep their values. 400 when `enabled` is true with both methods off (AUTH_SYS alone is never accepted), or a
 * method the system does not allow is turned on.
 *
 * @typedef {object} FileProtocolsConnect `GET /v1.0/tenants/{tenantGuid}/file-protocols/connect` (FP29.4): what anyone of the
 *   tenant needs to connect. The settings are those in force, the tenant's within what the system allows.
 * @property {string} tenantId
 * @property {{enabled: boolean, listening: boolean, tls: string, kerberos: string, kerberosFlavors: string[], hostnames: string[], port: number}} nfs
 * @property {{enabled: boolean, listening: boolean, accessKey: boolean, password: boolean, kerberos: boolean, encryption: string, hostnames: string[], port: number, minDialect: string}} smb
 *
 * @typedef {object} NfsTenantSettings
 * @property {boolean} enabled
 * @property {'off'|'allowed'|'required'} tls Mutual TLS with a client certificate registered on a credential.
 * @property {'off'|'allowed'|'required'} kerberos
 * @property {'krb5'|'krb5i'|'krb5p'} kerberosMinimumFlavor
 * @property {string[]} kerberosFlavors The flavors accepted, from the minimum up (read-only); empty when Kerberos is off.
 *
 * @typedef {object} SmbTenantSettings
 * @property {boolean} enabled
 * @property {boolean} accessKey A credential's access key and secret key sign in.
 * @property {boolean} password A user's ID and SMB password sign in.
 * @property {boolean} kerberos Refused while `system.smbKerberosAvailable` is false.
 * @property {'off'|'preferred'|'required'} encryption For SMB 3; SMB 2 is signed only.
 *
 * @typedef {object} FileProtocolLimits
 * @property {boolean} nfsListening Warden's NFS listener is on (`dataPlane.nfs.enabled`).
 * @property {('tls'|'kerberos')[]} allowedNfsMethods `files.allowedNfsMethods`.
 * @property {string[]} nfsHostnames The host names clients mount.
 * @property {number} nfsPort
 * @property {boolean} smbListening Warden's SMB listener is on (`dataPlane.smb.enabled`).
 * @property {('accessKey'|'password'|'kerberos')[]} allowedSmbMethods `files.allowedSmbMethods`.
 * @property {boolean} smbKerberosAvailable
 * @property {string[]} smbHostnames The host names SMB clients connect to.
 * @property {number} smbPort
 * @property {string} smbMinDialect The lowest dialect accepted, `2.0.2` by default.
 *
 * @typedef {object} ClientCertificate `/v1.0/tenants/{tenantGuid}/credentials/{credentialGuid}/certificates` (FP9.2).
 * @property {string} id `ccr_...`
 * @property {string} tenantId
 * @property {string} credentialId
 * @property {string} userId
 * @property {string} name
 * @property {string} thumbprint SHA-256, 64 lowercase hex characters; unique in the whole system.
 * @property {string} subject
 * @property {string} issuer
 * @property {string} serialNumber
 * @property {string} notBeforeUtc
 * @property {string} notAfterUtc
 * @property {string} certificatePem
 * @property {boolean} active
 * @property {string|null} lastUsedUtc
 * @property {string} createdUtc
 * @property {string} lastUpdateUtc
 * Create takes `ClientCertificateRequest` `{ name?, certificatePem, active? }` (the certificate only, never a key; at
 * most 16 per credential; 409 on a known thumbprint); update takes `name` and `active` only.
 *
 * @typedef {object} KerberosRealm `/v1.0/tenants/{tenantGuid}/kerberos-realms` (FP9.2a). The keytab is never returned.
 * @property {string} id `krb_...`
 * @property {string} tenantId
 * @property {string} realm Upper case, `CORP.EXAMPLE`; cannot change.
 * @property {string[]} kdcs
 * @property {'explicit'|'principalAsEmail'|'nameAtDomain'} mappingRule
 * @property {string|null} mappingDomain Needed for `nameAtDomain`.
 * @property {boolean} hasKeytab
 * @property {KerberosKeytabEntry[]} keytabEntries
 * @property {string|null} keytabUploadedUtc
 * @property {boolean} active
 * @property {string} createdUtc
 * @property {string} lastUpdateUtc
 *
 * @typedef {object} KerberosKeytabEntry
 * @property {string} principal `nfs/host@REALM`.
 * @property {number} keyVersion
 * @property {number} encryptionType
 * @property {string} encryptionTypeName
 * @property {boolean} supported
 *
 * @typedef {object} KerberosPrincipalMap `.../kerberos-realms/{realmGuid}/principals` (no update).
 * @property {string} id `kpm_...`
 * @property {string} tenantId
 * @property {string} realmId
 * @property {string} principal `alice` or `host/client.example`, without the realm.
 * @property {string} userId
 * @property {string} createdUtc
 * @property {string} lastUpdateUtc
 */

// ------------------------------------------------------------------------------------------------ routes

const T = '/v1.0/tenants/{tenantGuid}';

/**
 * Every route the dashboard calls. `source` names the plan item that owns it; `assumed` marks a route the server does
 * not register yet (none now). `returns` names the typedef above.
 */
export const WARDEN_ROUTES = Object.freeze({
  // Health and OpenAPI (W1).
  health: { method: 'GET', path: '/v1.0/api/health', source: 'W1', assumed: false, anonymous: true, returns: 'HealthReport' },
  ready: { method: 'GET', path: '/v1.0/api/ready', source: 'W1', assumed: false, anonymous: true, returns: 'ReadinessReport' },
  openApi: { method: 'GET', path: '/openapi.json', source: 'W1', assumed: false, anonymous: true, returns: 'OpenAPI 3 document' },

  // Token routes (W4).
  tokenIssue: { method: 'POST', path: '/v1.0/token', source: 'W4', assumed: false, anonymous: true, returns: 'TokenResponse' },
  tokenRefresh: { method: 'POST', path: '/v1.0/token/refresh', source: 'W4', assumed: false, returns: 'TokenResponse' },
  tokenValidate: { method: 'GET', path: '/v1.0/token', source: 'W4', assumed: false, returns: '{ valid: boolean }' },
  tokenDetails: { method: 'GET', path: '/v1.0/token/details', source: 'W4', assumed: false, returns: 'WhoAmI' },
  tokenRevoke: { method: 'DELETE', path: '/v1.0/token', source: 'W4', assumed: false, returns: '204' },
  whoami: { method: 'GET', path: '/v1.0/whoami', source: 'W4', assumed: false, returns: 'WhoAmI' },

  // Request history (W6).
  requestHistoryList: { method: 'GET', path: '/v1.0/api/request-history', source: 'W6', assumed: false, returns: 'EnumerationResult<RequestHistoryEntry>' },
  requestHistoryEnumerate: { method: 'POST', path: '/v1.0/api/request-history/enumerate', source: 'W6', assumed: false, returns: 'EnumerationResult<RequestHistoryEntry>' },
  requestHistorySummary: { method: 'GET', path: '/v1.0/api/request-history/summary', source: 'W6', assumed: false, returns: 'RequestHistorySummary' },
  requestHistoryRead: { method: 'GET', path: '/v1.0/api/request-history/{id}', source: 'W6', assumed: false, returns: 'RequestHistoryEntry' },
  requestHistoryDelete: { method: 'DELETE', path: '/v1.0/api/request-history/{id}', source: 'W6', assumed: false, returns: '204' },
  requestHistoryDeleteMany: { method: 'DELETE', path: '/v1.0/api/request-history', source: 'W6', assumed: false, returns: '{ deletedCount: number }' },

  // System administrators (W15).
  accountList: { method: 'GET', path: '/v1.0/accounts', source: 'W15', assumed: false, returns: 'EnumerationResult<Account>' },
  accountEnumerate: { method: 'POST', path: '/v1.0/accounts/enumerate', source: 'W15', assumed: false, returns: 'EnumerationResult<Account>' },
  accountCreate: { method: 'PUT', path: '/v1.0/accounts', source: 'W15', assumed: false, returns: 'Account' },
  accountRead: { method: 'GET', path: '/v1.0/accounts/{accountGuid}', source: 'W15', assumed: false, returns: 'Account' },
  accountUpdate: { method: 'PUT', path: '/v1.0/accounts/{accountGuid}', source: 'W15', assumed: false, returns: 'Account' },
  accountDelete: { method: 'DELETE', path: '/v1.0/accounts/{accountGuid}', source: 'W15', assumed: false, returns: '204' },
  adminList: { method: 'GET', path: '/v1.0/admins', source: 'W15', assumed: false, returns: 'EnumerationResult<Administrator>' },
  adminEnumerate: { method: 'POST', path: '/v1.0/admins/enumerate', source: 'W15', assumed: false, returns: 'EnumerationResult<Administrator>' },
  adminCreate: { method: 'PUT', path: '/v1.0/admins', source: 'W15', assumed: false, returns: 'Administrator' },
  adminRead: { method: 'GET', path: '/v1.0/admins/{adminGuid}', source: 'W15', assumed: false, returns: 'Administrator' },
  adminUpdate: { method: 'PUT', path: '/v1.0/admins/{adminGuid}', source: 'W15', assumed: false, returns: 'Administrator' },
  adminDelete: { method: 'DELETE', path: '/v1.0/admins/{adminGuid}', source: 'W15', assumed: false, returns: '204' },
  tenantList: { method: 'GET', path: '/v1.0/tenants', source: 'W15', assumed: false, returns: 'EnumerationResult<Tenant>' },
  tenantEnumerate: { method: 'POST', path: '/v1.0/tenants/enumerate', source: 'W15', assumed: false, returns: 'EnumerationResult<Tenant>' },
  tenantCreate: { method: 'PUT', path: '/v1.0/tenants', source: 'W15', assumed: false, returns: 'Tenant' },
  tenantRead: { method: 'GET', path: T, source: 'W15', assumed: false, returns: 'Tenant' },
  tenantUpdate: { method: 'PUT', path: T, source: 'W15', assumed: false, returns: 'Tenant' },
  tenantDelete: { method: 'DELETE', path: T, source: 'W15', assumed: false, returns: '204; 409 TenantHasContainers (details.containerCount) or Protected' },
  tenantNuke: { method: 'DELETE', path: `${T}/nuke`, source: 'W15', assumed: false, returns: 'TenantNukeResult; 503 TenantNukeIncomplete (details: TenantNukeResult)' },
  auditListAll: { method: 'GET', path: '/v1.0/audit', source: 'W15', assumed: false, returns: 'EnumerationResult<AuditRecord>' },
  auditEnumerateAll: { method: 'POST', path: '/v1.0/audit/enumerate', source: 'W15', assumed: false, returns: 'EnumerationResult<AuditRecord>' },
  auditReadAll: { method: 'GET', path: '/v1.0/audit/{auditGuid}', source: 'W15', assumed: false, returns: 'AuditRecord' },
  auditDeleteAll: { method: 'DELETE', path: '/v1.0/audit/{auditGuid}', source: 'W15', assumed: false, returns: '204' },
  auditDeleteManyAll: { method: 'POST', path: '/v1.0/audit/delete', source: 'W15', assumed: false, returns: '{ deletedCount: number }' },
  auditPruneAll: { method: 'POST', path: '/v1.0/audit/prune', source: 'W15', assumed: false, returns: '{ deletedCount: number }' },
  settingsRead: { method: 'GET', path: '/v1.0/settings', source: 'W15', assumed: false, returns: 'WardenSettings (redacted, with overriddenFields)' },
  settingsUpdate: { method: 'PUT', path: '/v1.0/settings', source: 'W15', assumed: false, returns: 'SettingsUpdateResult' },
  restart: { method: 'POST', path: '/v1.0/restart', source: 'W15', assumed: false, returns: '202' },
  containerFindings: { method: 'GET', path: '/v1.0/containers/findings', source: 'W15', assumed: false, returns: 'EnumerationResult<ReconcileFinding>' },

  // W14.5 proxy status and node drain: system administrators only (403 for anyone else).
  proxyNodes: { method: 'GET', path: '/v1.0/proxy/nodes', source: 'W14', assumed: false, returns: 'EnumerationResult<ProxyNode>' },
  proxyInstances: { method: 'GET', path: '/v1.0/proxy/instances', source: 'W14', assumed: false, returns: 'EnumerationResult<WardenInstance>' },
  proxyDrain: { method: 'POST', path: '/v1.0/proxy/nodes/{nodeId}/drain', source: 'W14', assumed: false, returns: 'ProxyNode; 404 NotFound (unknown node), 503 DataPlaneUnavailable' },
  proxyUndrain: { method: 'POST', path: '/v1.0/proxy/nodes/{nodeId}/undrain', source: 'W14', assumed: false, returns: 'ProxyNode; 404 NotFound (unknown node), 503 DataPlaneUnavailable' },

  // ST18.2 which tenants may choose a protection policy: system administrators. What a tenant may choose: its readers.
  policyPublicationRead: { method: 'GET', path: '/v1.0/protection-policies/{policyId}/publication', source: 'ST18', assumed: false, returns: 'PolicyPublication; 404 NotFound, 503 BackendUnavailable' },
  policyPublicationUpdate: { method: 'PUT', path: '/v1.0/protection-policies/{policyId}/publication', source: 'ST18', assumed: false, returns: 'PolicyPublication; 400 BadRequest, 404 NotFound, 503 BackendUnavailable' },
  tenantPolicyList: { method: 'GET', path: `${T}/protection-policies`, source: 'ST18', assumed: false, returns: 'EnumerationResult<TenantProtectionPolicy>' },
  tenantPolicyEnumerate: { method: 'POST', path: `${T}/protection-policies/enumerate`, source: 'ST18', assumed: false, returns: 'EnumerationResult<TenantProtectionPolicy>' },

  // Tenant-scoped (W15).
  userList: { method: 'GET', path: `${T}/users`, source: 'W15', assumed: false, returns: 'EnumerationResult<User>' },
  userEnumerate: { method: 'POST', path: `${T}/users/enumerate`, source: 'W15', assumed: false, returns: 'EnumerationResult<User>' },
  userCreate: { method: 'PUT', path: `${T}/users`, source: 'W15', assumed: false, returns: 'User' },
  userRead: { method: 'GET', path: `${T}/users/{userGuid}`, source: 'W15', assumed: false, returns: 'User' },
  userUpdate: { method: 'PUT', path: `${T}/users/{userGuid}`, source: 'W15', assumed: false, returns: 'User' },
  userDelete: { method: 'DELETE', path: `${T}/users/{userGuid}`, source: 'W15', assumed: false, returns: '204' },
  userNuke: { method: 'DELETE', path: `${T}/users/{userGuid}/nuke`, source: 'W15', assumed: false, returns: 'UserNukeResult' },
  userPermissions: { method: 'GET', path: `${T}/users/{userGuid}/permissions`, source: 'W15', assumed: false, returns: 'EffectivePermissions' },
  userSessionsRevoke: { method: 'DELETE', path: `${T}/users/{userGuid}/sessions`, source: 'W15', assumed: false, returns: '204' },
  credentialList: { method: 'GET', path: `${T}/credentials`, source: 'W15', assumed: false, returns: 'EnumerationResult<Credential>' },
  credentialEnumerate: { method: 'POST', path: `${T}/credentials/enumerate`, source: 'W15', assumed: false, returns: 'EnumerationResult<Credential>' },
  credentialCreate: { method: 'PUT', path: `${T}/credentials`, source: 'W15', assumed: false, returns: 'CredentialSecret' },
  credentialRead: { method: 'GET', path: `${T}/credentials/{credentialGuid}`, source: 'W15', assumed: false, returns: 'Credential' },
  credentialUpdate: { method: 'PUT', path: `${T}/credentials/{credentialGuid}`, source: 'W15', assumed: false, returns: 'Credential' },
  credentialDelete: { method: 'DELETE', path: `${T}/credentials/{credentialGuid}`, source: 'W15', assumed: false, returns: '204' },
  credentialRotate: { method: 'POST', path: `${T}/credentials/{credentialGuid}/rotate`, source: 'W15', assumed: false, returns: 'CredentialSecret' },
  credentialPermissions: { method: 'GET', path: `${T}/credentials/{credentialGuid}/permissions`, source: 'W15', assumed: false, returns: 'EffectivePermissions' },
  sessionList: { method: 'GET', path: `${T}/sessions`, source: 'W15', assumed: false, returns: 'EnumerationResult<AuthSession>' },
  sessionEnumerate: { method: 'POST', path: `${T}/sessions/enumerate`, source: 'W15', assumed: false, returns: 'EnumerationResult<AuthSession>' },
  sessionRevoke: { method: 'DELETE', path: `${T}/sessions/{sessionGuid}`, source: 'W15', assumed: false, returns: '204' },
  roleList: { method: 'GET', path: `${T}/roles`, source: 'W15', assumed: false, returns: 'EnumerationResult<Role>' },
  roleEnumerate: { method: 'POST', path: `${T}/roles/enumerate`, source: 'W15', assumed: false, returns: 'EnumerationResult<Role>' },
  roleCreate: { method: 'PUT', path: `${T}/roles`, source: 'W15', assumed: false, returns: 'Role' },
  roleRead: { method: 'GET', path: `${T}/roles/{roleGuid}`, source: 'W15', assumed: false, returns: 'Role' },
  roleUpdate: { method: 'PUT', path: `${T}/roles/{roleGuid}`, source: 'W15', assumed: false, returns: 'Role' },
  roleDelete: { method: 'DELETE', path: `${T}/roles/{roleGuid}`, source: 'W15', assumed: false, returns: '204' },
  roleBuiltIn: { method: 'GET', path: `${T}/roles/builtin`, source: 'W15', assumed: false, returns: 'Role[]' },
  roleClone: { method: 'POST', path: `${T}/roles/{roleGuid}/clone`, source: 'W15', assumed: false, returns: 'Role (body RoleRequest, name required)' },
  permissionList: { method: 'GET', path: `${T}/permissions`, source: 'W15', assumed: false, returns: 'EnumerationResult<Permission>' },
  permissionEnumerate: { method: 'POST', path: `${T}/permissions/enumerate`, source: 'W15', assumed: false, returns: 'EnumerationResult<Permission>' },
  permissionCreate: { method: 'PUT', path: `${T}/permissions`, source: 'W15', assumed: false, returns: 'Permission' },
  permissionRead: { method: 'GET', path: `${T}/permissions/{permissionGuid}`, source: 'W15', assumed: false, returns: 'Permission' },
  permissionUpdate: { method: 'PUT', path: `${T}/permissions/{permissionGuid}`, source: 'W15', assumed: false, returns: 'Permission' },
  permissionDelete: { method: 'DELETE', path: `${T}/permissions/{permissionGuid}`, source: 'W15', assumed: false, returns: '204' },
  rolePermissionMapList: { method: 'GET', path: `${T}/rolepermissionmaps`, source: 'W15', assumed: false, returns: 'EnumerationResult<RolePermissionMap>' },
  rolePermissionMapEnumerate: { method: 'POST', path: `${T}/rolepermissionmaps/enumerate`, source: 'W15', assumed: false, returns: 'EnumerationResult<RolePermissionMap>' },
  rolePermissionMapCreate: { method: 'PUT', path: `${T}/rolepermissionmaps`, source: 'W15', assumed: false, returns: 'RolePermissionMap' },
  rolePermissionMapRead: { method: 'GET', path: `${T}/rolepermissionmaps/{mapGuid}`, source: 'W15', assumed: false, returns: 'RolePermissionMap' },
  rolePermissionMapUpdate: { method: 'PUT', path: `${T}/rolepermissionmaps/{mapGuid}`, source: 'W15', assumed: false, returns: 'RolePermissionMap' },
  rolePermissionMapDelete: { method: 'DELETE', path: `${T}/rolepermissionmaps/{mapGuid}`, source: 'W15', assumed: false, returns: '204' },
  userRoleAssignmentList: { method: 'GET', path: `${T}/userroleassignments`, source: 'W15', assumed: false, returns: 'EnumerationResult<UserRoleAssignment>' },
  userRoleAssignmentEnumerate: { method: 'POST', path: `${T}/userroleassignments/enumerate`, source: 'W15', assumed: false, returns: 'EnumerationResult<UserRoleAssignment>' },
  userRoleAssignmentCreate: { method: 'PUT', path: `${T}/userroleassignments`, source: 'W15', assumed: false, returns: 'UserRoleAssignment' },
  userRoleAssignmentRead: { method: 'GET', path: `${T}/userroleassignments/{assignmentGuid}`, source: 'W15', assumed: false, returns: 'UserRoleAssignment' },
  userRoleAssignmentUpdate: { method: 'PUT', path: `${T}/userroleassignments/{assignmentGuid}`, source: 'W15', assumed: false, returns: 'UserRoleAssignment' },
  userRoleAssignmentDelete: { method: 'DELETE', path: `${T}/userroleassignments/{assignmentGuid}`, source: 'W15', assumed: false, returns: '204' },
  userRoleMapList: { method: 'GET', path: `${T}/userrolemaps`, source: 'W15', assumed: false, returns: 'EnumerationResult<UserRoleMap>' },
  userRoleMapEnumerate: { method: 'POST', path: `${T}/userrolemaps/enumerate`, source: 'W15', assumed: false, returns: 'EnumerationResult<UserRoleMap>' },
  userRoleMapCreate: { method: 'PUT', path: `${T}/userrolemaps`, source: 'W15', assumed: false, returns: 'UserRoleMap' },
  userRoleMapRead: { method: 'GET', path: `${T}/userrolemaps/{mapGuid}`, source: 'W15', assumed: false, returns: 'UserRoleMap' },
  userRoleMapUpdate: { method: 'PUT', path: `${T}/userrolemaps/{mapGuid}`, source: 'W15', assumed: false, returns: 'UserRoleMap' },
  userRoleMapDelete: { method: 'DELETE', path: `${T}/userrolemaps/{mapGuid}`, source: 'W15', assumed: false, returns: '204' },
  credentialScopeAssignmentList: { method: 'GET', path: `${T}/credentialscopeassignments`, source: 'W15', assumed: false, returns: 'EnumerationResult<CredentialScopeAssignment>' },
  credentialScopeAssignmentEnumerate: { method: 'POST', path: `${T}/credentialscopeassignments/enumerate`, source: 'W15', assumed: false, returns: 'EnumerationResult<CredentialScopeAssignment>' },
  credentialScopeAssignmentCreate: { method: 'PUT', path: `${T}/credentialscopeassignments`, source: 'W15', assumed: false, returns: 'CredentialScopeAssignment' },
  credentialScopeAssignmentRead: { method: 'GET', path: `${T}/credentialscopeassignments/{assignmentGuid}`, source: 'W15', assumed: false, returns: 'CredentialScopeAssignment' },
  credentialScopeAssignmentUpdate: { method: 'PUT', path: `${T}/credentialscopeassignments/{assignmentGuid}`, source: 'W15', assumed: false, returns: 'CredentialScopeAssignment' },
  credentialScopeAssignmentDelete: { method: 'DELETE', path: `${T}/credentialscopeassignments/{assignmentGuid}`, source: 'W15', assumed: false, returns: '204' },
  auditList: { method: 'GET', path: `${T}/audit`, source: 'W15', assumed: false, returns: 'EnumerationResult<AuditRecord>' },
  auditEnumerate: { method: 'POST', path: `${T}/audit/enumerate`, source: 'W15', assumed: false, returns: 'EnumerationResult<AuditRecord>' },
  auditRead: { method: 'GET', path: `${T}/audit/{auditGuid}`, source: 'W15', assumed: false, returns: 'AuditRecord' },
  auditDelete: { method: 'DELETE', path: `${T}/audit/{auditGuid}`, source: 'W15', assumed: false, returns: '204' },
  auditDeleteMany: { method: 'POST', path: `${T}/audit/delete`, source: 'W15', assumed: false, returns: '{ deletedCount: number }' },
  auditPrune: { method: 'POST', path: `${T}/audit/prune`, source: 'W15', assumed: false, returns: '{ deletedCount: number }' },
  registryList: { method: 'GET', path: `${T}/containers`, source: 'W15', assumed: false, returns: 'EnumerationResult<ContainerRegistryEntry>' },
  registryEnumerate: { method: 'POST', path: `${T}/containers/enumerate`, source: 'W15', assumed: false, returns: 'EnumerationResult<ContainerRegistryEntry>' },
  registryRead: { method: 'GET', path: `${T}/containers/{containerGuid}`, source: 'W15', assumed: false, returns: 'ContainerRegistryEntry' },
  containerAdopt: { method: 'POST', path: `${T}/containers/adopt`, source: 'W15', assumed: false, returns: 'ContainerRegistryEntry' },
  containerRelease: { method: 'POST', path: `${T}/containers/{containerGuid}/release`, source: 'W15', assumed: false, returns: '204' },
  containerFileAccess: { method: 'PUT', path: `${T}/containers/{containerGuid}/file-access`, source: 'FP29', assumed: false, returns: 'ContainerRegistryEntry (body { nfs?, smb?, readOnly? })' },
  containerRespIndex: { method: 'PUT', path: `${T}/containers/{containerGuid}/resp-index`, source: 'W15', assumed: false, returns: 'ContainerRegistryEntry (body { index })' },

  // FP10.2a: a user's SMB password.
  smbPasswordSet: { method: 'PUT', path: `${T}/users/{userGuid}/smb-password`, source: 'FP10', assumed: false, returns: 'User (body { password }); 400 BadRequest' },
  smbPasswordRemove: { method: 'DELETE', path: `${T}/users/{userGuid}/smb-password`, source: 'FP10', assumed: false, returns: '204' },

  // FP9: NFS through Warden. Tenant file-protocol settings, client certificates on credentials, Kerberos realms.
  fileProtocolsRead: { method: 'GET', path: `${T}/file-protocols`, source: 'FP9', assumed: false, returns: 'TenantFileProtocols' },
  fileProtocolsConnect: { method: 'GET', path: `${T}/file-protocols/connect`, source: 'FP29', assumed: false, returns: 'FileProtocolsConnect' },
  fileProtocolsUpdate: { method: 'PUT', path: `${T}/file-protocols`, source: 'FP9', assumed: false, returns: 'TenantFileProtocols; 400 BadRequest' },
  // FP16.6: open files and locks. The nodes answer, so 503 means that none did.
  fileHoldList: { method: 'GET', path: `${T}/file-protocols/holds`, source: 'FP16', assumed: false, returns: 'EnumerationResult<FileHold>; 503 BackendUnavailable' },
  fileHoldEnumerate: { method: 'POST', path: `${T}/file-protocols/holds/enumerate`, source: 'FP16', assumed: false, returns: 'EnumerationResult<FileHold>; 503 BackendUnavailable' },
  fileHoldRelease: { method: 'POST', path: `${T}/file-protocols/holds/release`, source: 'FP16', assumed: false, returns: 'FileHoldReleaseResult; 400 BadRequest, 404 NotFound, 503 BackendUnavailable' },
  clientCertificateList: { method: 'GET', path: `${T}/credentials/{credentialGuid}/certificates`, source: 'FP9', assumed: false, returns: 'EnumerationResult<ClientCertificate>' },
  clientCertificateEnumerate: { method: 'POST', path: `${T}/credentials/{credentialGuid}/certificates/enumerate`, source: 'FP9', assumed: false, returns: 'EnumerationResult<ClientCertificate>' },
  clientCertificateCreate: { method: 'PUT', path: `${T}/credentials/{credentialGuid}/certificates`, source: 'FP9', assumed: false, returns: 'ClientCertificate; 400 BadRequest, 409 Conflict' },
  clientCertificateRead: { method: 'GET', path: `${T}/credentials/{credentialGuid}/certificates/{certificateGuid}`, source: 'FP9', assumed: false, returns: 'ClientCertificate' },
  clientCertificateUpdate: { method: 'PUT', path: `${T}/credentials/{credentialGuid}/certificates/{certificateGuid}`, source: 'FP9', assumed: false, returns: 'ClientCertificate (name, active)' },
  clientCertificateDelete: { method: 'DELETE', path: `${T}/credentials/{credentialGuid}/certificates/{certificateGuid}`, source: 'FP9', assumed: false, returns: '204' },
  kerberosRealmList: { method: 'GET', path: `${T}/kerberos-realms`, source: 'FP9', assumed: false, returns: 'EnumerationResult<KerberosRealm>' },
  kerberosRealmEnumerate: { method: 'POST', path: `${T}/kerberos-realms/enumerate`, source: 'FP9', assumed: false, returns: 'EnumerationResult<KerberosRealm>' },
  kerberosRealmCreate: { method: 'PUT', path: `${T}/kerberos-realms`, source: 'FP9', assumed: false, returns: 'KerberosRealm; 409 Conflict' },
  kerberosRealmRead: { method: 'GET', path: `${T}/kerberos-realms/{realmGuid}`, source: 'FP9', assumed: false, returns: 'KerberosRealm' },
  kerberosRealmUpdate: { method: 'PUT', path: `${T}/kerberos-realms/{realmGuid}`, source: 'FP9', assumed: false, returns: 'KerberosRealm' },
  kerberosRealmDelete: { method: 'DELETE', path: `${T}/kerberos-realms/{realmGuid}`, source: 'FP9', assumed: false, returns: '204' },
  kerberosKeytabUpload: { method: 'PUT', path: `${T}/kerberos-realms/{realmGuid}/keytab`, source: 'FP9', assumed: false, returns: 'KerberosRealm (body { keytabBase64 }); 400 BadRequest' },
  kerberosKeytabRemove: { method: 'DELETE', path: `${T}/kerberos-realms/{realmGuid}/keytab`, source: 'FP9', assumed: false, returns: '204' },
  kerberosPrincipalList: { method: 'GET', path: `${T}/kerberos-realms/{realmGuid}/principals`, source: 'FP9', assumed: false, returns: 'EnumerationResult<KerberosPrincipalMap>' },
  kerberosPrincipalEnumerate: { method: 'POST', path: `${T}/kerberos-realms/{realmGuid}/principals/enumerate`, source: 'FP9', assumed: false, returns: 'EnumerationResult<KerberosPrincipalMap>' },
  kerberosPrincipalCreate: { method: 'PUT', path: `${T}/kerberos-realms/{realmGuid}/principals`, source: 'FP9', assumed: false, returns: 'KerberosPrincipalMap; 404 NotFound (user), 409 Conflict' },
  kerberosPrincipalRead: { method: 'GET', path: `${T}/kerberos-realms/{realmGuid}/principals/{mapGuid}`, source: 'FP9', assumed: false, returns: 'KerberosPrincipalMap' },
  kerberosPrincipalDelete: { method: 'DELETE', path: `${T}/kerberos-realms/{realmGuid}/principals/{mapGuid}`, source: 'FP9', assumed: false, returns: '204' },
});

/** Route IDs the server does not register yet (none now). */
export const ASSUMED_ROUTE_IDS = Object.freeze(Object.keys(WARDEN_ROUTES).filter((id) => WARDEN_ROUTES[id].assumed));

// ----------------------------------------------------------------------------------------- collections

/**
 * Standard collections, keyed by the name pages use. `scope: 'tenant'` means the path carries `{tenantGuid}`.
 * `idParam` is the route parameter for one record; `routes` names the `WARDEN_ROUTES` entries.
 */
export const COLLECTIONS = Object.freeze({
  accounts: { scope: 'system', idParam: 'accountGuid', routes: { list: 'accountList', enumerate: 'accountEnumerate', create: 'accountCreate', read: 'accountRead', update: 'accountUpdate', remove: 'accountDelete' } },
  admins: { scope: 'system', idParam: 'adminGuid', routes: { list: 'adminList', enumerate: 'adminEnumerate', create: 'adminCreate', read: 'adminRead', update: 'adminUpdate', remove: 'adminDelete' } },
  tenants: { scope: 'system', idParam: 'tenantGuid', routes: { list: 'tenantList', enumerate: 'tenantEnumerate', create: 'tenantCreate', read: 'tenantRead', update: 'tenantUpdate', remove: 'tenantDelete' } },
  users: { scope: 'tenant', idParam: 'userGuid', routes: { list: 'userList', enumerate: 'userEnumerate', create: 'userCreate', read: 'userRead', update: 'userUpdate', remove: 'userDelete' } },
  credentials: { scope: 'tenant', idParam: 'credentialGuid', routes: { list: 'credentialList', enumerate: 'credentialEnumerate', create: 'credentialCreate', read: 'credentialRead', update: 'credentialUpdate', remove: 'credentialDelete' } },
  sessions: { scope: 'tenant', idParam: 'sessionGuid', routes: { list: 'sessionList', enumerate: 'sessionEnumerate', remove: 'sessionRevoke' } },
  roles: { scope: 'tenant', idParam: 'roleGuid', routes: { list: 'roleList', enumerate: 'roleEnumerate', create: 'roleCreate', read: 'roleRead', update: 'roleUpdate', remove: 'roleDelete' } },
  permissions: { scope: 'tenant', idParam: 'permissionGuid', routes: { list: 'permissionList', enumerate: 'permissionEnumerate', create: 'permissionCreate', read: 'permissionRead', update: 'permissionUpdate', remove: 'permissionDelete' } },
  rolePermissionMaps: { scope: 'tenant', idParam: 'mapGuid', routes: { list: 'rolePermissionMapList', enumerate: 'rolePermissionMapEnumerate', create: 'rolePermissionMapCreate', read: 'rolePermissionMapRead', update: 'rolePermissionMapUpdate', remove: 'rolePermissionMapDelete' } },
  userRoleAssignments: { scope: 'tenant', idParam: 'assignmentGuid', routes: { list: 'userRoleAssignmentList', enumerate: 'userRoleAssignmentEnumerate', create: 'userRoleAssignmentCreate', read: 'userRoleAssignmentRead', update: 'userRoleAssignmentUpdate', remove: 'userRoleAssignmentDelete' } },
  userRoleMaps: { scope: 'tenant', idParam: 'mapGuid', routes: { list: 'userRoleMapList', enumerate: 'userRoleMapEnumerate', create: 'userRoleMapCreate', read: 'userRoleMapRead', update: 'userRoleMapUpdate', remove: 'userRoleMapDelete' } },
  credentialScopeAssignments: { scope: 'tenant', idParam: 'assignmentGuid', routes: { list: 'credentialScopeAssignmentList', enumerate: 'credentialScopeAssignmentEnumerate', create: 'credentialScopeAssignmentCreate', read: 'credentialScopeAssignmentRead', update: 'credentialScopeAssignmentUpdate', remove: 'credentialScopeAssignmentDelete' } },
  audit: { scope: 'tenant', idParam: 'auditGuid', routes: { list: 'auditList', enumerate: 'auditEnumerate', read: 'auditRead', remove: 'auditDelete' } },
  auditAll: { scope: 'system', idParam: 'auditGuid', routes: { list: 'auditListAll', enumerate: 'auditEnumerateAll', read: 'auditReadAll', remove: 'auditDeleteAll' } },
  registry: { scope: 'tenant', idParam: 'containerGuid', routes: { list: 'registryList', enumerate: 'registryEnumerate', read: 'registryRead' } },
  findings: { scope: 'system', idParam: 'id', routes: { list: 'containerFindings' } },
  protectionPolicies: { scope: 'tenant', idParam: 'policyId', routes: { list: 'tenantPolicyList', enumerate: 'tenantPolicyEnumerate' } },
  proxyNodes: { scope: 'system', idParam: 'nodeId', routes: { list: 'proxyNodes' } },
  proxyInstances: { scope: 'system', idParam: 'id', routes: { list: 'proxyInstances' } },
  // FP9. A nested collection names its parent's route parameter in `parent`; pass it as the third `collection` argument.
  kerberosRealms: { scope: 'tenant', idParam: 'realmGuid', routes: { list: 'kerberosRealmList', enumerate: 'kerberosRealmEnumerate', create: 'kerberosRealmCreate', read: 'kerberosRealmRead', update: 'kerberosRealmUpdate', remove: 'kerberosRealmDelete' } },
  kerberosPrincipals: { scope: 'tenant', parent: 'realmGuid', idParam: 'mapGuid', routes: { list: 'kerberosPrincipalList', enumerate: 'kerberosPrincipalEnumerate', create: 'kerberosPrincipalCreate', read: 'kerberosPrincipalRead', remove: 'kerberosPrincipalDelete' } },
  clientCertificates: { scope: 'tenant', parent: 'credentialGuid', idParam: 'certificateGuid', routes: { list: 'clientCertificateList', enumerate: 'clientCertificateEnumerate', create: 'clientCertificateCreate', read: 'clientCertificateRead', update: 'clientCertificateUpdate', remove: 'clientCertificateDelete' } },
});

// ---------------------------------------------------------------------------------------------- client

/**
 * The Warden management client.
 *
 * @param {object} options See `createTransport`.
 */
export default class WardenApi {
  constructor(options) {
    this.transport = createTransport(options);
    this.baseUrl = this.transport.baseUrl;
  }

  /**
   * Call a route by its `WARDEN_ROUTES` ID.
   *
   * @param {string} routeId
   * @param {object} [options]
   * @param {object} [options.params] Path parameters.
   * @param {object} [options.query]
   * @param {*} [options.body]
   * @param {object} [options.headers]
   * @param {AbortSignal} [options.signal]
   */
  call(routeId, { params = {}, query, body, headers, signal } = {}) {
    const route = WARDEN_ROUTES[routeId];
    if (!route) throw new Error(`Unknown Warden route ${routeId}.`);
    return this.transport.request(route.method, fillPath(route.path, params), {
      query,
      body,
      headers,
      signal,
      authenticated: !route.anonymous,
    });
  }

  // ------------------------------------------------------------------ health and OpenAPI

  /** @returns {Promise<HealthReport>} */
  health() {
    return this.call('health');
  }

  /** @returns {Promise<ReadinessReport>} */
  ready() {
    return this.call('ready');
  }

  /** @returns {Promise<object>} The management API's OpenAPI document. */
  openApi() {
    return this.call('openApi');
  }

  // ------------------------------------------------------------------ tokens

  /**
   * Issue a session token.
   *
   * @param {object} login
   * @param {'password'|'accessKey'} login.method
   * @param {string} [login.email]
   * @param {string} [login.password]
   * @param {string} [login.tenantId] Sent as `x-tenant-guid`. Without it, an email and password sign in an administrator.
   * @param {string} [login.accessKey]
   * @param {string} [login.secretKey]
   * @returns {Promise<TokenResponse>}
   */
  issueToken({ method, email, password, tenantId, accessKey, secretKey }) {
    const headers = {};
    if (method === 'accessKey') {
      headers['x-access-key'] = accessKey;
      headers['x-secret-key'] = secretKey;
    } else {
      headers['x-email'] = email;
      headers['x-password'] = password;
    }
    if (tenantId) headers['x-tenant-guid'] = tenantId;
    return this.call('tokenIssue', { headers });
  }

  /** @returns {Promise<TokenResponse>} */
  refreshToken() {
    return this.call('tokenRefresh');
  }

  /** @returns {Promise<{valid: boolean}>} */
  validateToken() {
    return this.call('tokenValidate');
  }

  /** @returns {Promise<WhoAmI>} */
  tokenDetails() {
    return this.call('tokenDetails');
  }

  /** @returns {Promise<null>} */
  revokeToken() {
    return this.call('tokenRevoke');
  }

  /** @returns {Promise<WhoAmI>} */
  whoami() {
    return this.call('whoami');
  }

  // ------------------------------------------------------------------ request history (W6)

  /**
   * One page of request history.
   *
   * @param {object} [filters] `method`, `statusCode`, `pathContains`, `protocol`, `userId`, `tenantId` (system
   *   administrators), `fromUtc`, `toUtc`, plus table state for `toEnumerationQuery`.
   */
  async requestHistory(filters = {}) {
    const { page, pageSize, ordering, ...rest } = filters;
    const query = { ...toEnumerationQuery({ page, pageSize, ordering }), ...rest };
    return toPage(await this.call('requestHistoryList', { query }));
  }

  /** @returns {Promise<RequestHistorySummary>} */
  requestHistorySummary({ fromUtc, toUtc, bucketMinutes, ...filters }) {
    return this.call('requestHistorySummary', { query: { fromUtc, toUtc, bucketMinutes, ...filters } });
  }

  /** @returns {Promise<RequestHistoryEntry>} */
  requestHistoryEntry(id) {
    return this.call('requestHistoryRead', { params: { id } });
  }

  deleteRequestHistoryEntry(id) {
    return this.call('requestHistoryDelete', { params: { id } });
  }

  /** @returns {Promise<{deletedCount: number}>} */
  deleteRequestHistory(filters = {}) {
    return this.call('requestHistoryDeleteMany', { query: filters });
  }

  // ------------------------------------------------------------------ collections (W15)

  /**
   * Operations on a standard collection.
   *
   * @param {string} name A `COLLECTIONS` key.
   * @param {string} [tenantId] Required for tenant-scoped collections.
   * @param {string} [parentId] The parent record of a nested collection (its `parent` route parameter).
   */
  collection(name, tenantId = null, parentId = null) {
    const definition = COLLECTIONS[name];
    if (!definition) throw new Error(`Unknown collection ${name}.`);
    const base = { ...(definition.scope === 'tenant' ? { tenantGuid: tenantId } : {}), ...(definition.parent ? { [definition.parent]: parentId } : {}) };
    const id = (recordId) => ({ ...base, [definition.idParam]: recordId });
    const has = (operation) => Boolean(definition.routes[operation]);

    return {
      definition,
      has,
      /** One page, through `GET` with query parameters. */
      list: async (state = {}, filters = {}) =>
        toPage(await this.call(definition.routes.list, { params: base, query: { ...toEnumerationQuery(state), ...filters } })),
      /** One page, through `POST .../enumerate` with the query in the body. */
      enumerate: async (state = {}, filters = {}) =>
        toPage(await this.call(definition.routes.enumerate, { params: base, body: { ...toEnumerationQuery(state), ...filters } })),
      read: (recordId) => this.call(definition.routes.read, { params: id(recordId) }),
      create: (body) => this.call(definition.routes.create, { params: base, body }),
      update: (recordId, body) => this.call(definition.routes.update, { params: id(recordId), body }),
      remove: (recordId) => this.call(definition.routes.remove, { params: id(recordId) }),
    };
  }

  /** @returns {Promise<CredentialSecret>} */
  rotateCredential(tenantId, credentialId) {
    return this.call('credentialRotate', { params: { tenantGuid: tenantId, credentialGuid: credentialId } });
  }

  /**
   * Copy a role (built-in or custom) with its permissions into a new tenant role.
   * @param {{name: string, description?: string}} body The server requires `name`.
   * @returns {Promise<Role>}
   */
  cloneRole(tenantId, roleId, body) {
    return this.call('roleClone', { params: { tenantGuid: tenantId, roleGuid: roleId }, body });
  }

  /** @returns {Promise<Role[]>} */
  builtInRoles(tenantId) {
    return this.call('roleBuiltIn', { params: { tenantGuid: tenantId } });
  }

  revokeUserSessions(tenantId, userId) {
    return this.call('userSessionsRevoke', { params: { tenantGuid: tenantId, userGuid: userId } });
  }

  /** @returns {Promise<EffectivePermissions>} */
  effectivePermissions(tenantId, principalType, principalId) {
    return principalType === 'Credential'
      ? this.call('credentialPermissions', { params: { tenantGuid: tenantId, credentialGuid: principalId } })
      : this.call('userPermissions', { params: { tenantGuid: tenantId, userGuid: principalId } });
  }

  /**
   * Delete audit records older than a moment: one tenant's, or with no tenant, every record (system administrators).
   * @returns {Promise<{deletedCount: number}>}
   */
  pruneAudit(tenantId, olderThanUtc) {
    return tenantId
      ? this.call('auditPrune', { params: { tenantGuid: tenantId }, body: { olderThanUtc } })
      : this.call('auditPruneAll', { body: { olderThanUtc } });
  }

  /**
   * Delete every audit record that matches an `AuditQuery` filter (`eventTypes`, `principalId`, `fromUtc`, `toUtc`,
   * ...). With no tenant, the system route (any tenant, or `tenantId` in the filter).
   * @returns {Promise<{deletedCount: number}>}
   */
  deleteAudit(tenantId, filter = {}) {
    return tenantId ? this.call('auditDeleteMany', { params: { tenantGuid: tenantId }, body: filter }) : this.call('auditDeleteManyAll', { body: filter });
  }

  /** @returns {Promise<ContainerRegistryEntry>} */
  adoptContainer(tenantId, { backendName, name }) {
    return this.call('containerAdopt', { params: { tenantGuid: tenantId }, body: { backendName, name } });
  }

  releaseContainer(tenantId, containerId) {
    return this.call('containerRelease', { params: { tenantGuid: tenantId, containerGuid: containerId } });
  }

  /**
   * Offer a container over NFS and SMB, or not, or for reading only; fields left out keep their values.
   * @param {{nfs?: boolean, smb?: boolean, readOnly?: boolean}} change
   * @returns {Promise<ContainerRegistryEntry>}
   */
  setFileAccess(tenantId, containerId, change) {
    return this.call('containerFileAccess', { params: { tenantGuid: tenantId, containerGuid: containerId }, body: change });
  }

  /**
   * Map a container to one of the tenant's RESP database indexes.
   * @returns {Promise<ContainerRegistryEntry>}
   */
  setRespIndex(tenantId, containerId, index) {
    return this.call('containerRespIndex', { params: { tenantGuid: tenantId, containerGuid: containerId }, body: { index: Number(index) } });
  }

  /**
   * Reconcile findings; `refresh` runs a reconcile pass first.
   * @returns {Promise<EnumerationResult<ReconcileFinding>>}
   */
  findings({ refresh = false } = {}) {
    return this.call('containerFindings', { query: refresh ? { refresh: true } : undefined });
  }

  /**
   * Delete a tenant and everything it owns (system administrators only, D18). The confirmation is the tenant ID.
   * Resolves with the `TenantNukeResult`; rejects with a `WardenApiError` whose `code` is `TenantNukeIncomplete` (503,
   * `details` is the partial result) when some backend containers could not be deleted. Running it again resumes.
   * @returns {Promise<TenantNukeResult>}
   */
  nukeTenant(tenantId, confirm) {
    return this.call('tenantNuke', { params: { tenantGuid: tenantId }, query: { confirm } });
  }

  /**
   * Delete a user and everything it owns (system administrators, or a tenant administrator in its own tenant).
   * @returns {Promise<UserNukeResult>}
   */
  nukeUser(tenantId, userId) {
    return this.call('userNuke', { params: { tenantGuid: tenantId, userGuid: userId } });
  }

  /**
   * Every PepperX node, as the replica that answered sees it (the route is paged; this gathers every page).
   * @returns {Promise<ProxyNode[]>}
   */
  proxyNodes() {
    return listAll(this.collection('proxyNodes').list);
  }

  /**
   * Every Warden replica sharing this database (every page).
   * @returns {Promise<WardenInstance[]>}
   */
  proxyInstances() {
    return listAll(this.collection('proxyInstances').list);
  }

  /**
   * Drain a node on every replica, or end its drain. `nodeId` is the node's address or an instance identifier such
   * as `node-rest@10.0.0.7`.
   * @returns {Promise<ProxyNode>}
   */
  drainNode(nodeId, drain = true) {
    return this.call(drain ? 'proxyDrain' : 'proxyUndrain', { params: { nodeId } });
  }

  /** @returns {Promise<ProxyNode>} */
  undrainNode(nodeId) {
    return this.drainNode(nodeId, false);
  }

  /** @returns {Promise<PolicyPublication>} */
  policyPublication(policyId) {
    return this.call('policyPublicationRead', { params: { policyId } });
  }

  /**
   * Publish a protection policy to no tenant, all tenants, or chosen ones. `tenantIds` is sent for `tenants` only: the
   * server refuses it otherwise.
   * @param {string} policyId
   * @param {{scope: 'none'|'all'|'tenants', tenantIds?: string[]}} publication
   * @returns {Promise<PolicyPublication>}
   */
  publishPolicy(policyId, { scope, tenantIds = [] }) {
    return this.call('policyPublicationUpdate', { params: { policyId }, body: scope === 'tenants' ? { scope, tenantIds } : { scope } });
  }

  /**
   * Every protection policy published to a tenant.
   * @returns {Promise<TenantProtectionPolicy[]>}
   */
  offeredPolicies(tenantId) {
    return listAll(this.collection('protectionPolicies', tenantId).list);
  }

  /** @returns {Promise<object>} Redacted settings; secrets read `[redacted]`. */
  settings() {
    return this.call('settingsRead');
  }

  /**
   * Save changed settings. Send only what changed; never send `[redacted]` back.
   * @returns {Promise<SettingsUpdateResult>}
   */
  updateSettings(changes) {
    return this.call('settingsUpdate', { body: changes });
  }

  restart() {
    return this.call('restart');
  }

  // ------------------------------------------------------------------ file protocols (FP9)

  /** @returns {Promise<TenantFileProtocols>} */
  fileProtocols(tenantId) {
    return this.call('fileProtocolsRead', { params: { tenantGuid: tenantId } });
  }

  /** How to connect over NFS and SMB, for anyone of the tenant. @returns {Promise<FileProtocolsConnect>} */
  fileProtocolsConnect(tenantId) {
    return this.call('fileProtocolsConnect', { params: { tenantGuid: tenantId } });
  }

  /**
   * Change the tenant's NFS settings; fields left out keep their values.
   * @param {{enabled?: boolean, tls?: string, kerberos?: string, kerberosMinimumFlavor?: string}} nfs
   * @returns {Promise<TenantFileProtocols>}
   */
  updateFileProtocols(tenantId, nfs) {
    return this.call('fileProtocolsUpdate', { params: { tenantGuid: tenantId }, body: { nfs } });
  }

  /**
   * Change the tenant's SMB settings (FP10); fields left out keep their values.
   * @param {{enabled?: boolean, accessKey?: boolean, password?: boolean, kerberos?: boolean, encryption?: string}} smb
   * @returns {Promise<TenantFileProtocols>}
   */
  updateSmbSettings(tenantId, smb) {
    return this.call('fileProtocolsUpdate', { params: { tenantGuid: tenantId }, body: { smb } });
  }

  /**
   * One page of what NFS and SMB clients hold in the tenant's containers (FP16.6), in the form of the node's `FileHold`
   * (`utils/fileHolds.js`).
   * @param {{kind?: string, protocol?: string, clientId?: string, container?: string, pageSize?: number, skip?: number}} query
   */
  async fileHolds(tenantId, { pageSize = 25, skip = 0, ...filters } = {}) {
    const page = toPage(await this.call('fileHoldList', { params: { tenantGuid: tenantId }, query: { ...filters, maxResults: pageSize, skip: skip || undefined } }));
    return { items: page.items.map(toFileHold), totalCount: page.totalRecords };
  }

  /**
   * Release one open file or lock, or everything a client holds in the tenant's containers. Takes up to about 10 s.
   * @param {{Id?: string, ClientId?: string, Reason?: string}} request
   */
  async releaseFileHolds(tenantId, { Id: id, ClientId: clientId, Reason: reason }) {
    return toReleaseResult(await this.call('fileHoldRelease', { params: { tenantGuid: tenantId }, body: { id, clientId, reason } }));
  }

  /**
   * Set or replace a user's SMB password (FP10.2a). SMB sessions made with the one before it end.
   * @returns {Promise<User>}
   */
  setSmbPassword(tenantId, userId, password) {
    return this.call('smbPasswordSet', { params: { tenantGuid: tenantId, userGuid: userId }, body: { password } });
  }

  removeSmbPassword(tenantId, userId) {
    return this.call('smbPasswordRemove', { params: { tenantGuid: tenantId, userGuid: userId } });
  }

  /**
   * Every client certificate registered on a credential (at most 16).
   * @returns {Promise<ClientCertificate[]>}
   */
  clientCertificates(tenantId, credentialId) {
    return listAll(this.collection('clientCertificates', tenantId, credentialId).list);
  }

  /**
   * Register a client certificate (PEM, the certificate only) on a credential.
   * @param {{certificatePem: string, name?: string, active?: boolean}} body
   * @returns {Promise<ClientCertificate>}
   */
  registerClientCertificate(tenantId, credentialId, body) {
    return this.collection('clientCertificates', tenantId, credentialId).create(body);
  }

  /**
   * Rename, enable, or disable a client certificate (the PEM never changes).
   * @param {{name?: string, active?: boolean}} body
   * @returns {Promise<ClientCertificate>}
   */
  updateClientCertificate(tenantId, credentialId, certificateId, body) {
    return this.collection('clientCertificates', tenantId, credentialId).update(certificateId, body);
  }

  removeClientCertificate(tenantId, credentialId, certificateId) {
    return this.collection('clientCertificates', tenantId, credentialId).remove(certificateId);
  }

  /**
   * Store a realm's service keytab, replacing any before it.
   * @param {string} keytabBase64 The MIT keytab file, base64 (at most 1 MiB before encoding).
   * @returns {Promise<KerberosRealm>}
   */
  uploadKeytab(tenantId, realmId, keytabBase64) {
    return this.call('kerberosKeytabUpload', { params: { tenantGuid: tenantId, realmGuid: realmId }, body: { keytabBase64 } });
  }

  removeKeytab(tenantId, realmId) {
    return this.call('kerberosKeytabRemove', { params: { tenantGuid: tenantId, realmGuid: realmId } });
  }

  /**
   * Every principal mapped explicitly in a realm.
   * @returns {Promise<KerberosPrincipalMap[]>}
   */
  principalMaps(tenantId, realmId) {
    return listAll(this.collection('kerberosPrincipals', tenantId, realmId).list);
  }

  /**
   * Map a principal (without the realm) to a user.
   * @param {{principal: string, userId: string}} body
   * @returns {Promise<KerberosPrincipalMap>}
   */
  mapPrincipal(tenantId, realmId, body) {
    return this.collection('kerberosPrincipals', tenantId, realmId).create(body);
  }

  unmapPrincipal(tenantId, realmId, mapId) {
    return this.collection('kerberosPrincipals', tenantId, realmId).remove(mapId);
  }

  // ------------------------------------------------------------------ API Explorer

  /** Run any request with the session token and return the raw `Response`. */
  executeRaw(request) {
    return this.transport.executeRaw(request);
  }
}

/** The value Warden puts in place of a secret (`SettingsRedactor.Redacted`). */
export const REDACTED = '[redacted]';
