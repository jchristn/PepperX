/**
 * The banners above the SMB shares and accounts lists (design/files/UX.md U14 and "States"): SMB is off (shares are
 * saved, clients cannot connect until `Smb.Enabled` is on and the controller restarts), it waits for that restart, the
 * settings could not be read,
 * and Memory mode (what is made here is lost on restart).
 */

import React from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { AlertIcon, InfoIcon } from '@components/Icons.jsx';
import { SMB_SETTINGS_PATH, smbEnabled, smbRestartPending } from '@utils/smb.js';

export function SettingsLink() {
  const { t } = useTranslation();
  return <Link to={SMB_SETTINGS_PATH}>{t('shares.openSettings')}</Link>;
}

/**
 * @param {object} props
 * @param {object|null} props.settings The settings response, or null.
 * @param {boolean} props.settingsFailed Whether reading the settings failed.
 * @param {string} props.mode `Memory` or `Durable`.
 * @param {string} props.offKey The text for SMB off (shares and accounts say it differently).
 */
export default function SmbBanners({ settings, settingsFailed = false, mode, offKey = 'shares.smbOff' }) {
  const { t } = useTranslation();
  const enabled = smbEnabled(settings);
  return (
    <>
      {settingsFailed ? (
        <div className="banner banner-warning" role="status">
          <AlertIcon size={16} />
          <span>{t('shares.settingsUnknown')}</span>
        </div>
      ) : null}
      {enabled === false ? (
        <div className="banner banner-warning" role="status">
          <AlertIcon size={16} />
          <span>
            {t(offKey)} <SettingsLink /> ({t('shares.restartNeeded')})
          </span>
        </div>
      ) : null}
      {smbRestartPending(settings) ? (
        <div className="banner banner-warning" role="status">
          <AlertIcon size={16} />
          <span>
            {t('shares.smbRestartPending')} <SettingsLink />
          </span>
        </div>
      ) : null}
      {mode === 'Memory' ? (
        <div className="banner banner-info" role="note">
          <InfoIcon size={16} />
          <span>{t('smbAccounts.memoryNote')}</span>
        </div>
      ) : null}
    </>
  );
}

/** The warnings the server sent with a saved share, in a status line after the toast. */
export function SaveWarnings({ warnings }) {
  if (!warnings?.length) return null;
  return (
    <div className="banner banner-warning" role="status">
      <AlertIcon size={16} />
      <ul className="plain-list">
        {warnings.map((warning) => (
          <li key={warning}>{warning}</li>
        ))}
      </ul>
    </div>
  );
}
