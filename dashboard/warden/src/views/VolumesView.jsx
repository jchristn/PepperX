/** Every disk that holds data, fullest first: where space runs out and which disk fails. */

import React, { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useListState from '@hooks/useListState.js';
import useLive from '@hooks/useLive.js';
import { Field, FilterActions, FilterGrid } from '@components/FilterBar.jsx';
import { JsonViewerModal } from '@components/JsonViewer.jsx';
import { Card } from '@components/PageHeader.jsx';
import StorageActionDialog, { freeBytesElsewhere } from '@components/storage/StorageActionDialog.jsx';
import StoragePage from '@components/storage/StoragePage.jsx';
import VolumesTable from '@components/storage/VolumesTable.jsx';
import { allNodes, allVolumes, byId, openJobs, orElse } from '@components/storage/loaders.js';
import { VOLUME_HEALTH, VOLUME_STATES, nodeLabels } from '@utils/storage.js';
import { focusIfLost } from './ClusterView.jsx';

const HEADING = 'volumes-heading';
const NO_FILTERS = { state: '', health: '', node: '', minFill: '' };

export default function VolumesView() {
  const { t } = useTranslation();
  const { client, mode } = useApp();
  const list = useListState('storage.volumes', Object.keys(NO_FILTERS));
  const [draft, setDraft] = useState(list.filters);
  const [target, setTarget] = useState(null);
  const [json, setJson] = useState(null);
  const paused = Boolean(target || json);

  useEffect(() => setDraft(list.filters), [list.filterKey]); // eslint-disable-line react-hooks/exhaustive-deps

  const live = useLive(
    async () => {
      const { state, health, node, minFill } = list.filters;
      const [page, nodes, volumes, jobs] = await Promise.all([
        client.storageVolumes({ ...list.query, fullestFirst: true, state, health, storageNodeId: node, minFillPercent: minFill }),
        allNodes(client),
        allVolumes(client),
        orElse(openJobs(client), []),
      ]);
      return { page, nodes, volumes, jobs };
    },
    [client, list.pageKey, list.filterKey],
    { paused, isBusy: (data) => data.volumes.some((volume) => volume.State === 'Draining') },
  );

  const nodes = useMemo(() => live.data?.nodes ?? [], [live.data]);
  const labels = useMemo(() => nodeLabels(nodes), [nodes]);
  const nodesById = useMemo(() => byId(nodes), [nodes]);
  const volumes = live.data?.volumes ?? [];
  const select = (name, label, options) => (
    <Field id={`volumes-${name}`} label={label}>
      <select id={`volumes-${name}`} value={draft[name]} onChange={(event) => setDraft({ ...draft, [name]: event.target.value })}>
        <option value="">{t('cluster.all')}</option>
        {options.map(([value, text]) => (
          <option key={value} value={value}>
            {text}
          </option>
        ))}
      </select>
    </Field>
  );

  return (
    <StoragePage title={t('storage.volumes.title')} subtitle={t('storage.volumes.subtitle')} live={live} storageKey="storage.volumes" paused={paused}>
      <Card title={t('storage.volumes.title')} titleId={HEADING}>
        <form
          className="card-padded storage-filters"
          onSubmit={(event) => {
            event.preventDefault();
            list.setFilters(draft);
          }}
        >
          <FilterGrid>
            {select('state', t('cluster.filterState'), VOLUME_STATES.map((state) => [state, t(`storage.volumeState.${state}`)]))}
            {select('health', t('storage.volumes.health'), VOLUME_HEALTH.map((health) => [health, t(`storage.volumeHealth.${health}`)]))}
            {select('node', t('cluster.columns.storageNode'), nodes.map((node) => [node.Id, labels.get(node.Id)]))}
            <Field id="volumes-minFill" label={`${t('storage.volumes.minFill')} (%)`}>
              <input
                id="volumes-minFill"
                type="number"
                min="0"
                max="100"
                value={draft.minFill}
                onChange={(event) => setDraft({ ...draft, minFill: event.target.value })}
              />
            </Field>
          </FilterGrid>
          <FilterActions onApply={() => list.setFilters(draft)} onClear={() => list.setFilters(NO_FILTERS)} />
        </form>
        <VolumesTable
          list={list}
          page={live.data?.page ?? { items: [], totalCount: 0 }}
          nodes={nodesById}
          hostOf={(id) => labels.get(id) ?? id}
          volumeCount={volumes.length}
          jobs={live.data?.jobs}
          readOnly={mode === 'Memory'}
          onAction={(action, record) =>
            setTarget({ action, kind: 'volumes', record, node: nodesById.get(record.StorageNodeId), freeElsewhere: freeBytesElsewhere(volumes, record.Id) })
          }
          onJson={setJson}
        />
      </Card>
      <StorageActionDialog
        target={target}
        hostOf={(node) => labels.get(node.Id) ?? node.Id}
        onClose={() => setTarget(null)}
        onDone={async () => {
          await live.reload();
          focusIfLost(HEADING);
        }}
      />
      <JsonViewerModal open={Boolean(json)} onClose={() => setJson(null)} type={t('storage.volumes.volume')} id={json?.Id} value={json} />
    </StoragePage>
  );
}
