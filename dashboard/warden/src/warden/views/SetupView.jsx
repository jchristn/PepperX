/**
 * Setup wizard (W16.10): the first tenant, the first user, the first credential, and the first container, in order,
 * through the same routes the pages use. A system administrator creates a tenant or picks the selected one; a tenant
 * administrator starts with their own tenant. Every step after the tenant can be skipped, and the wizard can be run
 * again at any time from Home or the sidebar.
 */

import React, { useEffect, useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import ProtectionFields, { offeredChoices } from '@components/storage/ContainerProtection.jsx';
import { errorText } from '@utils/storage.js';
import { nodeMode } from '@utils/valueTypes.js';
import WardenDataClient from '../api/dataPlaneClient.js';
import { useAuth } from '../auth/AuthContext.jsx';
import SecretDialog from '../components/SecretDialog.jsx';
import { useTour } from '../components/Tour.jsx';
import { pathFor } from '../navigation.js';
import { offeredPolicies } from '../protection.js';

/** The built-in roles the user and credential steps offer, by their own names. */
const OFFERED_ROLES = ['Viewer', 'Editor'];

export const SETUP_STEPS = ['tenant', 'user', 'credential', 'container', 'done'];

const NO_PROTECTION = { PolicyId: null, Volatile: false, Reprotect: false };

/** Refusals of a container's protection policy, which have a text of their own. */
const POLICY_REFUSALS = ['ProtectionNotAllowed', 'PolicyUnsatisfiable'];

/** The message to show for a failed call: the server's, or a generic one. */
function messageOf(error, t) {
  if (POLICY_REFUSALS.includes(error?.errorType)) return errorText(t, error);
  return error?.message || t('warden.setup.failed');
}

export default function SetupView() {
  const { t } = useTranslation();
  const { api, whoami, tenantId, tenantName, setActiveTenant, allows, dataUrl, getToken } = useAuth();
  const { notify } = useApp();
  const tour = useTour();
  const systemAdmin = allows('globalAdmin');

  const [step, setStep] = useState(0);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);
  const [made, setMade] = useState({});
  const [secret, setSecret] = useState(null);

  const [tenantChoice, setTenantChoice] = useState(systemAdmin && tenantId ? 'existing' : 'new');
  const [tenantForm, setTenantForm] = useState({ name: '' });
  const [userForm, setUserForm] = useState({ email: '', password: '', firstName: '', lastName: '', isTenantAdmin: false, role: '' });
  const [credentialForm, setCredentialForm] = useState({ name: '', userId: '', role: '' });
  const [containerForm, setContainerForm] = useState({ name: '' });
  const [protection, setProtection] = useState(NO_PROTECTION);
  const [policies, setPolicies] = useState([]);

  // A system administrator's selected tenant comes with an id only; read its name for the wizard's text.
  const [selectedName, setSelectedName] = useState(null);
  useEffect(() => {
    if (!systemAdmin || !tenantId || tenantName) return undefined;
    let alive = true;
    api
      .collection('tenants')
      .read(tenantId)
      .then((tenant) => alive && setSelectedName(tenant?.name || null))
      .catch(() => {});
    return () => {
      alive = false;
    };
  }, [api, systemAdmin, tenantId, tenantName]);

  const activeTenant = made.tenant?.id || tenantId;
  const activeTenantName = made.tenant?.name || tenantName || selectedName || activeTenant;

  const dataClient = useMemo(
    () => (dataUrl && activeTenant ? new WardenDataClient(dataUrl, { getToken, getTenantId: () => activeTenant }) : null),
    [dataUrl, activeTenant, getToken],
  );

  // The policies published to the tenant. Most tenants have none, and then the step asks for the name alone; a node in
  // Memory mode keeps one copy whatever a policy says.
  const asksContainer = SETUP_STEPS[step] === 'container';
  useEffect(() => {
    setPolicies([]);
    setProtection(NO_PROTECTION);
    if (!asksContainer || !dataClient || !activeTenant) return undefined;
    let alive = true;
    Promise.all([offeredPolicies(api, activeTenant), dataClient.serverInfo()]).then(
      ([offered, info]) => alive && nodeMode(info) !== 'Memory' && setPolicies(offered),
      () => {},
    );
    return () => {
      alive = false;
    };
  }, [api, asksContainer, dataClient, activeTenant]);

  const run = async (action) => {
    setBusy(true);
    setError(null);
    try {
      await action();
      setStep((previous) => previous + 1);
    } catch (caught) {
      setError(messageOf(caught, t));
    } finally {
      setBusy(false);
    }
  };

  const next = () => {
    setError(null);
    setStep((previous) => previous + 1);
  };

  const submitTenant = (event) => {
    event.preventDefault();
    if (!systemAdmin || tenantChoice === 'existing') {
      next();
      return;
    }
    void run(async () => {
      const tenant = await api.collection('tenants').create({ name: tenantForm.name.trim() });
      setActiveTenant(tenant.id);
      setMade((previous) => ({ ...previous, tenant }));
    });
  };

  // What was made stays made, so a role that cannot be assigned is only told.
  const giveRole = async (name, collection, holder, failedKey) => {
    try {
      const roles = await api.builtInRoles(activeTenant);
      const roleId = (roles?.objects ?? roles ?? []).find((role) => role.name === name)?.id;
      await api.collection(collection, activeTenant).create({ ...holder, roleId, resourceScope: 'Tenant' });
    } catch (caught) {
      notify(t(failedKey, { message: messageOf(caught, t) }), 'danger');
    }
  };

  const submitUser = (event) => {
    event.preventDefault();
    void run(async () => {
      const body = {
        email: userForm.email.trim(),
        password: userForm.password,
        firstName: userForm.firstName.trim() || null,
        lastName: userForm.lastName.trim() || null,
        isTenantAdmin: userForm.isTenantAdmin,
      };
      const user = await api.collection('users', activeTenant).create(body);
      setMade((previous) => ({ ...previous, user }));
      setCredentialForm((previous) => ({ ...previous, userId: previous.userId || user.id }));
      if (userForm.role && !userForm.isTenantAdmin) await giveRole(userForm.role, 'userRoleAssignments', { userId: user.id }, 'warden.setup.userRoleFailed');
    });
  };

  const submitCredential = (event) => {
    event.preventDefault();
    void run(async () => {
      const answer = await api
        .collection('credentials', activeTenant)
        .create({ name: credentialForm.name.trim(), userId: credentialForm.userId.trim(), authMode: 'Hybrid', active: true });
      const credential = answer?.credential || answer;
      setMade((previous) => ({ ...previous, credential }));
      if (answer?.secretKey) setSecret({ accessKey: credential?.accessKey, secretKey: answer.secretKey });
      if (credentialForm.role) await giveRole(credentialForm.role, 'credentialScopeAssignments', { credentialId: credential.id }, 'warden.setup.roleFailed');
    });
  };

  const submitContainer = (event) => {
    event.preventDefault();
    void run(async () => {
      if (!dataClient) throw new Error(t('warden.setup.noDataPlane'));
      await dataClient.createContainer(containerForm.name.trim(), null, null, null, null, null, protection);
      setMade((previous) => ({ ...previous, container: { name: containerForm.name.trim() } }));
    });
  };

  const restart = () => {
    setStep(0);
    setMade({});
    setError(null);
    setTenantChoice(systemAdmin && tenantId ? 'existing' : 'new');
    setTenantForm({ name: '' });
    setUserForm({ email: '', password: '', firstName: '', lastName: '', isTenantAdmin: false, role: '' });
    setCredentialForm({ name: '', userId: '', role: '' });
    setContainerForm({ name: '' });
  };

  const current = SETUP_STEPS[step];
  const skip = (
    <button type="button" className="button-secondary" onClick={next} disabled={busy}>
      {t('warden.setup.skip')}
    </button>
  );
  const back = step > 0 && current !== 'done' ? (
    <button type="button" className="button-secondary" onClick={() => { setError(null); setStep(step - 1); }} disabled={busy}>
      {t('warden.setup.back')}
    </button>
  ) : null;

  return (
    <div className="page">
      <PageHeader
        title={t('warden.nav.setup')}
        subtitle={t('warden.pages.setup.summary')}
        actions={
          <button type="button" className="button-secondary" onClick={tour.start}>
            {t('warden.tour.take')}
          </button>
        }
      />

      <ol className="warden-steps" aria-label={t('warden.setup.progress')}>
        {SETUP_STEPS.map((id, index) => (
          <li key={id} className={index < step ? 'is-done' : index === step ? 'is-current' : ''} aria-current={index === step ? 'step' : undefined}>
            <span className="warden-step-index">{index + 1}</span>
            <span>{t(`warden.setup.steps.${id}`)}</span>
          </li>
        ))}
      </ol>

      <Card title={t(`warden.setup.steps.${current}`)} help={t(`warden.setup.help.${current}`)}>
        {error ? (
          <p className="banner banner-danger" role="alert">
            {error}
          </p>
        ) : null}

        {current === 'tenant' ? (
          <form className="stack" onSubmit={submitTenant}>
            {systemAdmin ? (
              <>
                <label className="checkbox-row">
                  <input type="radio" name="tenant-choice" checked={tenantChoice === 'new'} onChange={() => setTenantChoice('new')} />
                  <span>{t('warden.setup.tenantNew')}</span>
                </label>
                {tenantChoice === 'new' ? (
                  <div className="form-field">
                    <label htmlFor="setup-tenant-name">{t('warden.fields.name')}</label>
                    <input id="setup-tenant-name" required value={tenantForm.name} onChange={(event) => setTenantForm({ name: event.target.value })} />
                  </div>
                ) : null}
                <label className="checkbox-row">
                  <input type="radio" name="tenant-choice" checked={tenantChoice === 'existing'} disabled={!tenantId} onChange={() => setTenantChoice('existing')} />
                  <span>{tenantId ? t('warden.setup.tenantExisting', { name: activeTenantName }) : t('warden.setup.tenantNoneSelected')}</span>
                </label>
              </>
            ) : (
              <p>{t('warden.setup.tenantOwn', { name: activeTenantName || whoami?.tenantId || '' })}</p>
            )}
            <div className="row">
              <button type="submit" className="button-primary" disabled={busy || (systemAdmin && tenantChoice === 'new' && !tenantForm.name.trim())}>
                {systemAdmin && tenantChoice === 'new' ? t('warden.setup.createTenant') : t('warden.setup.continue')}
              </button>
            </div>
          </form>
        ) : null}

        {current === 'user' ? (
          <form className="stack" onSubmit={submitUser}>
            <div className="warden-setup-grid">
              <div className="form-field">
                <label htmlFor="setup-user-email">{t('warden.fields.email')}</label>
                <input id="setup-user-email" type="email" required value={userForm.email} onChange={(event) => setUserForm({ ...userForm, email: event.target.value })} />
              </div>
              <div className="form-field">
                <label htmlFor="setup-user-password">{t('warden.fields.password')}</label>
                <input id="setup-user-password" type="password" required autoComplete="new-password" value={userForm.password} onChange={(event) => setUserForm({ ...userForm, password: event.target.value })} />
              </div>
              <div className="form-field">
                <label htmlFor="setup-user-first">{t('warden.fields.firstName')}</label>
                <input id="setup-user-first" value={userForm.firstName} onChange={(event) => setUserForm({ ...userForm, firstName: event.target.value })} />
              </div>
              <div className="form-field">
                <label htmlFor="setup-user-last">{t('warden.fields.lastName')}</label>
                <input id="setup-user-last" value={userForm.lastName} onChange={(event) => setUserForm({ ...userForm, lastName: event.target.value })} />
              </div>
            </div>
            <label className="checkbox-row">
              <input type="checkbox" checked={userForm.isTenantAdmin} onChange={(event) => setUserForm({ ...userForm, isTenantAdmin: event.target.checked })} />
              <span>{t('warden.fields.isTenantAdmin')}</span>
            </label>
            {userForm.isTenantAdmin ? null : (
              <div className="form-field">
                <label htmlFor="setup-user-role">{t('warden.fields.role')}</label>
                <select id="setup-user-role" value={userForm.role} onChange={(event) => setUserForm({ ...userForm, role: event.target.value })}>
                  <option value="">{t('warden.setup.roleNone')}</option>
                  {OFFERED_ROLES.map((role) => (
                    <option key={role} value={role}>
                      {role}
                    </option>
                  ))}
                </select>
                <p className="field-hint">{t('warden.setup.userRoleHelp')}</p>
              </div>
            )}
            <div className="row">
              {back}
              {skip}
              <button type="submit" className="button-primary" disabled={busy}>
                {t('warden.setup.createUser')}
              </button>
            </div>
          </form>
        ) : null}

        {current === 'credential' ? (
          <form className="stack" onSubmit={submitCredential}>
            <div className="warden-setup-grid">
              <div className="form-field">
                <label htmlFor="setup-credential-name">{t('warden.fields.name')}</label>
                <input id="setup-credential-name" required value={credentialForm.name} onChange={(event) => setCredentialForm({ ...credentialForm, name: event.target.value })} />
              </div>
              <div className="form-field">
                <label htmlFor="setup-credential-owner">{t('warden.fields.owner')}</label>
                <input id="setup-credential-owner" className="mono" required value={credentialForm.userId} onChange={(event) => setCredentialForm({ ...credentialForm, userId: event.target.value })} />
                <p className="field-hint">{t('warden.help.credentialOwner')}</p>
              </div>
              <div className="form-field">
                <label htmlFor="setup-credential-role">{t('warden.setup.role')}</label>
                <select id="setup-credential-role" value={credentialForm.role} onChange={(event) => setCredentialForm({ ...credentialForm, role: event.target.value })}>
                  <option value="">{t('warden.setup.roleNone')}</option>
                  {OFFERED_ROLES.map((role) => (
                    <option key={role} value={role}>
                      {role}
                    </option>
                  ))}
                </select>
                <p className="field-hint">{t('warden.setup.roleHelp')}</p>
              </div>
            </div>
            <div className="row">
              {back}
              {skip}
              <button type="submit" className="button-primary" disabled={busy}>
                {t('warden.setup.createCredential')}
              </button>
            </div>
          </form>
        ) : null}

        {current === 'container' ? (
          <form className="stack" onSubmit={submitContainer}>
            {!dataClient ? <p className="banner banner-warning">{t('warden.setup.noDataPlane')}</p> : null}
            <div className="form-field">
              <label htmlFor="setup-container-name">{t('warden.fields.name')}</label>
              <input id="setup-container-name" required value={containerForm.name} onChange={(event) => setContainerForm({ name: event.target.value })} />
            </div>
            {policies.length ? <ProtectionFields idPrefix="setup" choices={offeredChoices(policies)} draft={protection} onChange={setProtection} /> : null}
            <div className="row">
              {back}
              {skip}
              <button type="submit" className="button-primary" disabled={busy || !dataClient}>
                {t('warden.setup.createContainer')}
              </button>
            </div>
          </form>
        ) : null}

        {current === 'done' ? (
          <div className="stack">
            <dl className="detail-grid">
              <dt>{t('warden.setup.steps.tenant')}</dt>
              <dd>{activeTenant ? <CopyableId value={activeTenant} /> : t('warden.setup.skipped')}</dd>
              <dt>{t('warden.setup.steps.user')}</dt>
              <dd>{made.user ? made.user.email : t('warden.setup.skipped')}</dd>
              <dt>{t('warden.setup.steps.credential')}</dt>
              <dd>{made.credential ? <CopyableId value={made.credential.accessKey} /> : t('warden.setup.skipped')}</dd>
              <dt>{t('warden.setup.steps.container')}</dt>
              <dd>{made.container ? made.container.name : t('warden.setup.skipped')}</dd>
            </dl>
            <div className="row">
              <button type="button" className="button-secondary" onClick={restart}>
                {t('warden.setup.again')}
              </button>
              {made.container ? (
                <Link className="button-secondary" to={`${pathFor('connect')}?container=${encodeURIComponent(made.container.name)}`}>
                  {t('warden.shares.howToConnect')}
                </Link>
              ) : null}
              {made.container ? (
                <Link className="button-primary" to={`${pathFor('containers')}/${encodeURIComponent(made.container.name)}`}>
                  {t('warden.setup.openContainer')}
                </Link>
              ) : (
                <Link className="button-primary" to={pathFor('home')}>
                  {t('warden.setup.goHome')}
                </Link>
              )}
            </div>
          </div>
        ) : null}
      </Card>

      {secret ? <SecretDialog accessKey={secret.accessKey} secretKey={secret.secretKey} onClose={() => setSecret(null)} /> : null}
    </div>
  );
}
