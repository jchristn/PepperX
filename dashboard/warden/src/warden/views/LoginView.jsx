/**
 * Sign in (W16.3). Email and password, with an optional tenant (without one, the email is a system
 * administrator's), or an access key and secret for a `SessionExchange` or `Hybrid` credential. The language can be
 * chosen before signing in, and the server URLs are editable because one console can point at any deployment.
 */

import React, { useEffect, useState } from 'react';
import { Navigate, useLocation, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { MoonIcon, SunIcon } from '@components/Icons.jsx';
import { useApp } from '@context/AppContext.jsx';
import { useAuth, rememberedServers } from '../auth/AuthContext.jsx';
import { wardenConfig } from '../config.js';
import LanguageSelect from '../components/LanguageSelect.jsx';
import { EyeIcon, EyeOffIcon } from '../components/WardenIcons.jsx';
import { DASHBOARD } from '../navigation.js';

/** The login form's message for a failed sign-in. */
export function loginErrorKey(error) {
  if (!error) return null;
  if (error.isNetworkError) return 'warden.auth.errorUnreachable';
  if (error.status === 429) return 'warden.auth.errorRateLimited';
  if (error.status === 400) return 'warden.auth.errorBadRequest';
  if (error.status === 401 || error.status === 403) return 'warden.auth.errorInvalid';
  if (error.status === 404) return 'warden.auth.errorNotWarden';
  return 'warden.auth.errorUnexpected';
}

function SecretInput({ id, value, onChange, autoComplete }) {
  const { t } = useTranslation();
  const [shown, setShown] = useState(false);
  return (
    <div className="warden-secret-input">
      <input id={id} type={shown ? 'text' : 'password'} value={value} autoComplete={autoComplete} spellCheck={false} onChange={(event) => onChange(event.target.value)} />
      <button
        type="button"
        className="button-icon"
        onClick={() => setShown((previous) => !previous)}
        title={shown ? t('warden.auth.hideSecret') : t('warden.auth.showSecret')}
        aria-label={shown ? t('warden.auth.hideSecret') : t('warden.auth.showSecret')}
        aria-pressed={shown}
      >
        {shown ? <EyeOffIcon size={15} /> : <EyeIcon size={15} />}
      </button>
    </div>
  );
}

export default function LoginView() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const location = useLocation();
  const { theme, toggleTheme } = useApp();
  const { isAuthenticated, isRestoring, endReason, login, restore } = useAuth();
  useEffect(() => {
    document.title = t('warden.app.pageTitle', { page: t('warden.auth.signIn') });
  }, [t]);
  const servers = rememberedServers();
  const { developmentCredentials } = wardenConfig();

  const [form, setForm] = useState({
    managementUrl: servers.managementUrl,
    dataUrl: servers.dataUrl,
    method: 'password',
    email: '',
    password: '',
    tenantId: '',
    accessKey: '',
    secretKey: '',
  });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);

  if (isAuthenticated) return <Navigate to={location.state?.from?.pathname || `${DASHBOARD}/home`} replace />;

  const set = (field) => (value) => setForm((previous) => ({ ...previous, [field]: value }));
  const ready =
    form.managementUrl.trim() &&
    (form.method === 'password' ? form.email.trim() && form.password : form.accessKey.trim() && form.secretKey);

  const submit = async (event) => {
    event.preventDefault();
    if (!ready || busy) return;
    setBusy(true);
    setError(null);
    try {
      await login(form);
      navigate(location.state?.from?.pathname || `${DASHBOARD}/home`, { replace: true });
    } catch (caught) {
      setError(caught);
    } finally {
      setBusy(false);
    }
  };

  const errorKey = loginErrorKey(error);

  return (
    <div className="connect-view warden-login">
      <div className="connect-toolbar">
        <LanguageSelect id="warden-login-language" />
        <button type="button" className="button-icon" onClick={toggleTheme} title={t('warden.shell.theme')} aria-label={t('warden.shell.theme')}>
          {theme === 'dark' ? <SunIcon size={16} /> : <MoonIcon size={16} />}
        </button>
      </div>

      <form className="connect-card warden-login-card" onSubmit={submit} noValidate>
        {/* Decorative: the product name is in the heading beside it. */}
        <img className="connect-logo" src="/logo.png" alt="" width="64" height="64" />
        <h1>{t('warden.auth.title')}</h1>
        <p className="connect-subheading">{t('warden.auth.subtitle')}</p>

        {endReason && endReason !== 'loggedOut' ? (
          <div className={`banner ${endReason === 'unreachable' ? 'banner-warning' : 'banner-info'}`} role="status">
            <span>{t(`warden.auth.ended.${endReason}`)}</span>
            {endReason === 'unreachable' ? (
              <button type="button" className="button-secondary button-small" onClick={() => void restore()} disabled={isRestoring}>
                {t('warden.common.retry')}
              </button>
            ) : null}
          </div>
        ) : null}

        <div className="segmented warden-login-method" role="group" aria-label={t('warden.auth.method')}>
          {['password', 'accessKey'].map((method) => (
            <button
              key={method}
              type="button"
              className={`segmented-option${form.method === method ? ' is-active' : ''}`}
              aria-pressed={form.method === method}
              onClick={() => set('method')(method)}
            >
              {t(`warden.auth.methods.${method}`)}
            </button>
          ))}
        </div>

        {form.method === 'password' ? (
          <>
            <div className="form-field">
              <label htmlFor="login-email">{t('warden.auth.email')}</label>
              <input id="login-email" type="email" autoComplete="username" value={form.email} autoFocus onChange={(event) => set('email')(event.target.value)} />
            </div>
            <div className="form-field">
              <label htmlFor="login-password">{t('warden.auth.password')}</label>
              <SecretInput id="login-password" value={form.password} onChange={set('password')} autoComplete="current-password" />
            </div>
            <div className="form-field">
              <label htmlFor="login-tenant">{t('warden.auth.tenant')}</label>
              <input id="login-tenant" className="mono" value={form.tenantId} spellCheck={false} placeholder={t('warden.auth.tenantPlaceholder')} onChange={(event) => set('tenantId')(event.target.value)} />
              <p className="field-hint">{t('warden.auth.tenantHelp')}</p>
            </div>
          </>
        ) : (
          <>
            <div className="form-field">
              <label htmlFor="login-access-key">{t('warden.auth.accessKey')}</label>
              <input id="login-access-key" className="mono" value={form.accessKey} spellCheck={false} autoComplete="username" onChange={(event) => set('accessKey')(event.target.value)} />
            </div>
            <div className="form-field">
              <label htmlFor="login-secret-key">{t('warden.auth.secretKey')}</label>
              <SecretInput id="login-secret-key" value={form.secretKey} onChange={set('secretKey')} autoComplete="current-password" />
              <p className="field-hint">{t('warden.auth.accessKeyHelp')}</p>
            </div>
          </>
        )}

        <details className="warden-login-servers">
          <summary>{t('warden.auth.servers')}</summary>
          <div className="form-field">
            <label htmlFor="login-management-url">{t('warden.auth.managementUrl')}</label>
            <input id="login-management-url" type="url" className="mono" value={form.managementUrl} spellCheck={false} onChange={(event) => set('managementUrl')(event.target.value)} />
          </div>
          <div className="form-field">
            <label htmlFor="login-data-url">{t('warden.auth.dataUrl')}</label>
            <input id="login-data-url" type="url" className="mono" value={form.dataUrl} spellCheck={false} onChange={(event) => set('dataUrl')(event.target.value)} />
            <p className="field-hint">{t('warden.auth.dataUrlHelp')}</p>
          </div>
        </details>

        {errorKey ? (
          <p className="field-error" role="alert">
            {t(errorKey, { seconds: error.retryAfterSeconds ?? 60, message: error.message, server: form.managementUrl })}
          </p>
        ) : null}

        <button type="submit" className="button-primary connect-submit" disabled={busy || !ready}>
          {busy ? t('warden.auth.signingIn') : t('warden.auth.signIn')}
        </button>

        {developmentCredentials.length > 0 ? (
          <div className="warden-dev-credentials">
            <p className="connect-recent-label">{t('warden.auth.developmentCredentials')}</p>
            {developmentCredentials.map((entry) => (
              <button
                key={`${entry.email || entry.accessKey}-${entry.tenantId || ''}`}
                type="button"
                className="connect-recent-item"
                onClick={() =>
                  setForm((previous) => ({
                    ...previous,
                    method: entry.accessKey ? 'accessKey' : 'password',
                    email: entry.email || '',
                    password: entry.password || '',
                    tenantId: entry.tenantId || '',
                    accessKey: entry.accessKey || '',
                    secretKey: entry.secretKey || '',
                  }))
                }
              >
                <span className="mono">{entry.label || entry.email || entry.accessKey}</span>
              </button>
            ))}
          </div>
        ) : null}
      </form>
    </div>
  );
}
