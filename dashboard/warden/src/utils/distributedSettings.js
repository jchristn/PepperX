/**
 * The settings of one controller for storage nodes: the editable fields, the units that the form shows them in, what
 * the server accepts, and the partial update for what changed. All of them apply at once.
 */

const MEBIBYTE = 1048576;
const HOUR = 3600;

/**
 * `scale` is how many units of the API one unit of the form is. `shape` limits a field to one kind of deployment.
 * `isForStorageNodes` marks what separate storage nodes have themselves: controllers can only set it for all of them, with
 * `?scope=cluster`, and do not know what each has.
 */
export const DISTRIBUTED_FIELDS = [
  { name: 'WriteTimeoutMs', group: 'connection', min: 1000, max: 600000, shape: 'ScaleOut' },
  { name: 'StorageNodeHealthIntervalSeconds', group: 'detection', min: 1, max: 60, shape: 'ScaleOut' },
  { name: 'StorageNodeSuspectAfterSeconds', group: 'detection', min: 5, max: 600, shape: 'ScaleOut' },
  { name: 'StorageNodeDownAfterSeconds', group: 'detection', min: 10, max: 3600, shape: 'ScaleOut' },
  { name: 'RepairDelaySeconds', group: 'detection', min: 0, max: 86400, shape: 'ScaleOut' },
  { name: 'RepairConcurrency', group: 'background', min: 1, max: 256 },
  { name: 'RepairBytesPerSecond', group: 'background', min: 1, max: 10240, scale: MEBIBYTE },
  { name: 'RebalanceTolerancePercent', group: 'background', min: 1, max: 50 },
  { name: 'VolumeErrorLimit', group: 'background', min: 1, max: 10000 },
  { name: 'ScrubIntervalHours', group: 'background', min: 1, max: 8760, isForStorageNodes: true },
  { name: 'ScrubBytesPerSecond', group: 'background', min: 1, max: 10240, scale: MEBIBYTE, isForStorageNodes: true },
  { name: 'HedgeAfterMs', group: 'advanced', min: 0, max: 10000, shape: 'ScaleOut' },
  { name: 'OrphanGraceSeconds', group: 'advanced', min: 1, max: 720, scale: HOUR },
];

/** Whether the controller keeps the data itself (`SingleNode`) or talks to separate storage nodes (`ScaleOut`). */
export function distributedShape(distributed) {
  return distributed?.Seeds?.length > 0 ? 'ScaleOut' : 'SingleNode';
}

/** The fields that apply. `isForAll` says that the change goes to every controller. */
export function fieldsOf(distributed, { isForAll = false } = {}) {
  const shape = distributedShape(distributed);
  return DISTRIBUTED_FIELDS.filter((field) => (!field.shape || field.shape === shape) && (!field.isForStorageNodes || shape === 'SingleNode' || isForAll));
}

/**
 * The settings with what is known about separate storage nodes: the value for all of them, and nothing where each has its
 * own. The answer of the controller has only its own values there, which say nothing about them.
 */
export function withStorageNodeValues(distributed, clusterValues = {}) {
  if (!distributed || distributedShape(distributed) === 'SingleNode') return distributed;
  const known = DISTRIBUTED_FIELDS.filter((field) => field.isForStorageNodes).map((field) => [field.name, clusterValues[`Distributed${field.name}`] ?? null]);
  return { ...distributed, ...Object.fromEntries(known) };
}

/** Two decimals are enough for a size that was set in bytes, and an unchanged field is never sent anyway. */
const toForm = (field, value) => (value === undefined || value === null ? '' : String(Number((value / (field.scale ?? 1)).toFixed(2))));

export function toDistributedDraft(distributed) {
  return {
    Seeds: (distributed?.Seeds ?? []).join('\n'),
    RunBackgroundJobs: distributed?.RunBackgroundJobs ?? true,
    ...Object.fromEntries(DISTRIBUTED_FIELDS.map((field) => [field.name, toForm(field, distributed?.[field.name])])),
  };
}

const seedList = (text) => text.split(/[\n,]/).map((seed) => seed.trim()).filter(Boolean);

/** Errors by field: `{ [field]: [key, values] }`. */
export function validateDistributedDraft(distributed, draft, options) {
  const errors = {};
  for (const field of fieldsOf(distributed, options)) {
    // Each storage node keeps its own value.
    if (field.isForStorageNodes && draft[field.name] === '' && distributed[field.name] === null) continue;
    const value = draft[field.name] === '' ? NaN : Number(draft[field.name]);
    if (!(value >= field.min && value <= field.max) || (!field.scale && !Number.isInteger(value))) {
      errors[field.name] = ['settings.distributedError.range', { min: field.min, max: field.max }];
    }
  }
  if (distributedShape(distributed) === 'ScaleOut') {
    if (seedList(draft.Seeds).length === 0) errors.Seeds = ['settings.distributedError.seedsEmpty'];
    if (!errors.StorageNodeDownAfterSeconds && Number(draft.StorageNodeDownAfterSeconds) <= Number(draft.StorageNodeSuspectAfterSeconds)) {
      errors.StorageNodeDownAfterSeconds = ['settings.distributedError.order'];
    }
  }
  return errors;
}

/** Only what differs from the loaded settings, named as `PUT /v1.0/admin/settings` takes it. */
export function distributedUpdate(distributed, draft, options) {
  const before = toDistributedDraft(distributed);
  const update = {};
  for (const field of fieldsOf(distributed, options)) {
    if (draft[field.name] !== before[field.name]) update[`Distributed${field.name}`] = Math.round(Number(draft[field.name]) * (field.scale ?? 1));
  }
  if (draft.RunBackgroundJobs !== before.RunBackgroundJobs) update.DistributedRunBackgroundJobs = draft.RunBackgroundJobs;
  const seeds = seedList(draft.Seeds);
  if (distributedShape(distributed) === 'ScaleOut' && seeds.join('\n') !== before.Seeds) update.DistributedSeeds = seeds;
  return update;
}

/** The controllers whose own settings are not those of the one that answered: `[{ member, names }]`. */
export function differingControllers(distributed, id, controllers = []) {
  return controllers
    .filter((member) => member.Id !== id)
    .map((member) => {
      const theirs = member.Controller?.StorageSettings ?? {};
      return { member, names: fieldsOf(distributed).map((field) => field.name).filter((name) => theirs[name] !== undefined && theirs[name] !== distributed[name]) };
    })
    .filter(({ names }) => names.length > 0);
}
