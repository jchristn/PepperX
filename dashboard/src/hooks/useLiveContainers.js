/**
 * Which of the named containers still exist. A snapshot outlives its container, and only the container's own route says
 * whether it is gone (404) or another one has the name now (another ID).
 *
 * Answers a function: `known(name)` is `{ exists: true, id }`, `{ exists: false }`, or undefined while it is not known
 * (still asking, or the question failed). `revision` asks again when it changes.
 */

import { useCallback, useEffect, useState } from 'react';

import { useApp } from '@context/AppContext.jsx';

const SEPARATOR = '\n';

export default function useLiveContainers(names, revision = 0) {
  const { client } = useApp();
  const [known, setKnown] = useState(() => new Map());
  const wanted = [...new Set(names.filter(Boolean))].sort().join(SEPARATOR);

  useEffect(() => {
    if (!client || !wanted) return undefined;
    let isCurrent = true;
    void Promise.all(
      wanted.split(SEPARATOR).map((name) =>
        client.readContainer(name).then(
          (container) => [name, { exists: true, id: container?.Id }],
          (error) => [name, error.status === 404 ? { exists: false } : undefined],
        ),
      ),
    ).then((entries) => {
      if (isCurrent) setKnown(new Map(entries));
    });
    return () => {
      isCurrent = false;
    };
  }, [client, wanted, revision]);

  return useCallback((name) => known.get(name), [known]);
}
