/**
 * Lua scripts over the command interface (`EVAL`, `FCALL`, and their read-only forms): the commands, the arguments a script call
 * takes, and the scripting settings of the node (`Resp.Scripting`).
 *
 * Live or restart mirrors `SettingsUpdateService.Classify`, as in `s3Settings.js`; the ranges are the server's, which checks again.
 */

const KIB = 1024;
const MIB = 1024 * KIB;
const GIB = 1024 * MIB;

/** Commands that run a script or a function. They take no key: the keys follow `numkeys` in the arguments. */
export const SCRIPT_COMMANDS = ['EVAL', 'EVAL_RO', 'EVALSHA', 'EVALSHA_RO', 'FCALL', 'FCALL_RO'];

/** Whether an error is a refused script: 400 from the node whose settings do not allow scripts here, or 403 from Warden. */
export function isScriptRefused(error, command) {
  return Boolean(error && (error.errorType === 'CommandNotAllowed' || error.status === 403) && SCRIPT_COMMANDS.includes(String(command ?? '').toUpperCase()));
}

/** Keys or arguments typed one per line. Lines are taken as they are, so a blank line between two others is an empty argument. */
export function linesToList(text) {
  const lines = String(text ?? '').replace(/\r\n?/g, '\n').split('\n');
  while (lines.length && lines[lines.length - 1] === '') lines.pop();
  return lines;
}

/** The command and arguments of a script or function call; `target` is the source or the function name. */
export function buildScriptCall({ kind, target, keys = '', args = '', readOnly = false }) {
  const keyList = linesToList(keys);
  return {
    command: `${kind === 'function' ? 'FCALL' : 'EVAL'}${readOnly ? '_RO' : ''}`,
    args: [target, keyList.length, ...keyList, ...linesToList(args)],
  };
}

/** Each editable field of the settings response's `Scripting` block; the update property is `Scripting` plus the name. */
export const SCRIPTING_FIELDS = [
  { name: 'Enabled', kind: 'bool', live: false },
  { name: 'AllowOnCommandInterface', kind: 'bool', live: true },
  { name: 'AllowOnMcp', kind: 'bool', live: true },
  { name: 'SharedPathEnabled', kind: 'bool', live: true },
  { name: 'MaxDurationMs', kind: 'integer', min: 0, max: 86400000, live: true },
  { name: 'BusyReplyThresholdMs', kind: 'integer', min: 0, max: 2147483647, live: true },
  { name: 'MaxConcurrent', kind: 'integer', min: 0, max: 4096, live: true },
  { name: 'MaxCommandsPerScript', kind: 'integer', min: 1, max: 2147483647, live: true },
  { name: 'MaxMemoryBytes', kind: 'integer', min: MIB, max: 16 * GIB, live: true },
  { name: 'MaxTotalMemoryBytes', kind: 'integer', min: MIB, max: 1024 * GIB, live: false },
  { name: 'MaxScriptBytes', kind: 'integer', min: KIB, max: 64 * MIB, live: true },
  { name: 'MaxReplyDepth', kind: 'integer', min: 1, max: 512, live: true },
  { name: 'MaxCachedScripts', kind: 'integer', min: 1, max: 100000, live: true },
  { name: 'MaxCacheBytes', kind: 'integer', min: MIB, max: 16 * GIB, live: true },
];

/** Form state from a settings response; null when the node reports no `Scripting` block (an older build). */
export function toScriptingDraft(settings) {
  const scripting = settings?.Scripting;
  if (!scripting) return null;
  return Object.fromEntries(
    SCRIPTING_FIELDS.map((field) => [field.name, field.kind === 'bool' ? Boolean(scripting[field.name]) : String(scripting[field.name] ?? '')]),
  );
}

/** Validate the draft: `{ [field]: { code, params } }` for each invalid field. */
export function validateScriptingDraft(draft) {
  const errors = {};
  if (!draft) return errors;
  for (const field of SCRIPTING_FIELDS) {
    if (field.kind === 'bool') continue;
    const text = String(draft[field.name] ?? '').trim();
    const number = Number(text);
    if (text === '' || !Number.isInteger(number)) errors[field.name] = { code: 'settings.storageErrors.integer' };
    else if (number < field.min) errors[field.name] = { code: 'settings.storageErrors.min', params: { min: field.min } };
    else if (number > field.max) errors[field.name] = { code: 'settings.storageErrors.max', params: { max: field.max } };
  }
  if (!errors.MaxTotalMemoryBytes && !errors.MaxMemoryBytes && Number(draft.MaxTotalMemoryBytes) < Number(draft.MaxMemoryBytes)) {
    errors.MaxTotalMemoryBytes = { code: 'settings.storageErrors.min', params: { min: Number(draft.MaxMemoryBytes) } };
  }
  if (!errors.MaxCacheBytes && !errors.MaxScriptBytes && Number(draft.MaxCacheBytes) < Number(draft.MaxScriptBytes)) {
    errors.MaxCacheBytes = { code: 'settings.storageErrors.min', params: { min: Number(draft.MaxScriptBytes) } };
  }
  return errors;
}

/** The partial update for what changed. */
export function scriptingUpdate(settings, draft) {
  const original = toScriptingDraft(settings);
  const update = {};
  if (!original || !draft) return update;
  for (const field of SCRIPTING_FIELDS) {
    const value = field.kind === 'bool' ? draft[field.name] : String(draft[field.name]).trim();
    if (value !== original[field.name]) update[`Scripting${field.name}`] = field.kind === 'bool' ? value : Number(value);
  }
  return update;
}
