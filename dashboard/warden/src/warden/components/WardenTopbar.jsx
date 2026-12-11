/**
 * Topbar (W16.4): which server, which tenant, who is signed in and as what, whether the server answers, and the
 * utility actions (language, theme, repository, logout).
 *
 * The server URL stays visible because several Warden deployments can share an operator's browser, and the URL is
 * what tells them apart before a destructive action.
 */

import React from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import CopyButton from '@components/CopyButton.jsx';
import { DiscordIcon, MoonIcon, PowerIcon, SunIcon } from '@components/Icons.jsx';
import { useApp } from '@context/AppContext.jsx';
import { useAuth } from '../auth/AuthContext.jsx';
import { wardenConfig } from '../config.js';
import LanguageSelect from './LanguageSelect.jsx';
import RoleBadge from './RoleBadge.jsx';
import TenantSwitcher from './TenantSwitcher.jsx';
import { GitHubIcon } from './WardenIcons.jsx';

export default function WardenTopbar() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { theme, toggleTheme } = useApp();
  const { managementUrl, whoami, badge, health, logout } = useAuth();
  const { repositoryUrl, discordUrl } = wardenConfig();

  const healthLabel = t(`warden.health.${health.state}`);
  const principal = whoami?.email || whoami?.principalId || t('warden.common.unknown');

  const signOut = async () => {
    await logout('loggedOut');
    navigate('/', { replace: true });
  };

  return (
    <header className="topbar warden-topbar">
      <div className="warden-topbar-context">
        <div className="topbar-endpoint" data-tour="server">
          <span className={`health-dot is-${health.state === 'healthy' ? 'healthy' : health.state === 'checking' ? 'checking' : 'unreachable'}`} title={healthLabel} />
          <div className="topbar-endpoint-text">
            <span className="topbar-endpoint-label">{t('warden.shell.server')}</span>
            <code title={managementUrl}>{managementUrl}</code>
          </div>
          <CopyButton value={managementUrl} title={t('warden.shell.copyServer')} />
          <span className="topbar-health-label">{healthLabel}</span>
        </div>

        <TenantSwitcher />

        <span className="warden-chip warden-principal" title={whoami?.principalId || ''}>
          <span className="warden-chip-label">{t(`warden.enum.principalType.${(whoami?.principalType || 'user').replace(/^./, (c) => c.toLowerCase())}`)}</span>
          <span className={`warden-chip-value${whoami?.email ? '' : ' mono'}`}>{principal}</span>
          {whoami?.principalId ? <CopyButton value={whoami.principalId} title={t('warden.shell.copyPrincipalId')} size={12} /> : null}
        </span>

        <RoleBadge badge={badge} />
      </div>

      <div className="topbar-actions">
        <LanguageSelect id="warden-topbar-language" />

        <button type="button" className="button-icon" onClick={toggleTheme} title={t('warden.shell.theme')} aria-label={t('warden.shell.theme')}>
          {theme === 'dark' ? <SunIcon size={16} /> : <MoonIcon size={16} />}
        </button>

        <a className="button-icon" href={repositoryUrl} target="_blank" rel="noopener noreferrer" title={t('warden.shell.repository')} aria-label={t('warden.shell.repository')}>
          <GitHubIcon size={16} />
        </a>

        <a className="button-icon" href={discordUrl} target="_blank" rel="noopener noreferrer" title={t('topbar.discord')} aria-label={t('topbar.discord')}>
          <DiscordIcon size={16} />
        </a>

        <button type="button" className="button-icon" onClick={() => void signOut()} title={t('warden.shell.logout')} aria-label={t('warden.shell.logout')}>
          <PowerIcon size={16} />
        </button>
      </div>
    </header>
  );
}
