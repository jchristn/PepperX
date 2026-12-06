/**
 * A collapsible JSON tree for JSON documents, with a copy button on every node that copies its JSONPath
 * (`$.store.book[0].title`), ready to paste into `JSON.GET` or `JSON.SET`.
 */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import CopyButton from '../CopyButton.jsx';
import { ChevronDownIcon, ChevronRightIcon } from '../Icons.jsx';

const IDENTIFIER = /^[A-Za-z_$][A-Za-z0-9_$]*$/;

/** The JSONPath of a child: dot notation for plain names, bracket notation otherwise. */
export function childPath(parent, key) {
  if (typeof key === 'number') return `${parent}[${key}]`;
  if (IDENTIFIER.test(key)) return `${parent}.${key}`;
  return `${parent}[${JSON.stringify(key)}]`;
}

function Scalar({ value }) {
  if (value === null) return <span className="json-null">null</span>;
  if (typeof value === 'string') return <span className="json-string">{JSON.stringify(value)}</span>;
  if (typeof value === 'number') return <span className="json-number">{String(value)}</span>;
  return <span className="json-boolean">{String(value)}</span>;
}

function Node({ name, value, path, depth }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(depth < 2);
  const container = value !== null && typeof value === 'object';
  const entries = container ? (Array.isArray(value) ? value.map((entry, index) => [index, entry]) : Object.entries(value)) : [];

  return (
    <li className="json-tree-node">
      <div className="json-tree-row">
        {container ? (
          <button
            type="button"
            className="json-tree-toggle"
            onClick={() => setOpen((previous) => !previous)}
            aria-expanded={open}
            aria-label={open ? t('viewer.collapse') : t('viewer.expand')}
          >
            {open ? <ChevronDownIcon size={12} /> : <ChevronRightIcon size={12} />}
          </button>
        ) : (
          <span className="json-tree-spacer" />
        )}
        {name !== null ? <span className="json-key">{typeof name === 'number' ? `[${name}]` : name}</span> : null}
        {name !== null ? <span className="json-colon">:</span> : null}
        {container ? (
          <span className="muted">
            {Array.isArray(value) ? t('viewer.jsonArray', { count: entries.length }) : t('viewer.jsonObject', { count: entries.length })}
          </span>
        ) : (
          <Scalar value={value} />
        )}
        <CopyButton value={path} title={t('viewer.copyPath', { path })} size={12} className="json-tree-copy" />
      </div>
      {container && open ? (
        <ul className="json-tree-children">
          {entries.map(([key, child]) => (
            <Node key={String(key)} name={key} value={child} path={childPath(path, key)} depth={depth + 1} />
          ))}
        </ul>
      ) : null}
    </li>
  );
}

export default function JsonTree({ value }) {
  return (
    <ul className="json-tree">
      <Node name={null} value={value} path="$" depth={0} />
    </ul>
  );
}
