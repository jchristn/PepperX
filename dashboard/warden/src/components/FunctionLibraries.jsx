/**
 * The function libraries of the node, read-only: name, size, functions with their flags, and the source on request. Libraries are
 * loaded and deleted over RESP with `FUNCTION`.
 */

import React, { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { Card } from './PageHeader.jsx';
import { ErrorBanner } from './EmptyState.jsx';
import DataTable from './DataTable.jsx';
import Modal from './Modal.jsx';
import CopyButton from './CopyButton.jsx';
import { RefreshIcon } from './Icons.jsx';

export default function FunctionLibraries() {
  const { t } = useTranslation();
  const { client } = useApp();
  const formatters = useFormatters();

  const [list, setList] = useState(null);
  const [error, setError] = useState(null);
  const [missing, setMissing] = useState(false);
  const [shown, setShown] = useState(null);

  const load = useCallback(async () => {
    if (!client) return;
    try {
      setList(await client.functionLibraries());
      setError(null);
    } catch (caught) {
      // An older node has no such route.
      if (caught.status === 404) setMissing(true);
      else setError(caught);
    }
  }, [client]);

  useEffect(() => {
    void load();
  }, [load]);

  const show = async (name) => {
    try {
      const full = await client.functionLibraries({ withCode: true });
      const library = (full?.Libraries ?? []).find((entry) => entry.Name === name);
      if (library) setShown(library);
      else void load();
    } catch (caught) {
      setError(caught);
    }
  };

  if (missing) return null;

  return (
    <Card
      title={t('scripts.libraries')}
      help={t('scripts.librariesHint')}
      actions={
        <button type="button" className="button-secondary" onClick={() => void load()}>
          <RefreshIcon size={16} />
          {t('common.refresh')}
        </button>
      }
    >
      <ErrorBanner error={error} onRetry={() => void load()} />
      <DataTable
        columns={[
          { key: 'Name', label: t('common.name'), render: (row) => <code>{row.Name}</code> },
          {
            key: 'Functions',
            label: t('scripts.functions'),
            render: (row) => (
              <ul className="function-list">
                {(row.Functions ?? []).map((entry) => (
                  <li key={entry.Name}>
                    <code>{entry.Name}</code>
                    {entry.Flags?.length ? <span className="muted"> {entry.Flags.join(', ')}</span> : null}
                    {entry.Description ? <div className="field-hint">{entry.Description}</div> : null}
                  </li>
                ))}
              </ul>
            ),
          },
          { key: 'SizeBytes', label: t('objects.size'), align: 'right', render: (row) => formatters.bytes(row.SizeBytes) },
          {
            key: 'actions',
            label: t('common.actions'),
            align: 'right',
            render: (row) => (
              <button type="button" className="link-button" onClick={() => void show(row.Name)}>
                {t('scripts.viewSource')}
              </button>
            ),
          },
        ]}
        items={list?.Libraries ?? []}
        rowId={(row) => row.Name}
        emptyMessage={list && !list.Enabled ? t('scripts.off') : t('scripts.noLibraries')}
      />
      <Modal
        open={shown !== null}
        onClose={() => setShown(null)}
        title={shown?.Name ?? ''}
        size="large"
        footer={
          <button type="button" className="button-secondary" onClick={() => setShown(null)}>
            {t('common.close')}
          </button>
        }
      >
        {shown ? (
          <>
            <CopyButton value={shown.Code ?? ''} />
            <pre className="value-pre">
              <code>{shown.Code}</code>
            </pre>
          </>
        ) : null}
      </Modal>
    </Card>
  );
}
