/**
 * The Settings S3 fields (S3_IMPROVEMENTS_PLAN.md S23.4): how each maps onto the settings response's `S3` block and
 * the partial update, whether it applies live, and validation that matches the server's.
 *
 * Live or restart mirrors `SettingsUpdateService.Classify`: base domains are read when the S3 listener is wired, so
 * they apply at the next start; the default checksum, chunk-signature verification, the encryption attestation, and
 * the user metadata limit are read on every request.
 */

/** `S3.DefaultChecksumAlgorithm` choices (D6). */
export const DEFAULT_CHECKSUM_CHOICES = ['Crc64Nvme', 'None'];

/** `Storage.MaxUserMetadataBytes` bounds. */
export const MAX_USER_METADATA_BYTES_LIMIT = 8192;

/** Each editable field: the draft name, the update property, its kind, and whether it applies live. */
export const S3_FIELDS = [
  { name: 'BaseDomains', update: 'S3BaseDomains', kind: 'domains', live: false },
  { name: 'DefaultChecksumAlgorithm', update: 'S3DefaultChecksumAlgorithm', kind: 'choice', live: true },
  { name: 'VerifyChunkSignatures', update: 'S3VerifyChunkSignatures', kind: 'bool', live: true },
  { name: 'AttestEncryptionAtRest', update: 'S3AttestEncryptionAtRest', kind: 'bool', live: true },
  { name: 'MaxUserMetadataBytes', update: 'MaxUserMetadataBytes', kind: 'integer', min: 0, max: MAX_USER_METADATA_BYTES_LIMIT, live: true },
];

/**
 * `S3VirtualHost.Normalize`: trimmed, lowercased, a leading `*.` or `.` and a trailing `.` dropped.
 */
export function normalizeBaseDomain(domain) {
  let value = String(domain ?? '').trim().toLowerCase();
  if (!value) return '';
  if (value.startsWith('*.')) value = value.slice(2);
  return value.replace(/^\.+/, '').replace(/\.+$/, '');
}

// .NET's IPAddress.TryParse takes any all-numeric dotted form ("10.0.0.1", "10.1", "167772161") as an address.
const IPV4 = /^\d+(\.\d+)*$/;

function isHostname(domain) {
  return domain.split('.').every((label) => label.length > 0 && label.length <= 63 && /^[a-z0-9-]+$/.test(label) && !label.startsWith('-') && !label.endsWith('-'));
}

/** `S3VirtualHost.Validate` for one entry: a domain name, with no scheme, port, path, wildcard inside, or IP address. */
export function isValidBaseDomain(raw) {
  const domain = normalizeBaseDomain(raw);
  return domain.length > 0 && domain.length <= 253 && isHostname(domain) && !IPV4.test(domain) && !domain.includes(':');
}

/** The draft's base domain text (one per line, or comma separated) as a list, normalized, blanks and repeats dropped. */
export function parseBaseDomains(text) {
  const result = [];
  for (const entry of String(text ?? '').split(/[\n,]/)) {
    const domain = normalizeBaseDomain(entry);
    if (domain && !result.includes(domain)) result.push(domain);
  }
  return result;
}

/** Form state from a settings response; null when the node reports no `S3` block (an older build). */
export function toS3Draft(settings) {
  const s3 = settings?.S3;
  if (!s3) return null;
  return {
    BaseDomains: (s3.BaseDomains ?? []).join('\n'),
    DefaultChecksumAlgorithm: s3.DefaultChecksumAlgorithm ?? 'Crc64Nvme',
    VerifyChunkSignatures: Boolean(s3.VerifyChunkSignatures),
    AttestEncryptionAtRest: Boolean(s3.AttestEncryptionAtRest),
    MaxUserMetadataBytes: s3.MaxUserMetadataBytes === undefined || s3.MaxUserMetadataBytes === null ? '' : String(s3.MaxUserMetadataBytes),
  };
}

/** Validate the draft: `{ [field]: { code, params } }` for each invalid field. */
export function validateS3Draft(draft) {
  const errors = {};
  if (!draft) return errors;
  const bad = String(draft.BaseDomains ?? '')
    .split(/[\n,]/)
    .map((entry) => entry.trim())
    .filter((entry) => entry && !isValidBaseDomain(entry));
  if (bad.length) errors.BaseDomains = { code: 'settings.s3Errors.domain', params: { domain: bad[0] } };
  if (!DEFAULT_CHECKSUM_CHOICES.includes(draft.DefaultChecksumAlgorithm)) errors.DefaultChecksumAlgorithm = { code: 'settings.s3Errors.checksum' };
  const text = String(draft.MaxUserMetadataBytes ?? '').trim();
  const number = Number(text);
  if (text === '' || !Number.isInteger(number)) errors.MaxUserMetadataBytes = { code: 'settings.storageErrors.integer' };
  else if (number < 0) errors.MaxUserMetadataBytes = { code: 'settings.storageErrors.min', params: { min: 0 } };
  else if (number > MAX_USER_METADATA_BYTES_LIMIT) errors.MaxUserMetadataBytes = { code: 'settings.storageErrors.max', params: { max: MAX_USER_METADATA_BYTES_LIMIT } };
  return errors;
}

/** The partial update for what changed, so the server's live and restart lists describe exactly this edit. */
export function s3Update(settings, draft) {
  const original = toS3Draft(settings);
  const update = {};
  if (!original || !draft) return update;
  const beforeDomains = parseBaseDomains(original.BaseDomains);
  const afterDomains = parseBaseDomains(draft.BaseDomains);
  if (beforeDomains.join('\n') !== afterDomains.join('\n')) update.S3BaseDomains = afterDomains;
  if (draft.DefaultChecksumAlgorithm !== original.DefaultChecksumAlgorithm) update.S3DefaultChecksumAlgorithm = draft.DefaultChecksumAlgorithm;
  if (draft.VerifyChunkSignatures !== original.VerifyChunkSignatures) update.S3VerifyChunkSignatures = draft.VerifyChunkSignatures;
  if (draft.AttestEncryptionAtRest !== original.AttestEncryptionAtRest) update.S3AttestEncryptionAtRest = draft.AttestEncryptionAtRest;
  if (String(draft.MaxUserMetadataBytes).trim() !== original.MaxUserMetadataBytes) update.MaxUserMetadataBytes = Number(draft.MaxUserMetadataBytes);
  return update;
}
