/**
 * Rules behind the Cluster and Storage pages: what a thing is called, what may be done with it in its state, and how a
 * refusal or a job reads in the reader's language. No component here, so the rules can be tested on their own.
 */

/** From these fill percentages on, a bar warns and then alarms. */
export const FILL_WARNING = 85;
export const FILL_DANGER = 95;

export const NODE_STATES = ['Healthy', 'Suspect', 'Down', 'Draining', 'Drained', 'Retired'];
export const VOLUME_STATES = ['Active', 'Draining', 'Drained', 'Retired'];
export const VOLUME_HEALTH = ['Healthy', 'ReadOnly', 'Failed'];
export const JOB_KINDS = ['Repair', 'Drain', 'Reprotect', 'Rebalance', 'OrphanPurge'];
export const JOB_STATES = ['Queued', 'Running', 'Completed', 'Failed', 'Cancelled'];
export const PLAN_STATES = ['Planning', 'Ready', 'Running', 'Paused', 'Completed', 'Cancelled', 'Failed'];
export const MOVE_STATES = ['Pending', 'Running', 'Completed', 'Failed', 'Skipped'];
export const LEVELS = ['Host', 'Rack', 'Zone'];

export const TONES = {
  nodeState: { Healthy: 'success', Suspect: 'warning', Down: 'danger', Draining: 'info', Drained: 'neutral', Retired: 'neutral' },
  volumeState: { Active: 'success', Draining: 'info', Drained: 'neutral', Retired: 'neutral' },
  volumeHealth: { Healthy: 'success', ReadOnly: 'warning', Failed: 'danger' },
  jobState: { Queued: 'neutral', Running: 'info', Completed: 'success', Failed: 'danger', Cancelled: 'neutral', Waiting: 'warning' },
  planState: { Planning: 'info', Ready: 'neutral', Running: 'info', Paused: 'warning', Completed: 'success', Cancelled: 'neutral', Failed: 'danger' },
  moveState: { Pending: 'neutral', Running: 'info', Completed: 'success', Failed: 'danger', Skipped: 'neutral' },
  verdict: { Healthy: 'success', Degraded: 'warning', AtRisk: 'danger', Unavailable: 'danger', Unknown: 'warning' },
};

/** A translation keyed by a value of the API; a value that this dashboard does not know shows itself. */
export function wireText(t, prefix, value) {
  return value ? t(`${prefix}.${value}`, { defaultValue: String(value) }) : '';
}

/** Fill of a storage node in percent, with what else is on its disks, or null when its size is unknown. */
export function fillPercent(record) {
  // The size of a disk that is gone is 0.
  if (!record || record.TotalBytes === 0) return null;
  if (record.FillPercent !== undefined) return record.FillPercent;
  return record.TotalBytes > 0 ? (1 - (record.FreeBytes ?? record.TotalBytes - record.UsedBytes) / record.TotalBytes) * 100 : null;
}

/** What PepperX keeps on disk, with all copies and shards. Other files on the same disks do not count. */
export function usedBytes(nodes) {
  return nodes.reduce((sum, node) => sum + (node.UsedBytes ?? 0), 0);
}

// ------------------------------------------------------------------ names

/**
 * What each storage node is called, by ID: its host name. Where several share one (containers on one machine), the
 * host of its failure domain if that tells them apart, and the address otherwise. Retired ones do not count, so that a
 * new storage node with the name of a retired one does not rename either.
 */
export function nodeLabels(nodes = []) {
  const count = (values) => values.reduce((map, value) => map.set(value, (map.get(value) ?? 0) + 1), new Map());
  const inUse = nodes.filter((node) => node.State !== 'Retired');
  const hosts = count(inUse.map((node) => node.Hostname));
  const domains = count(inUse.map((node) => node.FailureDomain?.Host));
  const isUnique = (counts, value) => (counts.get(value) ?? 0) <= 1;
  return new Map(
    nodes.map((node) => {
      const domain = node.FailureDomain?.Host;
      if (node.Hostname && isUnique(hosts, node.Hostname)) return [node.Id, node.Hostname];
      if (domain && isUnique(domains, domain)) return [node.Id, domain];
      const address = plainAddress(node.Address);
      return [node.Id, node.Hostname ? (address ? `${node.Hostname} (${address})` : node.Hostname) : address || node.Id];
    }),
  );
}

/** An address without its scheme: `10.0.1.11:8010`. */
export function plainAddress(address) {
  return String(address ?? '').replace(/^https?:\/\//, '');
}

/** The name of a job, from its kind, its reason, and what it works on. */
export function jobName(t, job, { labels = new Map(), volumes = new Map(), policies = new Map() } = {}) {
  const host = labels.get(job.StorageNodeId) ?? job.StorageNodeId;
  const key = (name, values) => t(`storage.jobs.name.${name}`, values);
  switch (job.Kind) {
    case 'Repair':
      if (job.Reason === 'StorageNodeDown') return host ? key('StorageNodeDown', { host }) : key('Repair');
      return ['DegradedWrite', 'CorruptShard', 'MissingShard'].includes(job.Reason) ? key(job.Reason) : key('Repair');
    case 'Drain':
      if (job.VolumeId) return key('DrainVolume', { volume: volumes.get(job.VolumeId)?.Path ?? job.VolumeId, host });
      return host ? key('DrainNode', { host }) : wireText(t, 'storage.jobs.kind', job.Kind);
    case 'Reprotect':
      if (job.ContainerName) return key('ReprotectContainer', { container: job.ContainerName });
      return job.PolicyId ? key('ReprotectPolicy', { policy: policies.get(job.PolicyId)?.Name ?? job.PolicyId }) : wireText(t, 'storage.jobs.kind', job.Kind);
    case 'Rebalance':
    case 'OrphanPurge':
      return key(job.Kind);
    default:
      return String(job.Kind);
  }
}

/** The state to show: an open job that was tried before, or that says why it cannot go on, is waiting for something. */
export function jobState(job) {
  const isStuck = (job.State === 'Queued' && job.Attempts > 0) || (job.State === 'Running' && Boolean(job.ErrorCode));
  return isStuck ? 'Waiting' : job.State;
}

export function jobStateText(t, job) {
  const state = jobState(job);
  return state === 'Waiting' ? t('storage.jobs.waiting') : wireText(t, 'storage.jobs.state', state);
}

export function isOpenJob(job) {
  return job?.State === 'Queued' || job?.State === 'Running';
}

/**
 * Bytes that a drain still has to move. They come from the drain's job, so that every page says the same; the bytes of
 * the record, which the storage node reports now and then, serve until the job has counted.
 */
export function bytesToMove(record, jobs = []) {
  const job = jobs.find((entry) => entry.Id === record.DrainJobId) ?? jobs.find((entry) => entry.Kind === 'Drain' && isOpenJob(entry) && (entry.VolumeId ?? entry.StorageNodeId) === record.Id);
  return job?.TotalBytes > 0 ? Math.max(0, job.TotalBytes - (job.CompletedBytes ?? 0)) : record.UsedBytes;
}

// ---------------------------------------------------------------- reasons

/**
 * A refusal or a failure as a sentence. `code` and `context` are what the API gives beside its English message, which
 * is the fallback for a code that this dashboard does not know. `form` is `drain` where a storage node is about to go
 * (so fewer domains would be left) and `policy` otherwise.
 */
export function reasonText(t, { code, context, message }, { form = 'policy' } = {}) {
  if (code === 'PolicyUnsatisfiable' && context?.RequiredDomains !== undefined && LEVELS.includes(context.FailureDomainLevel)) {
    return t(`storage.reason.${form}${context.FailureDomainLevel}`, {
      policy: context.PolicyName,
      needed: context.RequiredDomains,
      available: context.AvailableDomains,
    });
  }
  // Warden tells a tenant that a policy is not offered, or cannot be met, without the numbers behind it.
  if (code === 'ProtectionNotAllowed') return t('warden.protection.notAllowed');
  if (code === 'PolicyUnsatisfiable' && context?.RequiredDomains === undefined) return t('warden.protection.notAvailable');
  if (code === 'InsufficientStorage') return t('storage.reason.noSpace');
  if (code === 'SourceUnavailable') return t('storage.reason.noSource');
  if (code === 'ExtentLost') return t('storage.reason.lost');
  if (code === 'Unavailable') return t('storage.reason.targetDown');
  if (code === 'NotSupportedInMode') return t('storage.reason.memory');
  return message || code || t('common.error');
}

/** The sentence for an `ApiError`. */
export function errorText(t, error, options) {
  if (error?.isNetworkError) return t('errors.unreachable');
  if (error?.errorType === 'Conflict' && options?.conflict) return options.conflict;
  return reasonText(t, { code: error?.errorType, context: error?.context, message: error?.message }, options);
}

// ---------------------------------------------------------------- actions

/**
 * What the menu of a storage node offers. Each entry is `on`, `hidden`, or the key of the reason why it is off.
 * `isOnly` means that there is no other storage node to move data to.
 */
export function nodeActions(node, { isOnly = false, readOnly = false } = {}) {
  const off = (reason) => ({ off: `storage.nodeActions.${reason}` });
  const result = { drain: 'hidden', cancelDrain: 'hidden', returnToService: 'hidden', retire: 'hidden' };
  if (node.State === 'Retired') return result;
  if (readOnly) return { ...result, drain: { off: 'storage.reason.memory' }, retire: { off: 'storage.reason.memory' } };
  if (node.State === 'Drained') return { ...result, returnToService: 'on', retire: 'on' };
  if (node.IsInProcess || isOnly) return { ...result, drain: off('offOnlyNode'), retire: off('offOnlyNode') };
  if (node.State === 'Draining') return { ...result, cancelDrain: 'on', retire: off('offDraining') };
  if (node.State === 'Down') return { ...result, drain: off('offDown'), cancelDrain: node.DrainJobId ? 'on' : 'hidden', retire: 'on' };
  return { ...result, drain: 'on', retire: off('offNotDrained') };
}

/** The same for a volume. One that failed, or whose storage node is down, is given up rather than drained. */
export function volumeActions(volume, { node = null, isOnly = false, readOnly = false } = {}) {
  const off = (reason) => ({ off: `storage.${reason === 'offOnlyVolume' ? 'volumeActions' : 'nodeActions'}.${reason}` });
  const result = { drain: 'hidden', cancelDrain: 'hidden', returnToService: 'hidden', retire: 'hidden' };
  if (volume.State === 'Retired') return result;
  if (readOnly) return { ...result, drain: { off: 'storage.reason.memory' }, retire: { off: 'storage.reason.memory' } };
  if (volume.State === 'Drained') return { ...result, returnToService: 'on', retire: 'on' };
  if (isVolumeGone(volume, node)) {
    return { ...result, drain: off('offDown'), cancelDrain: volume.State === 'Draining' ? 'on' : 'hidden', retire: 'on' };
  }
  if (isOnly) return { ...result, drain: off('offOnlyVolume'), retire: off('offOnlyVolume') };
  if (volume.State === 'Draining') return { ...result, cancelDrain: 'on', retire: off('offDraining') };
  return { ...result, drain: 'on', retire: off('offNotDrained') };
}

export function isVolumeGone(volume, node) {
  return volume.Health === 'Failed' || node?.State === 'Down';
}

// --------------------------------------------------------------- policies

/** How many domains, and so how many storage places, a policy needs. */
export function domainsNeeded(policy) {
  return policy.Scheme === 'ErasureCoding' ? Number(policy.DataShards) + Number(policy.ParityShards) : Number(policy.Copies ?? 1);
}

/** How many domains may be lost. */
export function lossesSurvived(policy) {
  return policy.Scheme === 'ErasureCoding' ? Number(policy.ParityShards) : Number(policy.Copies ?? 1) - 1;
}

/** Bytes on disk for every byte stored. */
export function spaceFactor(policy) {
  return policy.Scheme === 'ErasureCoding' ? domainsNeeded(policy) / Number(policy.DataShards) : Number(policy.Copies ?? 1);
}

/** Hosts, racks, or zones that take new data now. Storage nodes in memory count only when `withMemory` is set. */
export function availableDomains(nodes = [], level = 'Host', { withMemory = false } = {}) {
  const allInMemory = nodes.length > 0 && nodes.every((node) => node.Backend === 'Memory');
  const domains = new Set();
  for (const node of nodes) {
    if (node.State !== 'Healthy' || (node.Backend === 'Memory' && !withMemory && !allInMemory)) continue;
    const { Zone, Rack, Host } = node.FailureDomain ?? {};
    domains.add(level === 'Zone' ? Zone : level === 'Rack' ? `${Zone}/${Rack}` : `${Zone}/${Rack}/${Host}`);
  }
  return domains.size;
}

export function policyLayout(t, policy) {
  return policy.Scheme === 'ErasureCoding'
    ? t(`storage.policies.layout${policy.FailureDomainLevel}.ErasureCoding`, { data: policy.DataShards, parity: policy.ParityShards })
    : t(`storage.policies.layout${policy.FailureDomainLevel}.Replication`, { count: policy.Copies ?? 1 });
}

/** What a policy survives: a sentence, or with `short` the words of a table cell. */
export function policySurvives(t, policy, { short = false } = {}) {
  const prefix = `storage.policies.survives${short ? 'Short' : ''}`;
  const count = lossesSurvived(policy);
  return count > 0 ? t(`${prefix}${policy.FailureDomainLevel}`, { count }) : t(`${prefix}None`);
}

export function policyNeeds(t, policy, available) {
  return t(`storage.policies.needs${policy.FailureDomainLevel}`, { count: domainsNeeded(policy), available });
}

/** Whether `after` keeps data through fewer failures than `before`. A zone is worth more than a rack, a rack more than a host. */
export function isWeaker(before, after) {
  const losses = lossesSurvived(after) - lossesSurvived(before);
  if (losses !== 0) return losses < 0;
  return lossesSurvived(after) > 0 && LEVELS.indexOf(after.FailureDomainLevel) < LEVELS.indexOf(before.FailureDomainLevel);
}

/** Whether the layout of stored data differs between the two. */
export function isReshaped(before, after) {
  return (
    before.Scheme !== after.Scheme ||
    before.FailureDomainLevel !== after.FailureDomainLevel ||
    domainsNeeded(before) !== domainsNeeded(after) ||
    (after.Scheme === 'ErasureCoding' && Number(before.DataShards) !== Number(after.DataShards))
  );
}

/** The fewest and most shards that a write may be accepted with, and what the server picks when nobody chooses. */
export function writeLimits(policy) {
  const max = domainsNeeded(policy);
  if (policy.Scheme === 'ErasureCoding') return { min: Number(policy.DataShards) + 1, max, fallback: Number(policy.DataShards) + 1 };
  return { min: max === 1 ? 1 : 2, max, fallback: Math.floor(max / 2) + 1 };
}

const MEBIBYTE = 1048576;

/** Form state for a policy, or for a new one. `minWrite` is empty until a person sets it, and then it is kept. */
export function policyDraft(policy = null) {
  const limits = policy ? writeLimits(policy) : null;
  return {
    Name: policy?.Name ?? '',
    Scheme: policy?.Scheme ?? 'Replication',
    Copies: policy?.Copies ?? 3,
    DataShards: policy?.DataShards ?? 4,
    ParityShards: policy?.ParityShards ?? 2,
    FailureDomainLevel: policy?.FailureDomainLevel ?? 'Host',
    MinWriteShards: policy && policy.MinWriteShards !== limits.fallback ? String(policy.MinWriteShards) : '',
    SmallMiB: String((policy?.SmallObjectReplicationBelowBytes ?? MEBIBYTE) / MEBIBYTE),
    ChunkMiB: String((policy?.ChunkBytes ?? MEBIBYTE) / MEBIBYTE),
  };
}

/** The whole policy that a form describes, in the API's names. */
export function draftPolicy(draft) {
  const isCoded = draft.Scheme === 'ErasureCoding';
  const policy = { Name: draft.Name.trim(), Scheme: draft.Scheme, FailureDomainLevel: draft.FailureDomainLevel };
  if (isCoded) Object.assign(policy, { DataShards: Number(draft.DataShards), ParityShards: Number(draft.ParityShards), SmallObjectReplicationBelowBytes: Math.round(Number(draft.SmallMiB) * MEBIBYTE) });
  else policy.Copies = Number(draft.Copies);
  policy.MinWriteShards = draft.MinWriteShards === '' ? writeLimits(policy).fallback : Number(draft.MinWriteShards);
  policy.ChunkBytes = Math.round(Number(draft.ChunkMiB) * MEBIBYTE);
  return policy;
}

/** Errors by field: `{ [field]: [key, values] }`. */
export function validatePolicyDraft(draft) {
  const errors = {};
  if (!draft.Name.trim()) errors.Name = ['storage.policies.nameRequired'];
  const policy = draftPolicy(draft);
  const range = (field, value, min, max, whole = false) => {
    if (!Number.isFinite(value) || value < min || value > max || (whole && !Number.isInteger(value))) errors[field] = ['storage.policies.minWriteInvalid', { min, max }];
  };
  const limits = writeLimits(policy);
  range('MinWriteShards', policy.MinWriteShards, limits.min, limits.max, true);
  range('ChunkMiB', draft.ChunkMiB === '' ? NaN : Number(draft.ChunkMiB), 0.0625, 16);
  if (draft.Scheme === 'ErasureCoding') range('SmallMiB', draft.SmallMiB === '' ? NaN : Number(draft.SmallMiB), 0, 1024);
  return errors;
}

/** The fields to send: all of them for a new policy, otherwise only what differs from the one stored. */
export function policyRequest(original, policy) {
  if (!original) return policy;
  return Object.fromEntries(Object.entries(policy).filter(([field, value]) => original[field] !== value));
}

// ----------------------------------------------------------------- health

/** Which of the verdict texts applies. The status itself is always the server's. */
export function verdictKey(health) {
  if (!health) return 'Unknown';
  if (health.Status !== 'Degraded' || health.Extents.Degraded > 0) return health.Status;
  return health.StorageNodes.Suspect + health.StorageNodes.Down > 0 ? 'DegradedNodes' : 'DegradedVolumes';
}

/** How many extents lack a shard now. */
export function extentsMissing(health) {
  return (health?.Extents?.Degraded ?? 0) + (health?.Extents?.AtRisk ?? 0) + (health?.Extents?.Unavailable ?? 0);
}

/** What repair does now, as the first line that holds: `{ kind, startsUtc }`, or null when there is nothing to say. */
export function repairStatus(health, controllers = [], now = Date.now()) {
  if (!health) return null;
  const { Repair } = health;
  const waiting = extentsMissing(health) > 0 || Repair.ActiveJobs > 0;
  const alive = controllers.filter((member) => member.IsHealthy);
  if (waiting && alive.length > 0 && alive.every((member) => member.Controller?.RunBackgroundJobs === false)) return { kind: 'noWorkers' };
  if (Repair.PausedReason) return { kind: 'paused' };
  if (Repair.StartsUtc && new Date(Repair.StartsUtc).getTime() > now) return { kind: 'starts', inMs: new Date(Repair.StartsUtc).getTime() - now };
  if (Repair.BlockedReason) return { kind: 'blocked' };
  if (Repair.ActiveJobs > 0) return { kind: 'running' };
  return null;
}

/** Milliseconds left at the speed so far, or null while less than 1% is done or the work is stuck. Works for jobs and rebalance plans. */
export function timeLeft(work, now = Date.now()) {
  const done = work?.CompletedBytes ?? 0;
  const total = work?.TotalBytes ?? 0;
  if (!work?.StartedUtc || work.ErrorCode || total <= 0 || done / total < 0.01 || done >= total) return null;
  const elapsed = now - new Date(work.StartedUtc).getTime();
  return elapsed > 0 ? (elapsed * (total - done)) / done : null;
}
