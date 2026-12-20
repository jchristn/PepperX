/** Storage nodes by zone and rack, as nested lists: where copies can be, and what is missing. */

import React from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { fillPercent } from '@utils/storage.js';
import { FillMeter, StateBadge } from './Meters.jsx';

/** The most tiles that still read as a map. */
export const MAX_TILES = 60;

const SEVERITY = ['Down', 'Suspect', 'Draining', 'Drained', 'Healthy'];

function groupBy(items, keyOf) {
  const groups = new Map();
  for (const item of items) groups.set(keyOf(item), [...(groups.get(keyOf(item)) ?? []), item]);
  return [...groups].sort(([a], [b]) => a.localeCompare(b));
}

function Tiles({ nodes, labelOf }) {
  return (
    <ul className="topology-nodes">
      {nodes.map((node) => (
        <li key={node.Id} className="topology-node">
          <span className="topology-node-head">
            <Link to={`/cluster/storage-nodes/${encodeURIComponent(node.Id)}`}>{labelOf(node)}</Link>
            <StateBadge group="nodeState" value={node.State} />
          </span>
          <FillMeter name={labelOf(node)} percent={fillPercent(node)} wide />
        </li>
      ))}
    </ul>
  );
}

export default function TopologyMap({ nodes, labelOf }) {
  const { t } = useTranslation();
  const shown = [...nodes].sort((a, b) => SEVERITY.indexOf(a.State) - SEVERITY.indexOf(b.State)).slice(0, MAX_TILES);
  const byName = (list) => [...list].sort((a, b) => labelOf(a).localeCompare(labelOf(b)));
  const zones = groupBy(shown, (node) => node.FailureDomain?.Zone ?? '');
  const hasZones = zones.some(([zone]) => zone && zone !== 'default');
  const hasRacks = shown.some((node) => node.FailureDomain?.Rack && node.FailureDomain.Rack !== 'default');
  return (
    <div className="card-padded">
      <ul className={`topology${hasZones ? '' : ' is-flat'}`}>
        {zones.map(([zone, members]) => (
          <li key={zone} className="topology-zone">
            {hasZones ? <h3>{zone && zone !== 'default' ? t('storage.overview.zone', { zone }) : t('storage.overview.noZone')}</h3> : null}
            {hasRacks ? (
              groupBy(members, (node) => node.FailureDomain?.Rack ?? '').map(([rack, rackNodes]) => (
                <div key={rack}>
                  <h4>{t('storage.overview.rack', { rack })}</h4>
                  <Tiles nodes={byName(rackNodes)} labelOf={labelOf} />
                </div>
              ))
            ) : (
              <Tiles nodes={byName(members)} labelOf={labelOf} />
            )}
          </li>
        ))}
      </ul>
      {nodes.length > MAX_TILES ? (
        <p>
          <Link to="/cluster">{t('storage.overview.showAll')}</Link>
        </p>
      ) : null}
    </div>
  );
}
