/**
 * An HTTP response in two tabs, Headers and Body, each with the copy control. Used by the API Explorer.
 *
 * Opens on Body, the part a caller looks at first; give it a new `key` for each response to land there again.
 */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import BodyViewer from './BodyViewer.jsx';
import CopyButton from './CopyButton.jsx';

/** Headers as `Name: value` lines, the form they are pasted into a terminal or a ticket in. */
export function headersText(headers = {}) {
  return Object.entries(headers)
    .map(([name, value]) => `${name}: ${value}`)
    .join('\n');
}

const TABS = [
  ['headers', 'explorer.responseHeaders'],
  ['body', 'explorer.responseBody'],
];

export default function ResponseTabs({ headers = {}, body = '', contentType = '', emptyBody = null, maxHeight = '460px', idPrefix = 'response' }) {
  const { t } = useTranslation();
  const [tab, setTab] = useState('body');
  const entries = Object.entries(headers ?? {});

  return (
    <div className="response-tabs">
      <div className="tabs is-flush" role="tablist" aria-label={t('explorer.response')}>
        {TABS.map(([id, labelKey]) => (
          <button
            key={id}
            id={`${idPrefix}-tab-${id}`}
            type="button"
            role="tab"
            aria-selected={tab === id}
            aria-controls={`${idPrefix}-panel-${id}`}
            className={`tab${tab === id ? ' is-active' : ''}`}
            onClick={() => setTab(id)}
          >
            {t(labelKey)}
          </button>
        ))}
      </div>

      <div className="tab-panel is-flush" role="tabpanel" id={`${idPrefix}-panel-${tab}`} aria-labelledby={`${idPrefix}-tab-${tab}`}>
        {tab === 'headers' ? (
          entries.length ? (
            <div className="copy-block response-headers">
              <CopyButton value={headersText(headers)} title={t('explorer.copyHeaders')} />
              <dl className="detail-grid is-compact">
                {entries.map(([name, value]) => (
                  <React.Fragment key={name}>
                    <dt className="mono">{name}</dt>
                    <dd className="mono break-all">{value}</dd>
                  </React.Fragment>
                ))}
              </dl>
            </div>
          ) : (
            <p className="muted">{t('common.none')}</p>
          )
        ) : (
          <BodyViewer body={body} contentType={contentType} maxHeight={maxHeight} emptyMessage={emptyBody} />
        )}
      </div>
    </div>
  );
}
