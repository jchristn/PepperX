/**
 * Storage administration: cluster members, storage nodes, volumes, protection policies, jobs, files without a database
 * row, and rebalance plans. The REST and WebSocket clients share every method; see the Storage section of
 * docs/REST_API.md.
 */

import { PepperXFileClient } from './files.js';
import { createPepperXError } from './errors.js';
import { toDate, toOptionalDate, toPage, toWireQuery } from './mappers.js';
import type { EnumerationQuery, EnumerationResult, ServerMode } from './types.js';

// ---------------------------------------------------------------------- enums

/**
 * What a member of the cluster does.
 *
 * - `Controller`: Serves clients and owns no data.
 * - `StorageNode`: Keeps shards.
 */
export type NodeRole = 'Controller' | 'StorageNode';

/**
 * State of a storage node. When several apply, the one that says most about the data wins: Retired, Drained, Down,
 * Suspect, Draining, Healthy.
 *
 * - `Healthy`: It answers, and takes new shards.
 * - `Suspect`: It has not answered for a short time. Nothing is written to it, and reads prefer others.
 * - `Down`: It has not answered for longer. Its shards count as unavailable, and are rebuilt elsewhere after a delay.
 * - `Draining`: Its shards are moving to other storage nodes. It takes no new ones.
 * - `Drained`: It holds no shards and can be retired.
 * - `Retired`: It left the cluster for good.
 */
export type StorageNodeState = 'Healthy' | 'Suspect' | 'Down' | 'Draining' | 'Drained' | 'Retired';

/**
 * What an operator wants of a volume.
 *
 * - `Active`: It takes new shards.
 * - `Draining`: Its shards are moving to other volumes. It takes no new ones.
 * - `Drained`: It holds no shards and can be retired.
 * - `Retired`: It is no longer used.
 */
export type StorageVolumeState = 'Active' | 'Draining' | 'Drained' | 'Retired';

/**
 * Whether a volume can be used.
 *
 * - `Healthy`: Reads and writes work.
 * - `ReadOnly`: A write failed. The volume still serves reads.
 * - `Failed`: The volume cannot be used.
 */
export type VolumeHealth = 'Healthy' | 'ReadOnly' | 'Failed';

/**
 * Where a storage node keeps its shards.
 *
 * - `Disk`: Files on the node's volumes, flushed before a write is confirmed.
 * - `Memory`: Process memory. Everything is lost when the process ends.
 */
export type StorageBackend = 'Disk' | 'Memory';

/**
 * How a protection policy keeps extents safe.
 *
 * - `Replication`: Whole copies.
 * - `ErasureCoding`: Data shards and parity shards.
 */
export type ProtectionScheme = 'Replication' | 'ErasureCoding';

/**
 * What two shards of an extent never share.
 *
 * - `Zone`: A zone.
 * - `Rack`: A rack.
 * - `Host`: A host.
 */
export type FailureDomainLevel = 'Zone' | 'Rack' | 'Host';

/**
 * Whether the data is safe.
 *
 * - `Healthy`: Every extent has all its shards.
 * - `Degraded`: An extent misses a shard and can still lose one, or a storage node or volume does not work.
 * - `AtRisk`: An extent that should survive a loss no longer can.
 * - `Unavailable`: An extent cannot be read.
 */
export type StorageHealthStatus = 'Healthy' | 'Degraded' | 'AtRisk' | 'Unavailable';

/**
 * What a storage job does.
 *
 * - `Repair`: Rebuilds shards that are missing, damaged, or on a storage node that is down.
 * - `Drain`: Moves every shard off a storage node or volume.
 * - `Reprotect`: Rewrites extents with the protection policy their container has now.
 * - `Rebalance`: Moves shards from full volumes to empty ones.
 * - `OrphanPurge`: Deletes files that no database row names.
 */
export type StorageJobKind = 'Repair' | 'Drain' | 'Reprotect' | 'Rebalance' | 'OrphanPurge';

/**
 * State of a storage job.
 *
 * - `Queued`: It waits for a controller.
 * - `Running`: A controller works on it.
 * - `Completed`: It is done.
 * - `Failed`: It gave up. It can be retried.
 * - `Cancelled`: An operator stopped it.
 */
export type StorageJobState = 'Queued' | 'Running' | 'Completed' | 'Failed' | 'Cancelled';

/**
 * State of a job of any kind.
 *
 * - `Queued`: It waits for a controller (or for its next attempt).
 * - `Running`: A controller holds its lease and works on it.
 * - `Completed`: It is done.
 * - `Failed`: It gave up after its attempts and waits for a retry or a cancel. A failed job is still open.
 * - `Cancelled`: An operator stopped it.
 */
export type JobState = 'Queued' | 'Running' | 'Completed' | 'Failed' | 'Cancelled';

/**
 * Health of a liveness loop.
 *
 * - `Healthy`: It ticked within its expected interval and its last tick did not fail.
 * - `Degraded`: Its last tick failed, or it has not ticked for more than two expected intervals (but less than three).
 * - `Stalled`: It has not ticked for three expected intervals or more.
 * - `Stopped`: It was stopped (its service was disposed).
 */
export type LivenessState = 'Healthy' | 'Degraded' | 'Stalled' | 'Stopped';

/**
 * Why a storage job exists.
 *
 * - `StorageNodeDown`: A storage node or volume is gone.
 * - `DegradedWrite`: A write landed on fewer storage nodes than its policy asks for.
 * - `CorruptShard`: A checksum failed.
 * - `MissingShard`: A storage node does not have a shard that it should have.
 * - `OperatorRequest`: An operator asked for it.
 */
export type StorageJobReason =
  | 'StorageNodeDown'
  | 'DegradedWrite'
  | 'CorruptShard'
  | 'MissingShard'
  | 'OperatorRequest';

/**
 * State of a rebalance plan.
 *
 * - `Planning`: Its moves are being worked out.
 * - `Ready`: Its moves are known, and none has started.
 * - `Running`: Shards are moving.
 * - `Paused`: An operator paused it.
 * - `Completed`: Every move has been tried.
 * - `Cancelled`: An operator stopped it.
 * - `Failed`: It could not be planned, or it gave up.
 */
export type RebalancePlanState = 'Planning' | 'Ready' | 'Running' | 'Paused' | 'Completed' | 'Cancelled' | 'Failed';

/**
 * State of one move of a rebalance plan.
 *
 * - `Pending`: It waits.
 * - `Running`: The shard is being copied.
 * - `Completed`: The shard has moved.
 * - `Failed`: The shard stayed where it was.
 * - `Skipped`: The extent changed or went away before its turn.
 */
export type RebalanceMoveState = 'Pending' | 'Running' | 'Completed' | 'Failed' | 'Skipped';

/**
 * Which cluster key a request was signed with.
 *
 * - `Current`: The current key.
 * - `Previous`: The previous key, during a rotation.
 */
export type ClusterKeyMatch = 'Current' | 'Previous';

// --------------------------------------------------------------------- models

/**
 * Where a storage node is. Shards of one extent go to different domains, so that one failure takes at most one of
 * them.
 */
export interface FailureDomain {
  /** Zone, such as a data center or an availability zone. */
  zone: string;
  /** Rack within the zone. */
  rack: string;
  /** Machine. Null means the host name of the operating system. */
  host: string | null;
}

/** A storage node as the cluster knows it. */
export interface StorageNode {
  /** Identifier, prefix stn_. The storage node keeps it in the labels of its volumes. */
  id: string;
  /** Host name that the storage node reports. */
  hostname: string;
  /** Where controllers reach it. "in-process" when it runs inside a controller. */
  address: string;
  /** Whether it runs inside a controller. */
  isInProcess: boolean;
  /** Where it keeps shards. */
  backend: StorageBackend;
  /** Version of its software. */
  version: string;
  /** Version of the protocol that it speaks. */
  protocolVersion: string;
  /** Where it is. */
  failureDomain: FailureDomain;
  /** State. */
  state: StorageNodeState;
  /** When the shards of a storage node that is down start to be rebuilt. Null while it is not down. */
  repairStartsUtc: Date | null;
  /** When that rebuild started. Null while it has not. */
  repairStartedUtc: Date | null;
  /** Which of its cluster keys the controllers use. */
  clusterKeyMatch: ClusterKeyMatch;
  /** When a controller last had an answer from it. */
  lastSeenUtc: Date | null;
  /** Why it does not answer, or why it is not used. */
  lastError: string | null;
  /** Why, as a code: the error that the storage node gave, or Unavailable. */
  lastErrorCode: string | null;
  /** The job that empties it. */
  drainJobId: string | null;
  /** Volumes that it has. */
  volumeCount: number;
  /** Shards that it holds. */
  shardCount: number;
  /** Size of its volumes. */
  totalBytes: number;
  /** Bytes in use on them. */
  usedBytes: number;
  /** Bytes that shards can still take. */
  freeBytes: number;
  /** Damaged and unreadable shards found on it. */
  errorCount: number;
  /** When the cluster first saw it. */
  createdUtc: Date;
  /** When this record last changed. */
  lastUpdateUtc: Date;
}

/** A volume of a storage node as the cluster knows it. */
export interface StorageVolume {
  /** Identifier, prefix vol_. */
  id: string;
  /** The storage node that has it. */
  storageNodeId: string;
  /** Directory on the storage node. */
  path: string;
  /** What an operator wants of it. */
  state: StorageVolumeState;
  /** Whether it was drained because it had too many errors, and not by an operator. */
  drainedByErrors: boolean;
  /** What the storage node last said about it. */
  health: VolumeHealth;
  /** Why it is not healthy. */
  lastError: string | null;
  /** The job that empties it. */
  drainJobId: string | null;
  /** Shards that it holds. */
  shardCount: number;
  /** Size. */
  totalBytes: number;
  /** Bytes in use. */
  usedBytes: number;
  /** Bytes that shards can still take. */
  freeBytes: number;
  /** Bytes that shards never take. */
  reservedBytes: number;
  /** Share of the size that is in use. */
  fillPercent: number;
  /** Damaged and unreadable shards found on it. */
  errorCount: number;
  /** When all its shards were last read. */
  lastScrubCompletedUtc: Date | null;
  /** Bytes read by the scrub in progress or the last one. */
  scrubBytesVerified: number;
  /** Bytes that the scrub reads in all. */
  scrubBytesTotal: number;
  /** When the cluster first saw it. */
  createdUtc: Date;
  /** When this record last changed. */
  lastUpdateUtc: Date;
}

/** What only a controller has to say about itself. */
export interface ClusterControllerInfo {
  /** When it started. */
  startedUtc: Date;
  /** Time since its last sign of life. */
  heartbeatAgeSeconds: number;
  /** Whether it takes part in repair, drains, and rebalancing. */
  runBackgroundJobs: boolean;
  /** Protocols that it listens on. */
  protocols: string[];
  /** Storage node that it runs itself, or null. */
  inProcessStorageNodeId: string | null;
  /** The settings for storage nodes and repair that it uses, by name. They should be the same on every controller. */
  storageSettings: Record<string, number>;
}

/** A member of the cluster: a controller, which serves clients, or a storage node, which holds their data. */
export interface ClusterMember {
  /** Identifier. */
  id: string;
  /** What it does. */
  role: NodeRole;
  /** Name of its host. */
  hostname: string;
  /** Software version. */
  version: string;
  /** Whether it was heard of lately. A storage node that is being drained is healthy. */
  isHealthy: boolean;
  /** When it was last heard of. */
  lastSeenUtc: Date | null;
  /** When it joined. */
  createdUtc: Date;
  /** With a controller: more about it. */
  controller: ClusterControllerInfo | null;
  /** With a storage node: its record. */
  storageNode: StorageNode | null;
}

/** Storage nodes by state. */
export interface StorageHealthNodes {
  /** All but the retired ones. */
  total: number;
  /** Those that work. */
  healthy: number;
  /** Those that have not answered for a short time. */
  suspect: number;
  /** Those that are down. */
  down: number;
  /** Those that are being emptied, or are empty. */
  draining: number;
}

/** Extents by how safe they are. The classes do not overlap. */
export interface StorageHealthExtents {
  /** All extents, those of the system included. */
  total: number;
  /** Extents with all their shards. */
  fullyProtected: number;
  /** Extents that miss a shard and can still lose one. */
  degraded: number;
  /** Extents that should survive a loss and no longer can. */
  atRisk: number;
  /** Extents that cannot be read now. */
  unavailable: number;
  /** Extents that are kept once, because their policy says so. */
  singleCopy: number;
  /** Extents that were written with another policy, or another version of it, than their container has now. */
  olderLayout: number;
  /** Size of the extents that are not fully protected. */
  degradedBytes: number;
  /** Size of the extents at risk. */
  atRiskBytes: number;
  /** Size of the extents that cannot be read. */
  unavailableBytes: number;
  /** Those of the unavailable extents that no storage node can bring back. */
  lost: number;
  /** Size of the extents that are lost. */
  lostBytes: number;
  /** Shards that wait to be removed from their storage nodes. */
  pendingShardDeletes: number;
  /** Shards found damaged and not repaired yet. */
  corruptShards: number;
}

/** What is being rebuilt. */
export interface StorageHealthRepair {
  /** When the shards of a storage node that is down start to be rebuilt. */
  startsUtc: Date | null;
  /** Why nothing is rebuilt automatically. */
  pausedReason: string | null;
  /**
   * Why extents that miss a shard cannot be repaired now, as a code: PolicyUnsatisfiable, InsufficientStorage,
   * SourceUnavailable, or the last error.
   */
  blockedReason: string | null;
  /**
   * Numbers that belong to PolicyUnsatisfiable: PolicyName, FailureDomainLevel, RequiredDomains, AvailableDomains.
   */
  blockedContext: Record<string, unknown> | null;
  /** Extents being repaired now. */
  activeJobs: number;
  /** Extents that miss a shard. */
  extentsRemaining: number;
  /** Size of those extents. */
  bytesRemaining: number;
  /** Bytes repaired per second, over the last minute. */
  bytesPerSecond: number;
  /** When the repair ends at that rate. */
  estimatedCompletionUtc: Date | null;
}

/** How far the search for damage is. */
export interface StorageHealthScrub {
  /** When the volume that has waited longest was last read in full. */
  oldestCompletedUtc: Date | null;
  /** Bytes read by the scrubs in progress. */
  bytesVerified: number;
  /** Bytes that they read in all. */
  bytesTotal: number;
  /** Damaged and missing shards that are not repaired yet. */
  unresolvedFindings: number;
}

/** Space of the cluster. */
export interface StorageHealthCapacity {
  /** Size of all volumes. */
  rawTotalBytes: number;
  /** Bytes that shards can still take. */
  rawFreeBytes: number;
  /** Data that the volumes hold with the default policy. */
  usableTotalBytes: number;
  /** Data that still fits with the default policy. */
  usableFreeBytes: number;
}

/** Whether the data is safe, and the numbers behind the answer. */
export interface StorageHealth {
  /** The answer. */
  status: StorageHealthStatus;
  /** The answer in words. */
  summary: string;
  /** Mode of the cluster. */
  mode: ServerMode;
  /** When the numbers were counted. */
  computedUtc: Date;
  /** Storage nodes by state. */
  storageNodes: StorageHealthNodes;
  /** Extents by how safe they are. */
  extents: StorageHealthExtents;
  /** What is being rebuilt. */
  repair: StorageHealthRepair;
  /** How far the search for damage is. */
  scrub: StorageHealthScrub;
  /** Files that no database row names. */
  orphanShards: number;
  /** Size of those files. */
  orphanBytes: number;
  /** Space. */
  capacity: StorageHealthCapacity;
}

/** An object, or other stored data, that cannot be read because too few of its shards are available. */
export interface UnreadableObject {
  /** The extent that holds the data. */
  extentId: string;
  /** `Object`, or what PepperX keeps there for itself, such as `BackupExport` or `Part`. */
  kind: string;
  /** Container of the object. Null for anything else. */
  container: string | null;
  /** Key of the object. Null for anything else, and for a binary key, which {@link keyBase64} carries. */
  key: string | null;
  /** The bytes of the key in base64 when it is not valid UTF-8. Otherwise null. */
  keyBase64: string | null;
  /** Version of the object. Null for anything else. */
  versionId: string | null;
  /** Whether it is the current version of the object. */
  isCurrent: boolean;
  /** What the data belongs to when it is not an object. */
  name: string | null;
  /** Size. */
  sizeBytes: number;
  /** Whether it is lost, because too few shards are left on storage that can return. */
  isLost: boolean;
  /** Shards that can be read now. */
  readableShards: number;
  /** Shards that reading it takes. */
  neededShards: number;
  /** When it was written. */
  createdUtc: Date;
}

/** A shard file that no database row names. */
export interface OrphanShard {
  /** The storage node that has it. */
  storageNodeId: string;
  /** The volume that it is on. */
  volumeId: string;
  /** The extent that it says it belongs to. */
  extentId: string;
  /** Index of the shard. */
  shardIndex: number;
  /** Generation of the shard. */
  generation: number;
  /** Size of the file. */
  sizeBytes: number;
  /** When the file was written. */
  lastWriteUtc: Date;
}

/** How the extents of a container are kept safe. */
export interface ProtectionPolicy {
  /** Identifier, prefix pol_. The one that exists from the start is pol_default. */
  id: string;
  /** Name, unique, 1 to 64 characters. */
  name: string;
  /** Copies, or data and parity shards. */
  scheme: ProtectionScheme;
  /** Copies of each extent. Null with erasure coding. */
  copies: number | null;
  /** Data shards of each extent. Null with replication. */
  dataShards: number | null;
  /** Parity shards of each extent. Null with replication. */
  parityShards: number | null;
  /** Shards that must be safe before a write is acknowledged. */
  minWriteShards: number;
  /** What two shards of an extent never share. */
  failureDomainLevel: FailureDomainLevel;
  /** Bytes with a checksum of their own. */
  chunkBytes: number;
  /** With erasure coding, extents smaller than this are kept as copies. Null with replication. */
  smallObjectReplicationBelowBytes: number | null;
  /** Whether containers without a policy of their own use it. */
  isDefault: boolean;
  /** Whether the storage nodes of now can hold all its shards. */
  isSatisfiable: boolean;
  /** Bytes stored for each byte of data. */
  storageOverhead: number;
  /** Containers that name it. */
  containerCount: number;
  /** Extents written with it. */
  extentCount: number;
  /** Bytes of those extents, before copies and parity. */
  extentBytes: number;
  /** Extents that should follow this policy and are still stored another way. Re-protecting brings it to 0. */
  outdatedExtentCount: number;
  /** The job that rewrites existing extents with it. */
  reprotectJobId: string | null;
  /** When it was created. */
  createdUtc: Date;
  /** When it last changed. */
  lastUpdateUtc: Date;
}

/** How the data of a container is protected. */
export interface ContainerProtection {
  /** Policy that new objects follow. */
  policyId: string;
  /** Its name. */
  policyName: string;
  /** Whether that is the default policy, because the container has none of its own. */
  isInherited: boolean;
  /** Whether data may live in RAM alone, where a restart loses it. */
  volatile: boolean;
  /** Job that rewrites existing objects with the policy, while it runs. */
  reprotectJobId: string | null;
  /** Extents in the container, those of older versions and backups included. */
  extentCount: number;
  /** Size of those extents, before copies and parity. */
  extentBytes: number;
  /** Extents stored another way than the policy says. Re-protecting brings it to 0. */
  outdatedExtentCount: number;
}

/** Work that controllers share out among them to keep the data safe. */
export interface StorageJob {
  /** Identifier, prefix job_. */
  id: string;
  /** The job that this one is a part of. */
  parentJobId: string | null;
  /** What it does. */
  kind: StorageJobKind;
  /** Why it exists. */
  reason: StorageJobReason;
  /** State. */
  state: StorageJobState;
  /** Work with a lower number goes first. For a repair, the shards that the extent can still lose. */
  priority: number;
  /** The storage node that it is about. */
  storageNodeId: string | null;
  /** The volume that it is about. */
  volumeId: string | null;
  /** The container that it is about. */
  containerName: string | null;
  /** The policy that it applies. */
  policyId: string | null;
  /** The plan that it executes. */
  rebalancePlanId: string | null;
  /** The extent that it is about. */
  extentId: string | null;
  /** The controller that works on it, or last did. */
  nodeId: string | null;
  /** Extents to handle. */
  totalExtents: number;
  /** Extents done. */
  completedExtents: number;
  /** Extents given up. */
  failedExtents: number;
  /** Bytes to handle. */
  totalBytes: number;
  /** Bytes done. */
  completedBytes: number;
  /** Share that is done, 0 to 100. */
  progress: number;
  /** Times that it was tried. */
  attempts: number;
  /** Why it failed, or why it waits. */
  error: string | null;
  /**
   * Why it failed, as a code: PolicyUnsatisfiable, InsufficientStorage, SourceUnavailable, ExtentCorrupt,
   * InternalError, or the error that a storage node gave.
   */
  errorCode: string | null;
  /** Numbers that belong to the code: PolicyName, FailureDomainLevel, RequiredDomains, AvailableDomains. */
  errorContext: Record<string, unknown> | null;
  /** When it is tried again. */
  nextAttemptUtc: Date | null;
  /** When it was created. */
  createdUtc: Date;
  /** When a controller first took it. */
  startedUtc: Date | null;
  /** When it ended. */
  completedUtc: Date | null;
  /** When it last changed. */
  lastUpdateUtc: Date;
}

/** Moves that bring every volume near the mean fill. */
export interface RebalancePlan {
  /** Identifier, prefix rbp_. */
  id: string;
  /** State. */
  state: RebalancePlanState;
  /** How far from the mean fill a volume may be. */
  tolerancePercent: number;
  /** Fill of the emptiest volume before. */
  fillBeforeMinPercent: number;
  /** Fill of the fullest volume before. */
  fillBeforeMaxPercent: number;
  /** Fill of the emptiest volume after every move. */
  fillAfterMinPercent: number;
  /** Fill of the fullest volume after every move. */
  fillAfterMaxPercent: number;
  /** Moves in all. */
  totalMoves: number;
  /** Moves done. */
  completedMoves: number;
  /** Moves that failed. */
  failedMoves: number;
  /** Bytes to move. */
  totalBytes: number;
  /** Bytes moved. */
  completedBytes: number;
  /** Share that is done, 0 to 100. */
  progress: number;
  /** The job that executes it. */
  jobId: string | null;
  /** Why it failed. */
  error: string | null;
  /** When it was created. */
  createdUtc: Date;
  /** When it started to move shards. */
  startedUtc: Date | null;
  /** When it ended. */
  completedUtc: Date | null;
  /** When it last changed. */
  lastUpdateUtc: Date;
}

/** One shard that a rebalance plan moves. */
export interface RebalanceMove {
  /** Identifier, prefix rbm_. */
  id: string;
  /** The plan. */
  planId: string;
  /** The extent. */
  extentId: string;
  /** Index of the shard. */
  shardIndex: number;
  /** Where it is. */
  sourceVolumeId: string;
  /** Where it goes. */
  destinationVolumeId: string;
  /** Size of the shard. */
  sizeBytes: number;
  /** State. */
  state: RebalanceMoveState;
  /** Why it failed. */
  error: string | null;
  /**
   * Why it failed, as a code: PolicyUnsatisfiable, InsufficientStorage, SourceUnavailable, ExtentCorrupt,
   * InternalError, or the error that a storage node gave.
   */
  errorCode: string | null;
  /** Numbers that belong to the code: PolicyName, FailureDomainLevel, RequiredDomains, AvailableDomains. */
  errorContext: Record<string, unknown> | null;
  /** When it was planned. */
  createdUtc: Date;
  /** When it last changed. */
  lastUpdateUtc: Date;
}

// ------------------------------------------------------------ requests and queries

/** Which files without a database row to delete. */
export interface OrphanPurgeRequest {
  /** Storage node, or null for all of them. */
  storageNodeId?: string | null;
  /**
   * Only files last written longer ago than this. At least the orphan grace period of the node (24 hours by default).
   */
  olderThanHours: number;
  /** Must be true. Otherwise nothing is deleted, and the answer says how many files there are. */
  confirm?: boolean;
}

/**
 * A policy to create, or the fields of a policy to change. A field that is left out gets its default or stays as it
 * is.
 */
export interface ProtectionPolicyRequest {
  /** Name, 1 to 64 characters, unique. Required when creating. */
  name?: string;
  /** Copies or erasure coding. */
  scheme?: ProtectionScheme;
  /** Copies, 1 to 8. Replication only. */
  copies?: number;
  /** Data shards, 2 to 16. Erasure coding only. */
  dataShards?: number;
  /** Parity shards, 1 to 4: how many may be lost. Erasure coding only. */
  parityShards?: number;
  /** Shards that must be safe before a write succeeds. */
  minWriteShards?: number;
  /** What two shards of one extent never share. */
  failureDomainLevel?: FailureDomainLevel;
  /** Length of a chunk, 65536 to 16777216. */
  chunkBytes?: number;
  /** Smaller objects are copied instead of coded; 0 turns that off, at most 1073741824. Erasure coding only. */
  smallObjectReplicationBelowBytes?: number;
  /** Whether containers without a policy of their own follow it. */
  isDefault?: boolean;
  /** Also rewrite the extents that should follow it. Only when updating. */
  reprotect?: boolean;
}

/** How a container should be protected. It replaces what was set before. */
export interface ContainerProtectionRequest {
  /** Policy, or null to follow the default policy. */
  policyId?: string | null;
  /** Accept policies whose copies may all be in RAM, where a restart loses them. */
  volatile?: boolean;
  /** Also rewrite the objects that are there. */
  reprotect?: boolean;
}

/** Which members of the cluster to list. Absent filters match everything. */
export interface ClusterQuery extends EnumerationQuery {
  /** Only members with this role. */
  role?: NodeRole;
}

/** Which storage nodes to list. Retired ones are left out unless asked for. Absent filters match everything. */
export interface StorageNodeQuery extends EnumerationQuery {
  /** State. */
  state?: StorageNodeState;
  /** Zone. */
  zone?: string;
}

/** Which volumes to list. Retired ones are left out unless asked for. Absent filters match everything. */
export interface StorageVolumeQuery extends EnumerationQuery {
  /** Storage node. */
  storageNodeId?: string;
  /** State that operators set. */
  state?: StorageVolumeState;
  /** Health that its storage node measured. */
  health?: VolumeHealth;
  /** Only volumes that are at least this full. */
  minFillPercent?: number;
  /** List the fullest first, instead of by `ordering`. */
  fullestFirst?: boolean;
}

/** Which protection policies to list. Absent filters match everything. */
export interface ProtectionPolicyQuery extends EnumerationQuery {
  /** Scheme. */
  scheme?: ProtectionScheme;
  /** Whether it is the default policy. */
  isDefault?: boolean;
}

/** Which storage jobs to list. Absent filters match everything. */
export interface StorageJobQuery extends EnumerationQuery {
  /** Kind of the work. */
  kind?: StorageJobKind;
  /** State. */
  state?: StorageJobState;
  /** Storage node that the work is about. */
  storageNodeId?: string;
  /** Name of the container that the work is about. */
  container?: string;
  /** List the single extents of this job. When absent, jobs that belong to no other job. */
  parentJobId?: string;
}

/**
 * A unit of background work that outlives the request that started it: a folder rename, a deferred delete, an expiry
 * sweep, or a data protection job of the storage layer (repair, drain, reprotect, rebalance, orphan purge).
 */
export interface Job {
  /** Identifier, prefix job_. */
  id: string;
  /** The kind, one of the registry's: for example `Backup`, `Clone`, `ContainerDelete`, `Rename`, `Repair`. */
  kind: string;
  /** State. */
  state: JobState;
  /** Work with a lower number goes first. */
  priority: number;
  /** The job that this one is a part of. */
  parentJobId: string | null;
  /** The schedule whose run this is (prefix jsc_), if any. */
  scheduleId: string | null;
  /** What the job is for, unique among the open jobs of its kind. */
  purposeKey: string | null;
  /** The tenant the job belongs to, when it is tenant-scoped. */
  tenantId: string | null;
  /** The container the job is about, if any. */
  containerId: string | null;
  /** The name of the container, when it still exists. */
  containerName: string | null;
  /** The object the job is about, if any (for a rename, the moved folder; for a deferred delete, the unlinked object). */
  objectId: number | null;
  /** The node the job is about, if any (for a storage job, the storage node). */
  nodeId: string | null;
  /** The parameters and results of the kind, as the server sent them (PascalCase JSON). */
  payload: Record<string, any> | null;
  /** Where the job resumes, opaque to everyone but the handler of its kind. */
  cursor: string | null;
  /** What the units of progress count (for example `keys`, `objects`, `extents`). */
  unit: string | null;
  /** Units done. */
  unitsDone: number;
  /** Units in all, or 0 when the kind does not know in advance. */
  unitsTotal: number;
  /** Bytes done. */
  bytesDone: number;
  /** Bytes in all, or 0 when the kind does not count bytes or does not know in advance. */
  bytesTotal: number;
  /** Fraction done, 0 to 1, from units (or bytes) done and in all; 0 when the total is not known. */
  progress: number;
  /** The controller that holds the lease of the job. */
  ownerNodeId: string | null;
  /** When the lease of the owner lapses unless it renews it. */
  leaseExpiresUtc: Date | null;
  /** Incremented on every claim of the job. */
  leaseEpoch: number;
  /** Failed attempts since the job was created or last retried. */
  attempts: number;
  /** When the job may run next. */
  nextAttemptUtc: Date;
  /** The last failure. */
  error: string | null;
  /** The code of the last failure. */
  errorCode: string | null;
  /** A cancel was asked for while the job ran; its controller stops it after the batch in hand. */
  cancelRequested: boolean;
  /** Whether an operator may cancel the job now: its kind can be cancelled and it is not Completed or Cancelled. */
  cancellable: boolean;
  /** Created. */
  createdUtc: Date;
  /** First claimed. */
  startedUtc: Date | null;
  /** Last changed. */
  lastUpdateUtc: Date;
  /** Completed or cancelled. */
  completedUtc: Date | null;
}

/** Which jobs to list. Absent filters match everything. Without `parentJobId`, only jobs that are not a part of another. */
export interface JobQuery extends EnumerationQuery {
  /** Only jobs of this kind. */
  kind?: string;
  /** Only jobs in this state. */
  state?: JobState;
  /** Only jobs about this container (its name). */
  container?: string;
  /** Only jobs of this tenant. */
  tenantId?: string;
  /** Only the parts of this job. */
  parentJobId?: string;
  /** Only the runs of this schedule (prefix jsc_). */
  scheduleId?: string;
}

/** The open jobs of one kind across the cluster, and the rate of the controller that answered. */
export interface JobKindSummary {
  /** Kind. */
  kind: string;
  /** Jobs waiting for a controller. */
  queued: number;
  /** Jobs a controller works on. */
  running: number;
  /** Jobs that gave up and wait for a retry. */
  failed: number;
  /** Age of the oldest open job (queued, running, or failed), in seconds; 0 when there is none. */
  lagSeconds: number;
  /** Units of progress per second the controller's workers made recently (a moving average). */
  unitsPerSecond: number;
}

/** The open jobs of the cluster at a glance, by kind. */
export interface JobSummary {
  /** Open jobs of every kind: queued, running, and failed. */
  pending: number;
  /** Jobs of every kind that gave up and wait for a retry. */
  failed: number;
  /** Age of the oldest open job of any kind, in seconds. */
  lagSeconds: number;
  /** Each kind with open jobs or a registered handler, in kind order. */
  kinds: JobKindSummary[];
  /** When the summary was read. */
  timestampUtc: Date;
}

/** One entry of the job kind registry. */
export interface JobKindInfo {
  /** Kind. */
  kind: string;
  /** What jobs of the kind do. */
  description: string;
  /** What the units of progress of the kind count. */
  unit: string;
  /** Whether an operator may cancel a job of the kind. */
  cancellable: boolean;
  /** Whether a failed job of the kind may be retried. */
  retryable: boolean;
  /** How many jobs of the kind the controller that answered runs at once (0: none there). */
  concurrency: number;
  /** Whether the kind is a data protection job of the storage layer, which also has routes under /v1.0/admin/storage/jobs. */
  storage: boolean;
}

/** Recurring work: a schedule enqueues an ordinary job of its kind every interval, or at each time its cron gives. */
export interface JobSchedule {
  /** Identifier, prefix jsc_. */
  id: string;
  /** Name, unique (for example `expiry-sweep`). */
  name: string;
  /** The kind of job each run is. */
  kind: string;
  /** What the schedule does. */
  description: string;
  /** Whether it fires. */
  enabled: boolean;
  /** Seconds between runs; null when a cron expression sets the times. */
  intervalSeconds: number | null;
  /** A five-field cron expression in UTC, or null when an interval sets the times. */
  cron: string | null;
  /** Whether an operator changed it from the defaults its settings give. */
  overridden: boolean;
  /** The payload each run gets, as the server sent it (PascalCase JSON). */
  payload: Record<string, any> | null;
  /** When it fires next. */
  nextRunUtc: Date;
  /** When it last fired. */
  lastRunUtc: Date | null;
  /** The job its last firing enqueued. */
  lastJobId: string | null;
  /** How its last finished run ended (Completed, Failed, or Cancelled), or null when none has finished. */
  lastResult: JobState | null;
  /** The error of its last run that failed. */
  lastError: string | null;
  /** When its last run finished. */
  lastCompletedUtc: Date | null;
  /** Times it fired. */
  runs: number;
  /** Runs that failed. */
  failures: number;
  /** Times it was due while its last run was still open (the run is not enqueued twice). */
  skipped: number;
  /** Created. */
  createdUtc: Date;
  /** Last changed. */
  lastUpdateUtc: Date;
}

/**
 * A change to a job schedule. Absent fields keep their values. Give at least one field; `intervalSeconds` and `cron`
 * not both; `reset` alone.
 */
export interface JobScheduleUpdateRequest {
  /** Whether it fires. */
  enabled?: boolean;
  /** Seconds between runs, 1 to 2592000 (30 days). Clears a cron expression. */
  intervalSeconds?: number;
  /** A five-field cron expression in UTC. Clears an interval. */
  cron?: string;
  /** Return the schedule to the defaults its settings give (the other fields must be absent). */
  reset?: boolean;
}

/** A hosted loop of the controller that answered that is not a job (for example `jobs.scheduler`), as it last ticked. */
export interface LivenessLoop {
  /** Name, unique on the controller. */
  name: string;
  /** What the loop does. */
  description: string;
  /** Health. */
  state: LivenessState;
  /** Milliseconds between ticks the loop expects; 0 for a loop that waits for events. */
  expectedIntervalMs: number;
  /** When it registered. */
  registeredUtc: Date;
  /** When it last ticked, or null. */
  lastTickUtc: Date | null;
  /** Seconds since its last tick (or since it registered, when it never ticked). */
  secondsSinceTick: number;
  /** Ticks since it registered. */
  ticks: number;
  /** Ticks that failed. */
  failures: number;
  /** The message of the last failure, cleared by a tick that succeeds. */
  lastError: string | null;
}

/** Which rebalance plans to list. Absent filters match everything. */
export interface RebalancePlanQuery extends EnumerationQuery {
  /** State. */
  state?: RebalancePlanState;
}

/** Which moves of a rebalance plan to list. Absent filters match everything. */
export interface RebalanceMoveQuery extends EnumerationQuery {
  /** State. */
  state?: RebalanceMoveState;
}

/** Which unreadable objects to list. Absent filters match everything. */
export interface UnreadableObjectQuery extends EnumerationQuery {
  /** Name of the container. */
  container?: string;
  /** True for what is lost, false for what can be read again when storage returns. */
  isLost?: boolean;
}

/** Which files without a row to list. Absent filters match everything. */
export interface OrphanShardQuery extends EnumerationQuery {
  /** Storage node that has the file. */
  storageNodeId?: string;
  /** Volume that has the file. */
  volumeId?: string;
  /** Extent that the file says it belongs to. */
  extentId?: string;
}

/** Options of {@link PepperXStorageClient.waitForStorageJob}. */
export interface WaitForStorageJobOptions {
  /** How long to wait, in milliseconds. Absent: as long as it takes. */
  timeoutMs?: number;
  /** Time between two reads, in milliseconds. Default 2000. */
  pollIntervalMs?: number;
  /** Called with the job after every read. */
  onProgress?: (job: StorageJob) => void;
}

/** Options of {@link PepperXStorageClient.retireStorageNode} and {@link PepperXStorageClient.retireStorageVolume}. */
export interface RetireOptions {
  /** Give up the data that only the storage node or volume holds. Default false. */
  confirmDataLoss?: boolean;
}

/** One storage administration request, in the terms of both transports. */
export interface StorageRequest {
  /** HTTP method. */
  method: 'GET' | 'POST' | 'PUT' | 'DELETE';
  /** REST path, with its query. */
  path: string;
  /** WebSocket operation. */
  operation: string;
  /** WebSocket key: the identifier that the request is about. */
  key?: string;
  /** WebSocket container. */
  container?: string;
  /** JSON body of both transports. */
  body?: Record<string, unknown>;
  /** Fields that REST takes in the query and WebSockets in the body. */
  websocketBody?: Record<string, unknown>;
}

// -------------------------------------------------------------------- mappers

/** Map a {@link FailureDomain}. */
export function toFailureDomain(data: Record<string, any>): FailureDomain {
  return {
    zone: data.Zone ?? '',
    rack: data.Rack ?? '',
    host: data.Host ?? null,
  };
}

/** Map a {@link StorageNode}. */
export function toStorageNode(data: Record<string, any>): StorageNode {
  return {
    id: data.Id ?? '',
    hostname: data.Hostname ?? '',
    address: data.Address ?? '',
    isInProcess: data.IsInProcess ?? false,
    backend: (data.Backend ?? 'Disk') as StorageBackend,
    version: data.Version ?? '',
    protocolVersion: data.ProtocolVersion ?? '',
    failureDomain: toFailureDomain(data.FailureDomain ?? {}),
    state: (data.State ?? 'Healthy') as StorageNodeState,
    repairStartsUtc: toOptionalDate(data.RepairStartsUtc),
    repairStartedUtc: toOptionalDate(data.RepairStartedUtc),
    clusterKeyMatch: (data.ClusterKeyMatch ?? 'Current') as ClusterKeyMatch,
    lastSeenUtc: toOptionalDate(data.LastSeenUtc),
    lastError: data.LastError ?? null,
    lastErrorCode: data.LastErrorCode ?? null,
    drainJobId: data.DrainJobId ?? null,
    volumeCount: data.VolumeCount ?? 0,
    shardCount: data.ShardCount ?? 0,
    totalBytes: data.TotalBytes ?? 0,
    usedBytes: data.UsedBytes ?? 0,
    freeBytes: data.FreeBytes ?? 0,
    errorCount: data.ErrorCount ?? 0,
    createdUtc: toDate(data.CreatedUtc),
    lastUpdateUtc: toDate(data.LastUpdateUtc),
  };
}

/** Map a {@link StorageVolume}. */
export function toStorageVolume(data: Record<string, any>): StorageVolume {
  return {
    id: data.Id ?? '',
    storageNodeId: data.StorageNodeId ?? '',
    path: data.Path ?? '',
    state: (data.State ?? 'Active') as StorageVolumeState,
    drainedByErrors: data.DrainedByErrors ?? false,
    health: (data.Health ?? 'Healthy') as VolumeHealth,
    lastError: data.LastError ?? null,
    drainJobId: data.DrainJobId ?? null,
    shardCount: data.ShardCount ?? 0,
    totalBytes: data.TotalBytes ?? 0,
    usedBytes: data.UsedBytes ?? 0,
    freeBytes: data.FreeBytes ?? 0,
    reservedBytes: data.ReservedBytes ?? 0,
    fillPercent: data.FillPercent ?? 0,
    errorCount: data.ErrorCount ?? 0,
    lastScrubCompletedUtc: toOptionalDate(data.LastScrubCompletedUtc),
    scrubBytesVerified: data.ScrubBytesVerified ?? 0,
    scrubBytesTotal: data.ScrubBytesTotal ?? 0,
    createdUtc: toDate(data.CreatedUtc),
    lastUpdateUtc: toDate(data.LastUpdateUtc),
  };
}

/** Map a {@link ClusterControllerInfo}. */
export function toClusterControllerInfo(data: Record<string, any>): ClusterControllerInfo {
  return {
    startedUtc: toDate(data.StartedUtc),
    heartbeatAgeSeconds: data.HeartbeatAgeSeconds ?? 0,
    runBackgroundJobs: data.RunBackgroundJobs ?? false,
    protocols: data.Protocols ?? [],
    inProcessStorageNodeId: data.InProcessStorageNodeId ?? null,
    storageSettings: data.StorageSettings ?? {},
  };
}

/** Map a {@link ClusterMember}. */
export function toClusterMember(data: Record<string, any>): ClusterMember {
  return {
    id: data.Id ?? '',
    role: (data.Role ?? 'Controller') as NodeRole,
    hostname: data.Hostname ?? '',
    version: data.Version ?? '',
    isHealthy: data.IsHealthy ?? true,
    lastSeenUtc: toOptionalDate(data.LastSeenUtc),
    createdUtc: toDate(data.CreatedUtc),
    controller: data.Controller ? toClusterControllerInfo(data.Controller) : null,
    storageNode: data.StorageNode ? toStorageNode(data.StorageNode) : null,
  };
}

/** Map a {@link StorageHealthNodes}. */
export function toStorageHealthNodes(data: Record<string, any>): StorageHealthNodes {
  return {
    total: data.Total ?? 0,
    healthy: data.Healthy ?? 0,
    suspect: data.Suspect ?? 0,
    down: data.Down ?? 0,
    draining: data.Draining ?? 0,
  };
}

/** Map a {@link StorageHealthExtents}. */
export function toStorageHealthExtents(data: Record<string, any>): StorageHealthExtents {
  return {
    total: data.Total ?? 0,
    fullyProtected: data.FullyProtected ?? 0,
    degraded: data.Degraded ?? 0,
    atRisk: data.AtRisk ?? 0,
    unavailable: data.Unavailable ?? 0,
    singleCopy: data.SingleCopy ?? 0,
    olderLayout: data.OlderLayout ?? 0,
    degradedBytes: data.DegradedBytes ?? 0,
    atRiskBytes: data.AtRiskBytes ?? 0,
    unavailableBytes: data.UnavailableBytes ?? 0,
    lost: data.Lost ?? 0,
    lostBytes: data.LostBytes ?? 0,
    pendingShardDeletes: data.PendingShardDeletes ?? 0,
    corruptShards: data.CorruptShards ?? 0,
  };
}

/** Map a {@link StorageHealthRepair}. */
export function toStorageHealthRepair(data: Record<string, any>): StorageHealthRepair {
  return {
    startsUtc: toOptionalDate(data.StartsUtc),
    pausedReason: data.PausedReason ?? null,
    blockedReason: data.BlockedReason ?? null,
    blockedContext: data.BlockedContext ?? null,
    activeJobs: data.ActiveJobs ?? 0,
    extentsRemaining: data.ExtentsRemaining ?? 0,
    bytesRemaining: data.BytesRemaining ?? 0,
    bytesPerSecond: data.BytesPerSecond ?? 0,
    estimatedCompletionUtc: toOptionalDate(data.EstimatedCompletionUtc),
  };
}

/** Map a {@link StorageHealthScrub}. */
export function toStorageHealthScrub(data: Record<string, any>): StorageHealthScrub {
  return {
    oldestCompletedUtc: toOptionalDate(data.OldestCompletedUtc),
    bytesVerified: data.BytesVerified ?? 0,
    bytesTotal: data.BytesTotal ?? 0,
    unresolvedFindings: data.UnresolvedFindings ?? 0,
  };
}

/** Map a {@link StorageHealthCapacity}. */
export function toStorageHealthCapacity(data: Record<string, any>): StorageHealthCapacity {
  return {
    rawTotalBytes: data.RawTotalBytes ?? 0,
    rawFreeBytes: data.RawFreeBytes ?? 0,
    usableTotalBytes: data.UsableTotalBytes ?? 0,
    usableFreeBytes: data.UsableFreeBytes ?? 0,
  };
}

/** Map a {@link StorageHealth}. */
export function toStorageHealth(data: Record<string, any>): StorageHealth {
  return {
    status: (data.Status ?? 'Healthy') as StorageHealthStatus,
    summary: data.Summary ?? '',
    mode: (data.Mode ?? 'Durable') as ServerMode,
    computedUtc: toDate(data.ComputedUtc),
    storageNodes: toStorageHealthNodes(data.StorageNodes ?? {}),
    extents: toStorageHealthExtents(data.Extents ?? {}),
    repair: toStorageHealthRepair(data.Repair ?? {}),
    scrub: toStorageHealthScrub(data.Scrub ?? {}),
    orphanShards: data.OrphanShards ?? 0,
    orphanBytes: data.OrphanBytes ?? 0,
    capacity: toStorageHealthCapacity(data.Capacity ?? {}),
  };
}

/** Map a {@link UnreadableObject}. */
export function toUnreadableObject(data: Record<string, any>): UnreadableObject {
  return {
    extentId: data.ExtentId ?? '',
    kind: data.Kind ?? 'Object',
    container: data.Container ?? null,
    key: data.Key ?? null,
    keyBase64: data.KeyBase64 ?? null,
    versionId: data.VersionId ?? null,
    isCurrent: data.IsCurrent ?? true,
    name: data.Name ?? null,
    sizeBytes: data.SizeBytes ?? 0,
    isLost: data.IsLost ?? false,
    readableShards: data.ReadableShards ?? 0,
    neededShards: data.NeededShards ?? 1,
    createdUtc: toDate(data.CreatedUtc),
  };
}

/** Map a {@link OrphanShard}. */
export function toOrphanShard(data: Record<string, any>): OrphanShard {
  return {
    storageNodeId: data.StorageNodeId ?? '',
    volumeId: data.VolumeId ?? '',
    extentId: data.ExtentId ?? '',
    shardIndex: data.ShardIndex ?? 0,
    generation: data.Generation ?? 0,
    sizeBytes: data.SizeBytes ?? 0,
    lastWriteUtc: toDate(data.LastWriteUtc),
  };
}

/** Map a {@link ProtectionPolicy}. */
export function toProtectionPolicy(data: Record<string, any>): ProtectionPolicy {
  return {
    id: data.Id ?? '',
    name: data.Name ?? '',
    scheme: (data.Scheme ?? 'Replication') as ProtectionScheme,
    copies: data.Copies ?? null,
    dataShards: data.DataShards ?? null,
    parityShards: data.ParityShards ?? null,
    minWriteShards: data.MinWriteShards ?? 0,
    failureDomainLevel: (data.FailureDomainLevel ?? 'Host') as FailureDomainLevel,
    chunkBytes: data.ChunkBytes ?? 0,
    smallObjectReplicationBelowBytes: data.SmallObjectReplicationBelowBytes ?? null,
    isDefault: data.IsDefault ?? false,
    isSatisfiable: data.IsSatisfiable ?? true,
    storageOverhead: data.StorageOverhead ?? 0,
    containerCount: data.ContainerCount ?? 0,
    extentCount: data.ExtentCount ?? 0,
    extentBytes: data.ExtentBytes ?? 0,
    outdatedExtentCount: data.OutdatedExtentCount ?? 0,
    reprotectJobId: data.ReprotectJobId ?? null,
    createdUtc: toDate(data.CreatedUtc),
    lastUpdateUtc: toDate(data.LastUpdateUtc),
  };
}

/** Map a {@link ContainerProtection}. */
export function toContainerProtection(data: Record<string, any>): ContainerProtection {
  return {
    policyId: data.PolicyId ?? '',
    policyName: data.PolicyName ?? '',
    isInherited: data.IsInherited ?? true,
    volatile: data.Volatile ?? false,
    reprotectJobId: data.ReprotectJobId ?? null,
    extentCount: data.ExtentCount ?? 0,
    extentBytes: data.ExtentBytes ?? 0,
    outdatedExtentCount: data.OutdatedExtentCount ?? 0,
  };
}

/** Map a {@link StorageJob}. */
export function toStorageJob(data: Record<string, any>): StorageJob {
  return {
    id: data.Id ?? '',
    parentJobId: data.ParentJobId ?? null,
    kind: (data.Kind ?? 'Repair') as StorageJobKind,
    reason: (data.Reason ?? 'OperatorRequest') as StorageJobReason,
    state: (data.State ?? 'Queued') as StorageJobState,
    priority: data.Priority ?? 0,
    storageNodeId: data.StorageNodeId ?? null,
    volumeId: data.VolumeId ?? null,
    containerName: data.ContainerName ?? null,
    policyId: data.PolicyId ?? null,
    rebalancePlanId: data.RebalancePlanId ?? null,
    extentId: data.ExtentId ?? null,
    nodeId: data.NodeId ?? null,
    totalExtents: data.TotalExtents ?? 0,
    completedExtents: data.CompletedExtents ?? 0,
    failedExtents: data.FailedExtents ?? 0,
    totalBytes: data.TotalBytes ?? 0,
    completedBytes: data.CompletedBytes ?? 0,
    progress: data.Progress ?? 0,
    attempts: data.Attempts ?? 0,
    error: data.Error ?? null,
    errorCode: data.ErrorCode ?? null,
    errorContext: data.ErrorContext ?? null,
    nextAttemptUtc: toOptionalDate(data.NextAttemptUtc),
    createdUtc: toDate(data.CreatedUtc),
    startedUtc: toOptionalDate(data.StartedUtc),
    completedUtc: toOptionalDate(data.CompletedUtc),
    lastUpdateUtc: toDate(data.LastUpdateUtc),
  };
}

/** Map a {@link Job}. */
export function toJob(data: Record<string, any>): Job {
  return {
    id: data.Id ?? '',
    kind: data.Kind ?? '',
    state: (data.State ?? 'Queued') as JobState,
    priority: data.Priority ?? 0,
    parentJobId: data.ParentJobId ?? null,
    scheduleId: data.ScheduleId ?? null,
    purposeKey: data.PurposeKey ?? null,
    tenantId: data.TenantId ?? null,
    containerId: data.ContainerId ?? null,
    containerName: data.ContainerName ?? null,
    objectId: data.ObjectId ?? null,
    nodeId: data.NodeId ?? null,
    payload: data.Payload ?? null,
    cursor: data.Cursor ?? null,
    unit: data.Unit ?? null,
    unitsDone: data.UnitsDone ?? 0,
    unitsTotal: data.UnitsTotal ?? 0,
    bytesDone: data.BytesDone ?? 0,
    bytesTotal: data.BytesTotal ?? 0,
    progress: data.Progress ?? 0,
    ownerNodeId: data.OwnerNodeId ?? null,
    leaseExpiresUtc: toOptionalDate(data.LeaseExpiresUtc),
    leaseEpoch: data.LeaseEpoch ?? 0,
    attempts: data.Attempts ?? 0,
    nextAttemptUtc: toDate(data.NextAttemptUtc),
    error: data.Error ?? null,
    errorCode: data.ErrorCode ?? null,
    cancelRequested: data.CancelRequested ?? false,
    cancellable: data.Cancellable ?? false,
    createdUtc: toDate(data.CreatedUtc),
    startedUtc: toOptionalDate(data.StartedUtc),
    lastUpdateUtc: toDate(data.LastUpdateUtc),
    completedUtc: toOptionalDate(data.CompletedUtc),
  };
}

/** Map a {@link JobKindSummary}. */
export function toJobKindSummary(data: Record<string, any>): JobKindSummary {
  return {
    kind: data.Kind ?? '',
    queued: data.Queued ?? 0,
    running: data.Running ?? 0,
    failed: data.Failed ?? 0,
    lagSeconds: data.LagSeconds ?? 0,
    unitsPerSecond: data.UnitsPerSecond ?? 0,
  };
}

/** Map a {@link JobSummary}. */
export function toJobSummary(data: Record<string, any>): JobSummary {
  return {
    pending: data.Pending ?? 0,
    failed: data.Failed ?? 0,
    lagSeconds: data.LagSeconds ?? 0,
    kinds: ((data.Kinds ?? []) as Record<string, any>[]).map(toJobKindSummary),
    timestampUtc: toDate(data.TimestampUtc),
  };
}

/** Map a {@link JobKindInfo}. */
export function toJobKindInfo(data: Record<string, any>): JobKindInfo {
  return {
    kind: data.Kind ?? '',
    description: data.Description ?? '',
    unit: data.Unit ?? '',
    cancellable: data.Cancellable ?? false,
    retryable: data.Retryable ?? true,
    concurrency: data.Concurrency ?? 0,
    storage: data.Storage ?? false,
  };
}

/** Map a {@link JobSchedule}. */
export function toJobSchedule(data: Record<string, any>): JobSchedule {
  return {
    id: data.Id ?? '',
    name: data.Name ?? '',
    kind: data.Kind ?? '',
    description: data.Description ?? '',
    enabled: data.Enabled ?? true,
    intervalSeconds: data.IntervalSeconds ?? null,
    cron: data.Cron ?? null,
    overridden: data.Overridden ?? false,
    payload: data.Payload ?? null,
    nextRunUtc: toDate(data.NextRunUtc),
    lastRunUtc: toOptionalDate(data.LastRunUtc),
    lastJobId: data.LastJobId ?? null,
    lastResult: (data.LastResult ?? null) as JobState | null,
    lastError: data.LastError ?? null,
    lastCompletedUtc: toOptionalDate(data.LastCompletedUtc),
    runs: data.Runs ?? 0,
    failures: data.Failures ?? 0,
    skipped: data.Skipped ?? 0,
    createdUtc: toDate(data.CreatedUtc),
    lastUpdateUtc: toDate(data.LastUpdateUtc),
  };
}

/** Map a {@link LivenessLoop}. */
export function toLivenessLoop(data: Record<string, any>): LivenessLoop {
  return {
    name: data.Name ?? '',
    description: data.Description ?? '',
    state: (data.State ?? 'Healthy') as LivenessState,
    expectedIntervalMs: data.ExpectedIntervalMs ?? 0,
    registeredUtc: toDate(data.RegisteredUtc),
    lastTickUtc: toOptionalDate(data.LastTickUtc),
    secondsSinceTick: data.SecondsSinceTick ?? 0,
    ticks: data.Ticks ?? 0,
    failures: data.Failures ?? 0,
    lastError: data.LastError ?? null,
  };
}

/** Map a {@link RebalancePlan}. */
export function toRebalancePlan(data: Record<string, any>): RebalancePlan {
  return {
    id: data.Id ?? '',
    state: (data.State ?? 'Planning') as RebalancePlanState,
    tolerancePercent: data.TolerancePercent ?? 0,
    fillBeforeMinPercent: data.FillBeforeMinPercent ?? 0,
    fillBeforeMaxPercent: data.FillBeforeMaxPercent ?? 0,
    fillAfterMinPercent: data.FillAfterMinPercent ?? 0,
    fillAfterMaxPercent: data.FillAfterMaxPercent ?? 0,
    totalMoves: data.TotalMoves ?? 0,
    completedMoves: data.CompletedMoves ?? 0,
    failedMoves: data.FailedMoves ?? 0,
    totalBytes: data.TotalBytes ?? 0,
    completedBytes: data.CompletedBytes ?? 0,
    progress: data.Progress ?? 0,
    jobId: data.JobId ?? null,
    error: data.Error ?? null,
    createdUtc: toDate(data.CreatedUtc),
    startedUtc: toOptionalDate(data.StartedUtc),
    completedUtc: toOptionalDate(data.CompletedUtc),
    lastUpdateUtc: toDate(data.LastUpdateUtc),
  };
}

/** Map a {@link RebalanceMove}. */
export function toRebalanceMove(data: Record<string, any>): RebalanceMove {
  return {
    id: data.Id ?? '',
    planId: data.PlanId ?? '',
    extentId: data.ExtentId ?? '',
    shardIndex: data.ShardIndex ?? 0,
    sourceVolumeId: data.SourceVolumeId ?? '',
    destinationVolumeId: data.DestinationVolumeId ?? '',
    sizeBytes: data.SizeBytes ?? 0,
    state: (data.State ?? 'Pending') as RebalanceMoveState,
    error: data.Error ?? null,
    errorCode: data.ErrorCode ?? null,
    errorContext: data.ErrorContext ?? null,
    createdUtc: toDate(data.CreatedUtc),
    lastUpdateUtc: toDate(data.LastUpdateUtc),
  };
}

/** Wire form of {@link OrphanPurgeRequest}. */
export function orphanPurgeRequestToWire(request: OrphanPurgeRequest): Record<string, unknown> {
  return compact({
    StorageNodeId: request.storageNodeId,
    OlderThanHours: request.olderThanHours,
    Confirm: request.confirm ?? false,
  });
}

/** Wire form of {@link ProtectionPolicyRequest}. */
export function protectionPolicyRequestToWire(request: ProtectionPolicyRequest): Record<string, unknown> {
  return compact({
    Name: request.name,
    Scheme: request.scheme,
    Copies: request.copies,
    DataShards: request.dataShards,
    ParityShards: request.parityShards,
    MinWriteShards: request.minWriteShards,
    FailureDomainLevel: request.failureDomainLevel,
    ChunkBytes: request.chunkBytes,
    SmallObjectReplicationBelowBytes: request.smallObjectReplicationBelowBytes,
    IsDefault: request.isDefault,
    Reprotect: request.reprotect,
  });
}

/** Wire form of {@link ContainerProtectionRequest}. */
export function containerProtectionRequestToWire(request: ContainerProtectionRequest): Record<string, unknown> {
  return {
    PolicyId: request.policyId ?? null,
    Volatile: request.volatile ?? false,
    Reprotect: request.reprotect ?? false,
  };
}

/** Wire form of {@link JobQuery}: the body of `POST /v1.0/admin/jobs/enumerate` and of `JobList`. */
export function jobQueryToWire(query: JobQuery = {}): Record<string, unknown> {
  return {
    ...toWireQuery(query),
    ...compact({
      Kind: query.kind,
      State: query.state,
      Container: query.container,
      TenantId: query.tenantId,
      ParentJobId: query.parentJobId,
      ScheduleId: query.scheduleId,
    }),
  };
}

/** Query string of `GET /v1.0/admin/jobs` (with its leading `?`, or empty): the filters, the page, and the order. */
export function jobQueryToQueryString(query: JobQuery = {}): string {
  const parameters: Array<[string, unknown]> = [
    ['kind', query.kind],
    ['state', query.state],
    ['container', query.container],
    ['tenantId', query.tenantId],
    ['parentJobId', query.parentJobId],
    ['scheduleId', query.scheduleId],
    ['maxResults', query.maxResults],
    ['skip', query.skip ? query.skip : undefined],
    ['continuationToken', query.continuationToken],
    ['ordering', query.ordering],
    ['createdAfterUtc', query.createdAfterUtc?.toISOString()],
    ['createdBeforeUtc', query.createdBeforeUtc?.toISOString()],
  ];
  const text = parameters
    .filter(([, value]) => value != null)
    .map(([name, value]) => `${name}=${encodeURIComponent(String(value))}`)
    .join('&');
  return text ? `?${text}` : '';
}

/** Wire form of {@link JobScheduleUpdateRequest}. */
export function jobScheduleUpdateRequestToWire(request: JobScheduleUpdateRequest): Record<string, unknown> {
  return compact({
    Enabled: request.enabled,
    IntervalSeconds: request.intervalSeconds,
    Cron: request.cron,
    Reset: request.reset ?? false,
  });
}

/** A body without the fields that have no value. */
function compact(body: Record<string, unknown>): Record<string, unknown> {
  return Object.fromEntries(Object.entries(body).filter(([, value]) => value != null));
}

type AnyStorageQuery =
  | ClusterQuery
  | StorageNodeQuery
  | StorageVolumeQuery
  | ProtectionPolicyQuery
  | StorageJobQuery
  | RebalancePlanQuery
  | RebalanceMoveQuery
  | UnreadableObjectQuery
  | OrphanShardQuery;

/** The filters of the storage queries, by wire name. */
const QUERY_FIELDS: Readonly<Record<string, string>> = {
  Role: 'role',
  State: 'state',
  Zone: 'zone',
  StorageNodeId: 'storageNodeId',
  Health: 'health',
  MinFillPercent: 'minFillPercent',
  FullestFirst: 'fullestFirst',
  Scheme: 'scheme',
  IsDefault: 'isDefault',
  Kind: 'kind',
  Container: 'container',
  ParentJobId: 'parentJobId',
  VolumeId: 'volumeId',
  ExtentId: 'extentId',
  IsLost: 'isLost',
};

/** Wire form of any of the storage queries. */
export function storageQueryToWire(query: AnyStorageQuery = {}): Record<string, unknown> {
  const values = query as Record<string, unknown>;
  const filters = Object.entries(QUERY_FIELDS).map(([wire, name]) => [wire, values[name]]);
  return { ...toWireQuery(query), ...compact(Object.fromEntries(filters)) };
}

function segment(id: string): string {
  if (!id) throw new TypeError('An identifier is required.');
  return encodeURIComponent(id);
}

const delay = (ms: number): Promise<void> => new Promise((resolve) => setTimeout(resolve, ms));

/** Read every page of a listing. The query is not modified. */
async function* everyPage<Q extends EnumerationQuery, T>(
  enumerate: (query: Q) => Promise<EnumerationResult<T>>,
  query: Q,
): AsyncGenerator<T> {
  let page: Q = { ...query };
  for (;;) {
    const result = await enumerate(page);
    yield* result.objects;
    if (result.endOfResults || result.objects.length === 0) return;
    // Lists in another order than by creation give no token.
    page = result.continuationToken
      ? { ...page, skip: 0, continuationToken: result.continuationToken }
      : { ...page, skip: (page.skip ?? 0) + result.objects.length, continuationToken: null };
  }
}

// --------------------------------------------------------------------- client

/**
 * Storage administration for {@link PepperXClient} and {@link PepperXWebsocketClient}. In Memory mode everything can be
 * read, and every change is refused with {@link NotSupportedInModeError}.
 */
export abstract class PepperXStorageClient extends PepperXFileClient {
  /** Send one request and resolve its result. With `nullWhenMissing`, a 404 resolves null. */
  protected abstract sendStorage(
    request: StorageRequest,
    nullWhenMissing?: boolean,
  ): Promise<Record<string, any> | null>;

  /**
   * List controllers and storage nodes together, with version, liveness, and for storage nodes state and capacity
   * (`POST /v1.0/admin/cluster/enumerate`).
   */
  async enumerateCluster(query: ClusterQuery = {}): Promise<EnumerationResult<ClusterMember>> {
    return toPage((await this.sendStorage({
      method: 'POST',
      path: '/v1.0/admin/cluster/enumerate',
      operation: 'AdminCluster',
      body: storageQueryToWire(query),
    }))!, toClusterMember);
  }

  /**
   * Read whether stored data is safe (`GET /v1.0/admin/storage/health`): status and summary, then the numbers behind
   * them. A controller computes it at most once per health interval.
   */
  async storageHealth(): Promise<StorageHealth> {
    return toStorageHealth((await this.sendStorage({
      method: 'GET',
      path: '/v1.0/admin/storage/health',
      operation: 'StorageHealth',
    }))!);
  }

  /**
   * List the objects that cannot be read because too few of their shards are available
   * (`POST /v1.0/admin/storage/unreadable/enumerate`). Those with `isLost` do not come back by themselves: restore them
   * from a copy, or delete them.
   */
  async enumerateUnreadableObjects(query: UnreadableObjectQuery = {}): Promise<EnumerationResult<UnreadableObject>> {
    return toPage((await this.sendStorage({
      method: 'POST',
      path: '/v1.0/admin/storage/unreadable/enumerate',
      operation: 'UnreadableObjectList',
      body: storageQueryToWire(query),
    }))!, toUnreadableObject);
  }

  /** Every unreadable object that matches the query, across pages. The query is not modified. */
  allUnreadableObjects(query: UnreadableObjectQuery = {}): AsyncGenerator<UnreadableObject> {
    return everyPage((page: UnreadableObjectQuery) => this.enumerateUnreadableObjects(page), query);
  }

  /**
   * List files on storage nodes that no database row names (`POST /v1.0/admin/storage/orphans/enumerate`). Nothing
   * deletes them by itself: after the database was restored from a backup they may be data.
   */
  async enumerateOrphanShards(query: OrphanShardQuery = {}): Promise<EnumerationResult<OrphanShard>> {
    return toPage((await this.sendStorage({
      method: 'POST',
      path: '/v1.0/admin/storage/orphans/enumerate',
      operation: 'OrphanShardList',
      body: storageQueryToWire(query),
    }))!, toOrphanShard);
  }

  /** Every file without a database row that matches the query, across pages. The query is not modified. */
  allOrphanShards(query: OrphanShardQuery = {}): AsyncGenerator<OrphanShard> {
    return everyPage((page: OrphanShardQuery) => this.enumerateOrphanShards(page), query);
  }

  /**
   * Delete files that no database row names, as a job (`POST /v1.0/admin/storage/orphans/purge`). This cannot be
   * undone. After a database restore, rehydrate with mode `Repair` first.
   * @throws {DataLossConfirmationRequiredError} `confirm` is not true; the message says how many files there are.
   */
  async purgeOrphanShards(request: OrphanPurgeRequest): Promise<StorageJob> {
    return toStorageJob((await this.sendStorage({
      method: 'POST',
      path: '/v1.0/admin/storage/orphans/purge',
      operation: 'OrphanShardPurge',
      body: orphanPurgeRequestToWire(request),
    }))!);
  }

  /**
   * List storage nodes (`POST /v1.0/admin/storage/nodes/enumerate`). Retired ones are left out unless the query asks
   * for them.
   */
  async enumerateStorageNodes(query: StorageNodeQuery = {}): Promise<EnumerationResult<StorageNode>> {
    return toPage((await this.sendStorage({
      method: 'POST',
      path: '/v1.0/admin/storage/nodes/enumerate',
      operation: 'StorageNodeList',
      body: storageQueryToWire(query),
    }))!, toStorageNode);
  }

  /** Every storage node that matches the query, across pages. The query is not modified. */
  allStorageNodes(query: StorageNodeQuery = {}): AsyncGenerator<StorageNode> {
    return everyPage((page: StorageNodeQuery) => this.enumerateStorageNodes(page), query);
  }

  /** Read a storage node, or null when it does not exist (`GET /v1.0/admin/storage/nodes/{id}`). */
  async readStorageNode(id: string): Promise<StorageNode | null> {
    const result = await this.sendStorage(
      {
        method: 'GET',
        path: `/v1.0/admin/storage/nodes/${segment(id)}`,
        operation: 'StorageNodeRead',
        key: id,
      },
      true,
    );
    return result && toStorageNode(result);
  }

  /**
   * Stop placing data on a storage node and move what it has to others, as a job (`POST
   * /v1.0/admin/storage/nodes/{id}/drain`). Draining it again returns the job that runs.
   * @throws {PolicyUnsatisfiableError} The others could not hold the policies in use.
   */
  async drainStorageNode(id: string): Promise<StorageJob> {
    return toStorageJob((await this.sendStorage({
      method: 'POST',
      path: `/v1.0/admin/storage/nodes/${segment(id)}/drain`,
      operation: 'StorageNodeDrain',
      key: id,
    }))!);
  }

  /**
   * Take a storage node back into use and cancel its drain (`POST /v1.0/admin/storage/nodes/{id}/undrain`). Data that
   * moved stays where it is.
   */
  async undrainStorageNode(id: string): Promise<StorageNode> {
    return toStorageNode((await this.sendStorage({
      method: 'POST',
      path: `/v1.0/admin/storage/nodes/${segment(id)}/undrain`,
      operation: 'StorageNodeUndrain',
      key: id,
    }))!);
  }

  /**
   * Remove a storage node from the cluster for good (`POST /v1.0/admin/storage/nodes/{id}/retire`): one that is
   * drained, or one that is down. `confirmDataLoss` gives up what only it holds.
   * @throws {DataLossConfirmationRequiredError} Data on it is not rebuilt elsewhere.
   */
  async retireStorageNode(id: string, options: RetireOptions = {}): Promise<StorageNode> {
    const confirmDataLoss = options.confirmDataLoss ?? false;
    return toStorageNode((await this.sendStorage({
      method: 'POST',
      path: `/v1.0/admin/storage/nodes/${segment(id)}/retire` + (confirmDataLoss ? '?confirmDataLoss=true' : ''),
      operation: 'StorageNodeRetire',
      key: id,
      websocketBody: { ConfirmDataLoss: confirmDataLoss },
    }))!);
  }

  /**
   * List volumes (`POST /v1.0/admin/storage/volumes/enumerate`). Retired ones are left out unless the query asks for
   * them.
   */
  async enumerateStorageVolumes(query: StorageVolumeQuery = {}): Promise<EnumerationResult<StorageVolume>> {
    return toPage((await this.sendStorage({
      method: 'POST',
      path: '/v1.0/admin/storage/volumes/enumerate',
      operation: 'StorageVolumeList',
      body: storageQueryToWire(query),
    }))!, toStorageVolume);
  }

  /** Every volume that matches the query, across pages. The query is not modified. */
  allStorageVolumes(query: StorageVolumeQuery = {}): AsyncGenerator<StorageVolume> {
    return everyPage((page: StorageVolumeQuery) => this.enumerateStorageVolumes(page), query);
  }

  /** Read a volume, or null when it does not exist (`GET /v1.0/admin/storage/volumes/{id}`). */
  async readStorageVolume(id: string): Promise<StorageVolume | null> {
    const result = await this.sendStorage(
      {
        method: 'GET',
        path: `/v1.0/admin/storage/volumes/${segment(id)}`,
        operation: 'StorageVolumeRead',
        key: id,
      },
      true,
    );
    return result && toStorageVolume(result);
  }

  /**
   * Stop placing data on a volume and move what it has to others, as a job (`POST
   * /v1.0/admin/storage/volumes/{id}/drain`). Draining it again returns the job that runs.
   * @throws {PolicyUnsatisfiableError} The others could not hold the policies in use.
   */
  async drainStorageVolume(id: string): Promise<StorageJob> {
    return toStorageJob((await this.sendStorage({
      method: 'POST',
      path: `/v1.0/admin/storage/volumes/${segment(id)}/drain`,
      operation: 'StorageVolumeDrain',
      key: id,
    }))!);
  }

  /**
   * Take a volume back into use and cancel its drain (`POST /v1.0/admin/storage/volumes/{id}/undrain`). Data that
   * moved stays where it is.
   */
  async undrainStorageVolume(id: string): Promise<StorageVolume> {
    return toStorageVolume((await this.sendStorage({
      method: 'POST',
      path: `/v1.0/admin/storage/volumes/${segment(id)}/undrain`,
      operation: 'StorageVolumeUndrain',
      key: id,
    }))!);
  }

  /**
   * Remove a volume from the cluster for good (`POST /v1.0/admin/storage/volumes/{id}/retire`): one that is drained,
   * or one that failed or whose storage node is down. `confirmDataLoss` gives up what only it holds.
   * @throws {DataLossConfirmationRequiredError} Data on it is not rebuilt elsewhere.
   */
  async retireStorageVolume(id: string, options: RetireOptions = {}): Promise<StorageVolume> {
    const confirmDataLoss = options.confirmDataLoss ?? false;
    return toStorageVolume((await this.sendStorage({
      method: 'POST',
      path: `/v1.0/admin/storage/volumes/${segment(id)}/retire` + (confirmDataLoss ? '?confirmDataLoss=true' : ''),
      operation: 'StorageVolumeRetire',
      key: id,
      websocketBody: { ConfirmDataLoss: confirmDataLoss },
    }))!);
  }

  /**
   * Create a protection policy (`POST /v1.0/admin/storage/policies`): copies, or erasure coding. `name` is required.
   * @throws {PolicyUnsatisfiableError} There are fewer failure domains than shards.
   */
  async createProtectionPolicy(request: ProtectionPolicyRequest): Promise<ProtectionPolicy> {
    return toProtectionPolicy((await this.sendStorage({
      method: 'POST',
      path: '/v1.0/admin/storage/policies',
      operation: 'ProtectionPolicyCreate',
      body: protectionPolicyRequestToWire(request),
    }))!);
  }

  /** List protection policies with what uses them (`POST /v1.0/admin/storage/policies/enumerate`). */
  async enumerateProtectionPolicies(query: ProtectionPolicyQuery = {}): Promise<EnumerationResult<ProtectionPolicy>> {
    return toPage((await this.sendStorage({
      method: 'POST',
      path: '/v1.0/admin/storage/policies/enumerate',
      operation: 'ProtectionPolicyList',
      body: storageQueryToWire(query),
    }))!, toProtectionPolicy);
  }

  /** Read a protection policy, or null when it does not exist (`GET /v1.0/admin/storage/policies/{id}`). */
  async readProtectionPolicy(id: string): Promise<ProtectionPolicy | null> {
    const result = await this.sendStorage(
      {
        method: 'GET',
        path: `/v1.0/admin/storage/policies/${segment(id)}`,
        operation: 'ProtectionPolicyRead',
        key: id,
      },
      true,
    );
    return result && toProtectionPolicy(result);
  }

  /**
   * Change the given fields of a protection policy (`PUT /v1.0/admin/storage/policies/{id}`). New writes follow it at
   * once. Data that is there keeps its protection unless `reprotect` is true.
   * @throws {PolicyUnsatisfiableError} There are fewer failure domains than shards.
   */
  async updateProtectionPolicy(id: string, request: ProtectionPolicyRequest): Promise<ProtectionPolicy> {
    return toProtectionPolicy((await this.sendStorage({
      method: 'PUT',
      path: `/v1.0/admin/storage/policies/${segment(id)}`,
      operation: 'ProtectionPolicyUpdate',
      key: id,
      body: protectionPolicyRequestToWire(request),
    }))!);
  }

  /**
   * Delete a protection policy that nothing uses (`DELETE /v1.0/admin/storage/policies/{id}`). Resolves false when it
   * did not exist.
   */
  async deleteProtectionPolicy(id: string): Promise<boolean> {
    return (await this.sendStorage(
      {
        method: 'DELETE',
        path: `/v1.0/admin/storage/policies/${segment(id)}`,
        operation: 'ProtectionPolicyDelete',
        key: id,
      },
      true,
    )) !== null;
  }

  /**
   * Read which protection policy a container follows, and how much of it is stored that way, or null when the
   * container does not exist (`GET /v1.0/containers/{container}/protection`).
   */
  async readContainerProtection(container: string): Promise<ContainerProtection | null> {
    const result = await this.sendStorage(
      {
        method: 'GET',
        path: `/v1.0/containers/${encodeURIComponent(container)}/protection`,
        operation: 'ContainerProtectionRead',
        container,
      },
      true,
    );
    return result && toContainerProtection(result);
  }

  /**
   * Replace the protection of a container (`PUT /v1.0/containers/{container}/protection`). Objects that are there
   * keep theirs unless `reprotect` is true.
   * @throws {PolicyUnsatisfiableError} The storage nodes cannot hold the policy.
   */
  async setContainerProtection(container: string, request: ContainerProtectionRequest): Promise<ContainerProtection> {
    return toContainerProtection((await this.sendStorage({
      method: 'PUT',
      path: `/v1.0/containers/${encodeURIComponent(container)}/protection`,
      operation: 'ContainerProtectionUpdate',
      container,
      body: containerProtectionRequestToWire(request),
    }))!);
  }

  /**
   * List background work on stored data (`POST /v1.0/admin/storage/jobs/enumerate`). Without `parentJobId` it lists
   * jobs that belong to no other one; with it, the single extents of that job.
   */
  async enumerateStorageJobs(query: StorageJobQuery = {}): Promise<EnumerationResult<StorageJob>> {
    return toPage((await this.sendStorage({
      method: 'POST',
      path: '/v1.0/admin/storage/jobs/enumerate',
      operation: 'StorageJobList',
      body: storageQueryToWire(query),
    }))!, toStorageJob);
  }

  /** Every storage job that matches the query, across pages. The query is not modified. */
  allStorageJobs(query: StorageJobQuery = {}): AsyncGenerator<StorageJob> {
    return everyPage((page: StorageJobQuery) => this.enumerateStorageJobs(page), query);
  }

  /** Read a storage job with its progress, or null when it does not exist (`GET /v1.0/admin/storage/jobs/{id}`). */
  async readStorageJob(id: string): Promise<StorageJob | null> {
    const result = await this.sendStorage(
      {
        method: 'GET',
        path: `/v1.0/admin/storage/jobs/${segment(id)}`,
        operation: 'StorageJobRead',
        key: id,
      },
      true,
    );
    return result && toStorageJob(result);
  }

  /** Queue what a failed or cancelled job did not finish (`POST /v1.0/admin/storage/jobs/{id}/retry`). */
  async retryStorageJob(id: string): Promise<StorageJob> {
    return toStorageJob((await this.sendStorage({
      method: 'POST',
      path: `/v1.0/admin/storage/jobs/${segment(id)}/retry`,
      operation: 'StorageJobRetry',
      key: id,
    }))!);
  }

  /**
   * Stop a job that re-protects data or purges files (`POST /v1.0/admin/storage/jobs/{id}/cancel`). A drain is
   * stopped by undraining, a rebalance through its plan, and a repair not at all.
   */
  async cancelStorageJob(id: string): Promise<StorageJob> {
    return toStorageJob((await this.sendStorage({
      method: 'POST',
      path: `/v1.0/admin/storage/jobs/${segment(id)}/cancel`,
      operation: 'StorageJobCancel',
      key: id,
    }))!);
  }

  /**
   * Read a storage job until it has ended: `Completed`, `Failed`, or `Cancelled`. It resolves with the job whatever its
   * state; check `state`.
   * @throws {Error} With `name` `TimeoutError` when the job has not ended in time. The job goes on.
   * @throws {PepperXError} With status 404 when there is no such job.
   */
  async waitForStorageJob(id: string, options: WaitForStorageJobOptions = {}): Promise<StorageJob> {
    const interval = options.pollIntervalMs ?? 2000;
    if (!(interval > 0)) throw new RangeError('pollIntervalMs must be positive.');
    if (options.timeoutMs != null && !(options.timeoutMs >= 0)) throw new RangeError('timeoutMs must not be negative.');
    const deadline = options.timeoutMs == null ? Infinity : Date.now() + options.timeoutMs;
    for (;;) {
      const job = await this.readStorageJob(id);
      if (!job) throw createPepperXError('NotFound', 404, `Storage job '${id}' was not found.`);
      options.onProgress?.(job);
      if (job.state === 'Completed' || job.state === 'Failed' || job.state === 'Cancelled') return job;
      const left = deadline - Date.now();
      if (left <= 0) {
        const error = new Error(`Storage job '${id}' is still ${job.state} after ${options.timeoutMs} ms.`);
        error.name = 'TimeoutError';
        throw error;
      }
      await delay(Math.min(interval, left));
    }
  }

  /**
   * List jobs of every kind with the filters in the query string (`GET /v1.0/admin/jobs`). Without `parentJobId`, only
   * jobs that are not a part of another are listed. Over WebSockets it is `JobList` with the query as its body.
   */
  async listJobs(query: JobQuery = {}): Promise<EnumerationResult<Job>> {
    return toPage((await this.sendStorage({
      method: 'GET',
      path: `/v1.0/admin/jobs${jobQueryToQueryString(query)}`,
      operation: 'JobList',
      websocketBody: jobQueryToWire(query),
    }))!, toJob);
  }

  /** List jobs of every kind (`POST /v1.0/admin/jobs/enumerate`). Unknown members are refused with 400. */
  async enumerateJobs(query: JobQuery = {}): Promise<EnumerationResult<Job>> {
    return toPage((await this.sendStorage({
      method: 'POST',
      path: '/v1.0/admin/jobs/enumerate',
      operation: 'JobList',
      body: jobQueryToWire(query),
    }))!, toJob);
  }

  /** Every job that matches the query, across pages. The query is not modified. */
  allJobs(query: JobQuery = {}): AsyncGenerator<Job> {
    return everyPage((page: JobQuery) => this.enumerateJobs(page), query);
  }

  /** Read a job of any kind, or null when it does not exist (`GET /v1.0/admin/jobs/{id}`). */
  async readJob(id: string): Promise<Job | null> {
    const result = await this.sendStorage(
      { method: 'GET', path: `/v1.0/admin/jobs/${segment(id)}`, operation: 'JobRead', key: id },
      true,
    );
    return result && toJob(result);
  }

  /**
   * Cancel a job (`POST /v1.0/admin/jobs/{id}/cancel`). A running job stops after the batch in hand.
   * @throws {PepperXError} 404 when there is no such job; 409 `Conflict` when its kind cannot be cancelled or it is
   * already Completed or Cancelled.
   */
  async cancelJob(id: string): Promise<Job> {
    return toJob((await this.sendStorage({
      method: 'POST',
      path: `/v1.0/admin/jobs/${segment(id)}/cancel`,
      operation: 'JobCancel',
      key: id,
    }))!);
  }

  /**
   * Queue a Failed job again, from where it stopped (`POST /v1.0/admin/jobs/{id}/retry`; 202 Accepted).
   * @throws {PepperXError} 404 when there is no such job; 409 `Conflict` when it is not Failed.
   */
  async retryJob(id: string): Promise<Job> {
    return toJob((await this.sendStorage({
      method: 'POST',
      path: `/v1.0/admin/jobs/${segment(id)}/retry`,
      operation: 'JobRetry',
      key: id,
    }))!);
  }

  /** Read the open jobs at a glance (`GET /v1.0/admin/jobs/summary`): pending, failed, lag, and each kind. */
  async readJobSummary(): Promise<JobSummary> {
    return toJobSummary((await this.sendStorage({
      method: 'GET',
      path: '/v1.0/admin/jobs/summary',
      operation: 'JobSummary',
    }))!);
  }

  /** List the job kinds of the registry (`GET /v1.0/admin/jobs/kinds`). */
  async listJobKinds(): Promise<JobKindInfo[]> {
    const result = (await this.sendStorage({ method: 'GET', path: '/v1.0/admin/jobs/kinds', operation: 'JobKindList' })) as unknown;
    return ((result ?? []) as Record<string, any>[]).map(toJobKindInfo);
  }

  /** List the job schedules (`GET /v1.0/admin/jobs/schedules`). */
  async listJobSchedules(): Promise<JobSchedule[]> {
    const result = (await this.sendStorage({
      method: 'GET',
      path: '/v1.0/admin/jobs/schedules',
      operation: 'JobScheduleList',
    })) as unknown;
    return ((result ?? []) as Record<string, any>[]).map(toJobSchedule);
  }

  /** Read a job schedule by identifier (jsc_) or name, or null when it does not exist (`GET /v1.0/admin/jobs/schedules/{idOrName}`). */
  async readJobSchedule(idOrName: string): Promise<JobSchedule | null> {
    const result = await this.sendStorage(
      { method: 'GET', path: `/v1.0/admin/jobs/schedules/${segment(idOrName)}`, operation: 'JobScheduleRead', key: idOrName },
      true,
    );
    return result && toJobSchedule(result);
  }

  /**
   * Change a job schedule (`PUT /v1.0/admin/jobs/schedules/{idOrName}`): enable or disable it, set its interval or its
   * cron expression, or return it to its defaults.
   * @throws {PepperXError} 400 when the change is empty, gives both an interval and a cron expression, or a value is
   * malformed or out of range; 404 when there is no such schedule.
   */
  async updateJobSchedule(idOrName: string, request: JobScheduleUpdateRequest): Promise<JobSchedule> {
    return toJobSchedule((await this.sendStorage({
      method: 'PUT',
      path: `/v1.0/admin/jobs/schedules/${segment(idOrName)}`,
      operation: 'JobScheduleUpdate',
      key: idOrName,
      body: jobScheduleUpdateRequestToWire(request),
    }))!);
  }

  /** Run a job schedule now (`POST /v1.0/admin/jobs/schedules/{idOrName}/run`; 202 Accepted): the job it enqueued. */
  async runJobSchedule(idOrName: string): Promise<Job> {
    return toJob((await this.sendStorage({
      method: 'POST',
      path: `/v1.0/admin/jobs/schedules/${segment(idOrName)}/run`,
      operation: 'JobScheduleRun',
      key: idOrName,
    }))!);
  }

  /** List the liveness loops of the controller that answers (`GET /v1.0/admin/jobs/liveness`). */
  async listLivenessLoops(): Promise<LivenessLoop[]> {
    const result = (await this.sendStorage({ method: 'GET', path: '/v1.0/admin/jobs/liveness', operation: 'LivenessList' })) as unknown;
    return ((result ?? []) as Record<string, any>[]).map(toLivenessLoop);
  }

  /**
   * Work out how to even out the volumes (`POST /v1.0/admin/storage/rebalance/plans`). Nothing moves. Read the plan
   * until it is `Ready`, then execute it. `tolerancePercent` is the difference allowed between the fullest and the
   * emptiest volume, 1 to 50; the default is the setting of the node.
   */
  async createRebalancePlan(tolerancePercent?: number): Promise<RebalancePlan> {
    return toRebalancePlan((await this.sendStorage({
      method: 'POST',
      path: '/v1.0/admin/storage/rebalance/plans',
      operation: 'RebalancePlanCreate',
      body: compact({ TolerancePercent: tolerancePercent }),
    }))!);
  }

  /** List rebalance plans (`POST /v1.0/admin/storage/rebalance/plans/enumerate`). */
  async enumerateRebalancePlans(query: RebalancePlanQuery = {}): Promise<EnumerationResult<RebalancePlan>> {
    return toPage((await this.sendStorage({
      method: 'POST',
      path: '/v1.0/admin/storage/rebalance/plans/enumerate',
      operation: 'RebalancePlanList',
      body: storageQueryToWire(query),
    }))!, toRebalancePlan);
  }

  /** Read a rebalance plan, or null when it does not exist (`GET /v1.0/admin/storage/rebalance/plans/{id}`). */
  async readRebalancePlan(id: string): Promise<RebalancePlan | null> {
    const result = await this.sendStorage(
      {
        method: 'GET',
        path: `/v1.0/admin/storage/rebalance/plans/${segment(id)}`,
        operation: 'RebalancePlanRead',
        key: id,
      },
      true,
    );
    return result && toRebalancePlan(result);
  }

  /** Start the moves of a plan that is `Ready` (`POST /v1.0/admin/storage/rebalance/plans/{id}/execute`). */
  async executeRebalancePlan(id: string): Promise<RebalancePlan> {
    return toRebalancePlan((await this.sendStorage({
      method: 'POST',
      path: `/v1.0/admin/storage/rebalance/plans/${segment(id)}/execute`,
      operation: 'RebalancePlanExecute',
      key: id,
    }))!);
  }

  /** Pause a running plan (`POST /v1.0/admin/storage/rebalance/plans/{id}/pause`). Moves in progress finish. */
  async pauseRebalancePlan(id: string): Promise<RebalancePlan> {
    return toRebalancePlan((await this.sendStorage({
      method: 'POST',
      path: `/v1.0/admin/storage/rebalance/plans/${segment(id)}/pause`,
      operation: 'RebalancePlanPause',
      key: id,
    }))!);
  }

  /** Go on with a paused plan (`POST /v1.0/admin/storage/rebalance/plans/{id}/resume`). */
  async resumeRebalancePlan(id: string): Promise<RebalancePlan> {
    return toRebalancePlan((await this.sendStorage({
      method: 'POST',
      path: `/v1.0/admin/storage/rebalance/plans/${segment(id)}/resume`,
      operation: 'RebalancePlanResume',
      key: id,
    }))!);
  }

  /** Give up a plan (`POST /v1.0/admin/storage/rebalance/plans/{id}/cancel`). Completed moves stay. */
  async cancelRebalancePlan(id: string): Promise<RebalancePlan> {
    return toRebalancePlan((await this.sendStorage({
      method: 'POST',
      path: `/v1.0/admin/storage/rebalance/plans/${segment(id)}/cancel`,
      operation: 'RebalancePlanCancel',
      key: id,
    }))!);
  }

  /** Try the failed moves of a plan again (`POST /v1.0/admin/storage/rebalance/plans/{id}/retry`). */
  async retryRebalancePlan(id: string): Promise<RebalancePlan> {
    return toRebalancePlan((await this.sendStorage({
      method: 'POST',
      path: `/v1.0/admin/storage/rebalance/plans/${segment(id)}/retry`,
      operation: 'RebalancePlanRetry',
      key: id,
    }))!);
  }

  /** List the moves of a rebalance plan (`POST /v1.0/admin/storage/rebalance/plans/{id}/moves/enumerate`). */
  async enumerateRebalanceMoves(
    id: string,
    query: RebalanceMoveQuery = {},
  ): Promise<EnumerationResult<RebalanceMove>> {
    return toPage((await this.sendStorage({
      method: 'POST',
      path: `/v1.0/admin/storage/rebalance/plans/${segment(id)}/moves/enumerate`,
      operation: 'RebalanceMoveList',
      key: id,
      body: storageQueryToWire(query),
    }))!, toRebalanceMove);
  }

  /** Every move of a rebalance plan that matches the query, across pages. The query is not modified. */
  allRebalanceMoves(id: string, query: RebalanceMoveQuery = {}): AsyncGenerator<RebalanceMove> {
    return everyPage((page: RebalanceMoveQuery) => this.enumerateRebalanceMoves(id, page), query);
  }
}
