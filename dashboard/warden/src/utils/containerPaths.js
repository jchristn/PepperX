/**
 * Where a container's pages are: `/dashboard/data/containers/:container`. The node's `/data/...` redirects here, but a
 * redirect renders the page anew, which would end an upload and close a dialog.
 */
export const CONTAINERS_PATH = '/dashboard/data/containers';

export function containerPath(container) {
  return `${CONTAINERS_PATH}/${encodeURIComponent(container)}`;
}
