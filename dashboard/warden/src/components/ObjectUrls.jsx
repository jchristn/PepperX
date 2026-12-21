/**
 * The addresses of a container and its objects (`utils/objectUrls.js`): `useS3Base` finds the S3 listener,
 * `ContainerUrls` shows a container's REST and S3 URLs under the page header, and `ObjectUrlModal` shows one object's
 * URL ("Get REST URL", "Get S3 URL") with a Copy button.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { s3BaseFromSettings } from '@utils/objectUrls.js';
import CopyButton from './CopyButton.jsx';
import Modal from './Modal.jsx';

/** The S3 listener's base URL, or null while it is unknown or when there is none. */
export function useS3Base() {
  const { client, endpoint, s3Url } = useApp();
  const [base, setBase] = useState(s3Url || null);

  useEffect(() => {
    if (s3Url) {
      setBase(s3Url);
      return undefined;
    }
    if (!client?.serverSettings) return undefined;
    let alive = true;
    client
      .serverSettings()
      .then((settings) => alive && setBase(s3BaseFromSettings(settings, endpoint || client.baseUrl)))
      .catch(() => alive && setBase(null));
    return () => {
      alive = false;
    };
  }, [client, endpoint, s3Url]);

  return base;
}

function UrlLine({ label, url, tooltip, copyTitle }) {
  const { t } = useTranslation();
  return (
    <div className="url-line" title={tooltip}>
      <span className="url-line-label">{label}</span>
      {url ? (
        <>
          <code className="url-line-value mono" title={url}>
            {url}
          </code>
          <CopyButton value={url} title={copyTitle} />
        </>
      ) : (
        <span className="muted">{t('objectUrls.none')}</span>
      )}
    </div>
  );
}

/** A container's REST and S3 URLs, each with a Copy button. */
export function ContainerUrls({ restUrl, s3Url }) {
  const { t } = useTranslation();
  return (
    <div className="url-lines">
      <UrlLine label={t('objectUrls.rest')} url={restUrl} tooltip={t('objectUrls.containerRestTooltip')} copyTitle={t('objectUrls.copyRest')} />
      <UrlLine label={t('objectUrls.s3')} url={s3Url} tooltip={t('objectUrls.containerS3Tooltip')} copyTitle={t('objectUrls.copyS3')} />
    </div>
  );
}

/** One object's URL. `target` is `{ kind: 'rest' | 's3', name, url }`, or null when closed. */
export function ObjectUrlModal({ target, onClose }) {
  const { t } = useTranslation();
  const { warden } = useApp();
  const open = Boolean(target);
  const kind = target?.kind === 's3' ? 's3' : 'rest';
  return (
    <Modal
      open={open}
      onClose={onClose}
      title={kind === 's3' ? t('objectUrls.s3Title') : t('objectUrls.restTitle')}
      subtitle={target?.name ?? null}
      footer={
        <button type="button" className="button-secondary" onClick={onClose}>
          {t('common.close')}
        </button>
      }
    >
      {target?.url ? (
        <div className="url-modal">
          <div className="url-modal-row">
            <input
              type="text"
              readOnly
              className="mono"
              value={target.url}
              aria-label={kind === 's3' ? t('objectUrls.s3Title') : t('objectUrls.restTitle')}
              title={target.url}
              onFocus={(event) => event.target.select()}
            />
            <CopyButton value={target.url} title={kind === 's3' ? t('objectUrls.copyS3') : t('objectUrls.copyRest')} />
          </div>
          <p className="field-hint">
            {kind === 's3'
              ? warden
                ? t('objectUrls.s3HintWarden')
                : t('objectUrls.s3Hint')
              : warden
                ? t('objectUrls.restHintWarden')
                : t('objectUrls.restHint')}
          </p>
        </div>
      ) : (
        <p className="field-hint">{t('objectUrls.noS3Url')}</p>
      )}
    </Modal>
  );
}
