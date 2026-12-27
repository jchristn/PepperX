/**
 * File access of one container (FP29.2), in its details under Files: whether NFS and SMB clients are offered it, and whether
 * they may only read it. REST and S3 are not affected.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import { isWithdrawn } from '../fileAccess.js';

/**
 * @param {object} props
 * @param {{nfs: boolean, smb: boolean, readOnly: boolean}|null} props.access Null when it could not be read.
 * @param {Function|null} props.onChange Null shows it read-only.
 */
export default function FileAccess({ access, onChange }) {
  const { t } = useTranslation();
  const rows = ['nfs', 'smb', 'readOnly'];
  return (
    <>
      <h3 className="detail-heading">{t('warden.fileAccess.title')}</h3>
      {!access ? (
        <p className="muted">{t('warden.fileAccess.unknown')}</p>
      ) : onChange ? (
        <div className="stack">
          {rows.map((key) => (
            <label key={key} className="checkbox-row">
              <input type="checkbox" checked={Boolean(access[key])} onChange={(event) => onChange({ ...access, [key]: event.target.checked })} />
              <span>{t(`warden.fileAccess.${key}`)}</span>
            </label>
          ))}
        </div>
      ) : (
        <dl className="detail-grid">
          {rows.map((key) => (
            <React.Fragment key={key}>
              <dt>{t(`warden.fileAccess.${key}`)}</dt>
              <dd>{t(access[key] ? 'common.yes' : 'common.no')}</dd>
            </React.Fragment>
          ))}
        </dl>
      )}
      <p className="field-hint">{t('warden.fileAccess.help')}</p>
    </>
  );
}

/** What the file access of the chosen container means for someone who connects over `nfs` or `smb`. */
export function FileAccessNote({ access, protocol, container }) {
  const { t } = useTranslation();
  if (isWithdrawn(access, protocol)) {
    return (
      <div className="banner banner-warning" role="status">
        {t('warden.fileAccess.withdrawnNote', { container, protocol: protocol.toUpperCase() })}
      </div>
    );
  }
  if (!access?.readOnly) return null;
  return (
    <div className="banner banner-info" role="status">
      {t('warden.fileAccess.readOnlyNote', { container })}
    </div>
  );
}
