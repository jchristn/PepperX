/**
 * Identical denials on the Audit page (FP29.3). A client retries what was refused, so one attempt can leave many records.
 * They are grouped for the view only: every record stays stored, listed by the API, and counted by the paging.
 */

/** How close in time to the first record of a group the others are. */
export const GROUP_MS = 10_000;

/** What makes two denials identical: everything but when, and in which request, they happened. */
const SAME = [
  'tenantId', 'principalType', 'principalId', 'sessionId', 'authScheme', 'protocol', 'requestType', 'httpMethod', 'urlPath', 'resourceType',
  'resourceId', 'requiredPermission', 'authorizationResult', 'denialReason', 'statusCode', 'sourceIp', 'details',
];

// Warden itself folds denials that come faster than it records them into one record, whose reason ends in their number.
const FOLDED = / \((\d+) times, last at [^)]+\)$/;

/** How many denials a record stands for. */
export function denialCount(record) {
  return Number(FOLDED.exec(record.denialReason ?? '')?.[1] ?? 1);
}

/**
 * The records of one page as groups, each at the place of its first record. Anything but a denial is alone.
 * @param {object[]} records In the order of the page, by time.
 * @returns {object[][]}
 */
export function groupDenials(records) {
  const groups = [];
  const open = new Map();
  for (const record of records) {
    if (record.eventType !== 'authorizationDenied') {
      groups.push([record]);
      continue;
    }
    const key = JSON.stringify(SAME.map((name) => (name === 'denialReason' ? (record[name] ?? '').replace(FOLDED, '') : (record[name] ?? null))));
    const group = open.get(key);
    if (group && Math.abs(Date.parse(group[0].createdUtc) - Date.parse(record.createdUtc)) <= GROUP_MS) {
      group.push(record);
    } else {
      const next = [record];
      open.set(key, next);
      groups.push(next);
    }
  }
  return groups;
}
