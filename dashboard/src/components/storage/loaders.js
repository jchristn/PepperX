/** Requests that several Cluster and Storage pages make, so that they agree on what "all" means. */

/** The most entries one answer carries. Names and totals come from lists of this size. */
const ALL = 1000;

/** The value of a promise, or a fallback when it fails: for a part of a page that may be missing. */
export function orElse(promise, fallback = null) {
  return promise.catch(() => fallback);
}

/** A part of a page that reports its own failure: `{ value }` or `{ error }`. */
export function part(promise) {
  return promise.then(
    (value) => ({ value }),
    (error) => ({ error }),
  );
}

export async function allNodes(client) {
  return (await client.storageNodes({ pageSize: ALL })).items;
}

/** Storage nodes that are gone for good. The lists leave them out, but old jobs still name them. */
export async function retiredNodes(client) {
  return (await client.storageNodes({ pageSize: ALL, state: 'Retired' })).items;
}

export async function allVolumes(client, filters = {}) {
  return (await client.storageVolumes({ pageSize: ALL, ...filters })).items;
}

export async function allPolicies(client) {
  return (await client.protectionPolicies({ pageSize: ALL, ordering: 'KeyAscending' })).items;
}

export async function allControllers(client) {
  return (await client.clusterMembers({ pageSize: ALL, role: 'Controller' })).items;
}

/** Jobs that are running or wait for their turn. */
export async function openJobs(client) {
  const pages = await Promise.all(['Running', 'Queued'].map((state) => client.storageJobs({ pageSize: ALL, state })));
  return pages.flatMap((page) => page.items);
}

export function byId(items) {
  return new Map(items.map((item) => [item.Id, item]));
}
