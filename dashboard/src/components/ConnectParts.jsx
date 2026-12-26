/** Pieces the file protocol cards of the Connect page share: a command with its copy button, the client tabs, and troubleshooting. */

import React from 'react';
import { useTranslation } from 'react-i18next';

import Collapsible from '@components/Collapsible.jsx';
import CopyButton from '@components/CopyButton.jsx';
import { Card } from '@components/PageHeader.jsx';

/** Around the instructions of one protocol: a card on the Connect page, nothing where a container's own instructions show (`embedded`). */
export function ConnectFrame({ embedded, title, help, children }) {
  if (embedded) return <div className="connect-embedded">{children}</div>;
  return (
    <Card title={title} help={help}>
      {children}
    </Card>
  );
}

/** One command. Long ones wrap on screen; the button copies it as it is. */
export function Command({ label, value, copyTitle }) {
  return (
    <section className="snippet">
      <div className="snippet-head">
        <h3 className="detail-heading">{label}</h3>
        <CopyButton value={value} title={copyTitle} />
      </div>
      <pre className="value-pre smb-command" dir="ltr">
        <code>{value}</code>
      </pre>
    </section>
  );
}

/** One tab per client system; the arrow keys move between them. The panel is `children`. */
export function ClientTabs({ id, clients, value, onChange, children }) {
  const { t } = useTranslation();
  return (
    <>
      <div className="tabs" role="tablist" aria-label={t('clients.client')}>
        {clients.map((name, index) => (
          <button
            key={name}
            type="button"
            role="tab"
            id={`${id}-client-${name}`}
            aria-selected={value === name}
            aria-controls={`${id}-client-panel`}
            tabIndex={value === name ? 0 : -1}
            className={`tab${value === name ? ' is-active' : ''}`}
            onClick={() => onChange(name)}
            onKeyDown={(event) => {
              const step = event.key === 'ArrowRight' ? 1 : event.key === 'ArrowLeft' ? -1 : 0;
              if (!step) return;
              const next = clients[(index + step + clients.length) % clients.length];
              onChange(next);
              document.getElementById(`${id}-client-${next}`)?.focus();
            }}
          >
            {t(`clients.${name}`)}
          </button>
        ))}
      </div>
      <div className="tab-panel" role="tabpanel" id={`${id}-client-panel`} aria-labelledby={`${id}-client-${value}`}>
        {children}
      </div>
    </>
  );
}

/** What a client prints, what it means, and what to do. `rows` is `[{ id, says, means, action }]`. */
export function Troubleshooting({ rows }) {
  const { t } = useTranslation();
  return (
    <div className="card-padded">
      <Collapsible title={t('clients.troubleshooting')} defaultOpen={false}>
        <div className="table-wrapper">
          <table className="data-table">
            <thead>
              <tr>
                <th scope="col">{t('clients.clientSays')}</th>
                <th scope="col">{t('clients.means')}</th>
                <th scope="col">{t('clients.do')}</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((row) => (
                <tr key={row.id}>
                  <td>
                    <code dir="ltr">{row.says}</code>
                  </td>
                  <td>{row.means}</td>
                  <td>{row.action}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </Collapsible>
    </div>
  );
}
