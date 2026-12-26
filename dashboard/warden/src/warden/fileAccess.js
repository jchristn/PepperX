/**
 * What a tenant offers of one container over NFS and SMB (FP29.2): `{ nfs, smb, readOnly }` in its registry entry. A container
 * in the data plane has its registry entry's ID.
 */

import { useContext, useEffect, useState } from 'react';

import AppContext from '@context/AppContext.jsx';

/** How long a typed container name must stay the same before it is looked up. */
const TYPING_MS = 300;

/** The `file-access` body to send: only what changed. */
export function fileAccessChanges(original, draft) {
  return Object.fromEntries(['nfs', 'smb', 'readOnly'].filter((key) => draft[key] !== original[key]).map((key) => [key, draft[key]]));
}

/** Whether a container is not offered over `nfs` or `smb`. False while that is not known. */
export function isWithdrawn(access, protocol) {
  return access?.[protocol] === false;
}

/**
 * The file access of the container with a name, or null while it is not known: nothing is typed, there is no such container,
 * or the caller may not read it.
 */
export function useFileAccess(api, tenantId, name) {
  const client = useContext(AppContext)?.client;
  const [found, setFound] = useState({ name: null, access: null });

  useEffect(() => {
    if (!client || !tenantId || !name) return undefined;
    let cancelled = false;
    const timer = setTimeout(async () => {
      try {
        const container = await client.readContainer(name);
        const entry = await api.collection('registry', tenantId).read(container.Id);
        if (!cancelled) setFound({ name, access: entry.fileAccess ?? null });
      } catch {
        if (!cancelled) setFound({ name, access: null });
      }
    }, TYPING_MS);
    return () => {
      cancelled = true;
      clearTimeout(timer);
    };
  }, [api, client, tenantId, name]);

  return found.name === name ? found.access : null;
}

/**
 * The file access of the listed containers, by container ID. The tenant's registry answers in pages; a caller whose rights are
 * for single containers may not list it, and reads each entry. What cannot be read is left out.
 * @param {{Id: string}[]} containers
 */
export async function fileAccessOf(api, tenantId, containers) {
  const wanted = new Set(containers.map((container) => container.Id));
  const registry = api.collection('registry', tenantId);
  const found = {};
  const keep = (entry) => {
    if (wanted.delete(entry?.id) && entry.fileAccess) found[entry.id] = entry.fileAccess;
  };
  try {
    for (let page = 1; wanted.size > 0; page += 1) {
      const { items, totalRecords } = await registry.list({ page, pageSize: 1000, ordering: 'NameAscending' });
      items.forEach(keep);
      if (items.length === 0 || page * 1000 >= totalRecords) break;
    }
  } catch {
    const entries = await Promise.allSettled([...wanted].map((id) => registry.read(id)));
    entries.forEach((entry) => keep(entry.value));
  }
  return found;
}
