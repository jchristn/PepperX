/**
 * Settings with one value for the whole cluster (`PUT /v1.0/admin/settings?scope=cluster`): what each is called in the
 * reader's language, what this controller has for it, and what became of a change on the controllers.
 *
 * The API names settings in the flat spelling of `PUT /v1.0/admin/settings` (`DistributedRepairConcurrency`).
 */

import { SMB_FIELDS } from './smbSettings.js';
import { SNAPSHOT_FIELDS } from './snapshotSettings.js';
import { DISTRIBUTED_FIELDS, distributedShape } from './distributedSettings.js';
import { SCRIPTING_FIELDS } from './scripts.js';
import { STORAGE_FIELDS } from './storageSettings.js';

/** The fields of the "Edit settings" card, with their labels. */
export const GENERAL_FIELDS = {
  LogMinimumSeverity: 'settings.logSeverity',
  DeleteCoordinationMode: 'settings.deleteMode',
  VerifyChecksumOnRead: 'settings.verifyChecksum',
  RequestHistoryEnabled: 'settings.requestHistoryEnabled',
  RequestHistoryRetentionDays: 'settings.retentionDays',
  RequestHistoryMaxRequestBodyBytes: 'settings.maxRequestBody',
  RequestHistoryMaxResponseBodyBytes: 'settings.maxResponseBody',
};

/** Separate storage nodes get these two, and no other setting. */
export const SCRUB_SETTINGS = ['DistributedScrubIntervalHours', 'DistributedScrubBytesPerSecond'];

const S3_FIELDS = ['BaseDomains', 'DefaultChecksumAlgorithm', 'VerifyChunkSignatures', 'AttestEncryptionAtRest', 'MaxUserMetadataBytes'];

const ANALYTICS_FIELDS = [
  'Enabled', 'CaptureKeys', 'CaptureClients', 'FlushIntervalSeconds', 'SampleIntervalSeconds', 'MinuteRetentionHours', 'QuarterHourRetentionDays', 'HourRetentionDays',
  'SixHourRetentionDays', 'SlowRequestThresholdMs', 'SlowRequestMaxPerMinute', 'SlowRequestRetentionDays', 'KeySampleRate', 'TopKeysPerContainer',
];

/** Every setting that a form has: `{ name, labelKey, read(settings), scale }`, by the card that it is on. */
const GROUPS = [
  { titleKey: 'settings.storageSection', settings: STORAGE_FIELDS.map((field) => ({ name: field.name, labelKey: `settings.storageField.${field.name}`, read: field.read })) },
  {
    titleKey: 'settings.distributed',
    settings: ['Seeds', 'RunBackgroundJobs', ...DISTRIBUTED_FIELDS.map((field) => field.name)].map((name) => ({
      name: `Distributed${name}`,
      labelKey: `settings.distributedField.${name}`,
      // Separate storage nodes check their data at their own pace, which this controller does not know.
      read: (settings) => (SCRUB_SETTINGS.includes(`Distributed${name}`) && distributedShape(settings?.Distributed) === 'ScaleOut' ? undefined : settings?.Distributed?.[name]),
      scale: DISTRIBUTED_FIELDS.find((field) => field.name === name)?.scale,
    })),
  },
  {
    titleKey: 'settings.s3Section',
    settings: S3_FIELDS.map((name) => ({ name: name === 'MaxUserMetadataBytes' ? name : `S3${name}`, labelKey: `settings.s3Field.${name}`, read: (settings) => settings?.S3?.[name] })),
  },
  { titleKey: 'fileSettings.smbTitle', settings: SMB_FIELDS.map(({ name, update }) => ({ name: update, labelKey: `fileSettings.smbField.${name}`, read: (settings) => settings?.Smb?.[name] })) },
  { titleKey: 'settings.scriptingSection', settings: SCRIPTING_FIELDS.map(({ name }) => ({ name: `Scripting${name}`, labelKey: `settings.scriptingField.${name}`, read: (settings) => settings?.Scripting?.[name] })) },
  { titleKey: 'settings.snapshotsSection', settings: SNAPSHOT_FIELDS.map(({ name }) => ({ name: `Snapshots${name}`, labelKey: `settings.snapshotsField.${name}`, read: (settings) => settings?.Snapshots?.[name] })) },
  { titleKey: 'analytics.settings.title', settings: ANALYTICS_FIELDS.map((name) => ({ name: `Analytics${name}`, labelKey: `analytics.settings.field.${name}`, read: (settings) => settings?.Analytics?.[name] })) },
  { titleKey: 'settings.editable', settings: Object.entries(GENERAL_FIELDS).map(([name, labelKey]) => ({ name, labelKey, read: (settings) => settings?.[name] })) },
];

const BY_NAME = new Map(GROUPS.flatMap((group) => group.settings).map((setting) => [setting.name, setting]));

/** What the form calls a setting. One that has no form goes by its name in the API. */
export function settingLabel(t, name) {
  const key = BY_NAME.get(name)?.labelKey;
  return key ? t(key) : name;
}

/** A value as the form shows it, in the units that the label names. */
export function settingValue(t, formatters, name, value) {
  if (value === true) return t('common.yes');
  if (value === false) return t('common.no');
  if (typeof value === 'number') return formatters.number(value / (BY_NAME.get(name)?.scale ?? 1));
  if (Array.isArray(value)) return value.join(', ') || t('common.none');
  return String(value ?? '') || t('common.none');
}

/** The settings that this controller could hand to all: those it has a value for, without the ones that are set already. */
export function settingsToShare(settings, cluster) {
  return GROUPS.map(({ titleKey, settings: all }) => ({
    titleKey,
    settings: all
      .map((setting) => ({ ...setting, value: setting.read(settings) }))
      .filter(({ name, value }) => value !== undefined && value !== null && !(name in (cluster?.Settings ?? {}))),
  })).filter((group) => group.settings.length > 0);
}

/** The draft of a form with the saved value wherever a field cannot be edited, so that it neither shows nor sends another. */
export function withSavedWhere(isLocked, draft, saved) {
  if (!draft || !saved) return draft;
  return Object.fromEntries(Object.entries(draft).map(([name, value]) => [name, isLocked(name) ? saved[name] : value]));
}

/** The members of `update` that differ from `before`. */
export function changedOnly(before, update) {
  return Object.fromEntries(Object.entries(update).filter(([name, value]) => value !== before[name]));
}

/** Two processes on one machine have the same host name. */
export function memberName({ Hostname, NodeId, StorageNodeId }) {
  const id = NodeId ?? StorageNodeId;
  return Hostname ? `${Hostname} (${id})` : id;
}

const IN_PROCESS_SCRUB = 'Storage.Distributed.InProcessStorageNode.Scrub.';

/**
 * The answer of the API without restarts that change nothing. A controller with separate storage nodes says that it needs
 * one for the interval and speed of the integrity check, but it checks no data itself, and they use both at once.
 */
export function withUsefulRestarts(cluster) {
  const clean = (member) => ({ ...member, RestartRequired: (member.RestartRequired ?? []).filter((path) => !path.startsWith(IN_PROCESS_SCRUB)) });
  return { ...cluster, Controllers: cluster.Controllers.map(clean) };
}

/**
 * What became of a change: who does not use it (`behind`) and who uses some of it only after a restart (`waiting`). Storage
 * nodes count only when `names` has a setting that they get. `restarts` are the paths of this change that need a restart;
 * what still waits from an earlier change is not its result.
 */
export function clusterOutcome(cluster, { names = [], restarts = [] }) {
  const members = [...(cluster?.Controllers ?? []), ...(names.some((name) => SCRUB_SETTINGS.includes(name)) ? cluster?.StorageNodes ?? [] : [])];
  return {
    controllers: cluster?.Controllers?.length ?? 0,
    behind: members.filter((member) => member.State !== 'Applied'),
    waiting: members
      .filter((member) => member.State === 'Applied')
      .map((member) => ({ ...member, RestartRequired: (member.RestartRequired ?? []).filter((path) => restarts.includes(path)) }))
      .filter((member) => member.RestartRequired.length > 0),
  };
}
