/**
 * Sections: one sidebar entry each, with the related pages as tabs inside it (the pattern Armada and Pneuma use to
 * keep their navigation short). Each tab has its own URL (`/data/objects`, `/node/settings`), so back, forward, and
 * bookmarks land on the tab; the section's own URL opens its first tab.
 *
 * The pages lived at the top level before (`/containers`, `/capacity`, ...). `LEGACY_PATHS` maps each old path to
 * its tab, and the router redirects them, keeping the query string and the hash.
 */

export const SECTIONS = {
  storage: {
    id: 'storage',
    path: '/storage',
    labelKey: 'nav.storage',
    // These pages never lived at the top level, so they have no old paths to redirect.
    legacy: false,
    tabs: [
      { id: 'overview', labelKey: 'nav.storageOverview' },
      { id: 'volumes', labelKey: 'nav.storageVolumes' },
      { id: 'policies', labelKey: 'nav.storagePolicies' },
      { id: 'jobs', labelKey: 'nav.storageJobs' },
      { id: 'rebalance', labelKey: 'nav.storageRebalance' },
    ],
  },
  data: {
    id: 'data',
    path: '/data',
    labelKey: 'nav.data',
    tabs: [
      { id: 'containers', labelKey: 'nav.containers' },
      { id: 'objects', labelKey: 'nav.objects' },
      { id: 'uploads', labelKey: 'nav.uploads' },
      { id: 'search', labelKey: 'nav.search' },
      { id: 'query', labelKey: 'nav.query' },
      { id: 'backups', labelKey: 'nav.backups' },
      { id: 'snapshots', labelKey: 'nav.snapshots' },
    ],
  },
  files: {
    id: 'files',
    path: '/files',
    labelKey: 'nav.files',
    // New in 0.7.0; nothing to redirect from the top level.
    legacy: false,
    // design/files/UX.md U3: NFS exports, SMB shares, SMB accounts, Renamed keys. Each is added here when its page is
    // built, so the strip never offers a page that does not exist yet; NFS exports go first, before SMB shares.
    tabs: [
      { id: 'shares', labelKey: 'nav.filesShares' },
      { id: 'accounts', labelKey: 'nav.filesAccounts' },
      { id: 'key-renames', labelKey: 'nav.filesKeyRenames' },
    ],
  },
  node: {
    id: 'node',
    path: '/node',
    labelKey: 'nav.node',
    tabs: [
      { id: 'capacity', labelKey: 'nav.capacity' },
      { id: 'clients', labelKey: 'nav.clients' },
      { id: 'settings', labelKey: 'nav.settings' },
    ],
  },
};

/** The URL of one tab: `tabPath('data', 'objects')` is `/data/objects`. */
export function tabPath(sectionId, tabId) {
  return `${SECTIONS[sectionId].path}/${tabId}`;
}

/** Old top-level page paths and the tab each one moved to. */
export const LEGACY_PATHS = Object.fromEntries(
  Object.values(SECTIONS)
    .filter((section) => section.legacy !== false)
    .flatMap((section) => section.tabs.map((tab) => [`/${tab.id}`, `${section.path}/${tab.id}`])),
);
