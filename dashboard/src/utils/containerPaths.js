/** Where a container's pages are: `/data/containers/:container`. Warden's copy has its own prefix. */
export const CONTAINERS_PATH = '/data/containers';

export function containerPath(container) {
  return `${CONTAINERS_PATH}/${encodeURIComponent(container)}`;
}
