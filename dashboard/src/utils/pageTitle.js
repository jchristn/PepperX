/**
 * Browser tab titles: "PepperX | Home", "PepperX | Containers", and so on. The product name comes first, so tabs of
 * several PepperX pages line up, and the page is the sidebar entry or, in a section, its tab. The Warden dashboard
 * follows the same pattern with "PepperX Warden" (`warden.app.pageTitle`). The pages of one container name it: "PepperX |
 * Snapshots of orders". A snapshot's page starts with that and adds the snapshot's name once it is read.
 */

import { SECTIONS } from './navigation.js';

export const PRODUCT_NAME = 'PepperX';

const TOP_LEVEL = [
  ['/explorer', 'nav.explorer'],
  ['/analytics', 'nav.analytics'],
  ['/requests', 'nav.analytics'],
  ['/cluster', 'nav.cluster'],
  ['/connect', 'connect.connect'],
];

/** The translation key of the page at `pathname`, or null for none. */
export function pageLabelKey(pathname) {
  const path = String(pathname || '/').replace(/\/+$/, '') || '/';
  if (path === '/') return 'nav.home';
  for (const section of Object.values(SECTIONS)) {
    if (path === section.path || path.startsWith(`${section.path}/`)) {
      const tabId = path.slice(section.path.length + 1).split('/')[0];
      const tab = section.tabs.find((entry) => entry.id === tabId);
      return tab ? tab.labelKey : section.labelKey;
    }
  }
  const match = TOP_LEVEL.find(([prefix]) => path === prefix || path.startsWith(`${prefix}/`));
  return match ? match[1] : null;
}

/** The title of each page of one container (`/data/containers/<name>[/<page>]`). */
const CONTAINER_PAGES = {
  '': 'objects.title',
  snapshots: 'snapshots.containerTitle',
  lineage: 'snapshots.lineageTitle',
  'key-renames': 'keyRenames.containerTitle',
};

/** What the page at `pathname` is called, or null. */
export function pageLabel(t, pathname) {
  const match = /^\/data\/containers\/([^/]+)(?:\/([^/]+))?/.exec(String(pathname || ''));
  const containerKey = match ? CONTAINER_PAGES[match[2] ?? ''] : null;
  if (containerKey) {
    let container = match[1];
    try {
      container = decodeURIComponent(container);
    } catch {
      // Not an encoded name: show it as it is.
    }
    return t(containerKey, { container });
  }
  const key = pageLabelKey(pathname);
  return key ? t(key) : null;
}

/** "PepperX | <page>", or the product name alone. */
export function formatPageTitle(page) {
  return page ? `${PRODUCT_NAME} | ${page}` : PRODUCT_NAME;
}
