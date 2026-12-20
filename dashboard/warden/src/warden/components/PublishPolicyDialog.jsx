/**
 * Which tenants may choose a protection policy for their containers (ST18.2): none, all, or chosen ones. The tenant
 * list searches and pages on the server, and a chosen tenant stays chosen while the list moves on.
 */

import React, { useEffect, useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { LoadingState } from '@components/EmptyState.jsx';
import { Field } from '@components/FilterBar.jsx';
import { ChevronLeftIcon, ChevronRightIcon } from '@components/Icons.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import Modal from '@components/Modal.jsx';
import { DialogBanner } from '@components/storage/StorageActionDialog.jsx';
import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { useAuth } from '../auth/AuthContext.jsx';
import { FailureState } from './UnavailableState.jsx';

/** The most tenants that one policy can be published to by choice (the server's limit). */
export const MAX_CHOSEN_TENANTS = 1000;

/** Tenants on one page of the list. */
export const TENANT_PAGE_SIZE = 12;

/** Chosen tenants that are shown by name; beyond that the count has to do. */
const NAMED_LIMIT = 20;

const SEARCH_DELAY_MS = 250;

const SCOPES = [
  { scope: 'none', labelKey: 'warden.policies.notPublished' },
  { scope: 'all', labelKey: 'warden.policies.allTenantsOption' },
  { scope: 'tenants', labelKey: 'warden.policies.chosenTenants' },
];

/** What went wrong with a save, as a sentence. */
function refusalText(t, error) {
  if (error?.isNetworkError) return t('warden.states.unreachable');
  if (error?.status === 403) return t('warden.states.forbidden');
  if (error?.status === 404) return t('warden.policies.gone');
  if (error?.code === 'BackendUnavailable') return t('warden.policies.noAnswer');
  return error?.message || t('warden.states.failed');
}

/** The searchable list. `chosen` is a `Set` of tenant IDs. */
function TenantChoice({ chosen, onToggle, names, onNames, describedBy }) {
  const { t } = useTranslation();
  const { api } = useAuth();
  const formatters = useFormatters();
  const [search, setSearch] = useState('');
  const [query, setQuery] = useState({ search: '', page: 1 });
  const [state, setState] = useState({ page: null, error: null, loading: true });
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const text = search.trim();
    if (text === query.search) return undefined;
    const timer = window.setTimeout(() => setQuery({ search: text, page: 1 }), SEARCH_DELAY_MS);
    return () => window.clearTimeout(timer);
  }, [search, query.search]);

  useEffect(() => {
    let alive = true;
    setState((previous) => ({ ...previous, loading: true }));
    api
      .collection('tenants')
      .list({ page: query.page, pageSize: TENANT_PAGE_SIZE, search: query.search || undefined, ordering: 'NameAscending' })
      .then(
        (page) => {
          if (!alive) return;
          setState({ page, error: null, loading: false });
          onNames(page.items);
        },
        (error) => alive && setState({ page: null, error, loading: false }),
      );
    return () => {
      alive = false;
    };
  }, [api, query, attempt, onNames]);

  // Tenants chosen earlier may be on no page that was read, so their names are read one by one.
  const named = chosen.size <= NAMED_LIMIT ? [...chosen] : [];
  const unknown = named.filter((id) => names[id] === undefined).join(' ');
  useEffect(() => {
    if (!unknown) return undefined;
    let alive = true;
    const tenants = api.collection('tenants');
    void Promise.all(unknown.split(' ').map((id) => tenants.read(id).catch(() => ({ id, name: id })))).then((found) => alive && onNames(found));
    return () => {
      alive = false;
    };
  }, [api, unknown, onNames]);

  const { page, error, loading } = state;
  // From the answer on screen, not from the page asked for, which may still be on its way.
  const from = page ? page.skip + 1 : 0;
  const hasMore = page ? page.skip + page.items.length < page.totalRecords : false;
  const turn = (step) => setQuery((previous) => ({ ...previous, page: previous.page + step }));

  return (
    <div className="warden-tenant-choice">
      <Field id="publish-search" label={t('warden.policies.searchTenants')}>
        <input
          id="publish-search"
          type="search"
          value={search}
          autoComplete="off"
          spellCheck={false}
          onChange={(event) => setSearch(event.target.value)}
          onKeyDown={(event) => {
            // The dialog's Escape closes it; with text in the box, Escape empties the box first.
            if (event.key === 'Escape' && search) {
              event.preventDefault();
              event.stopPropagation();
              setSearch('');
            }
          }}
        />
      </Field>

      {error ? <FailureState error={error} onRetry={() => setAttempt((previous) => previous + 1)} /> : null}
      {!page && loading ? <LoadingState /> : null}
      {page && !page.items.length ? <p className="muted">{t('warden.policies.noTenantMatches')}</p> : null}
      {page?.items.length ? (
        <div className="warden-multiselect" role="group" aria-label={t('warden.policies.chosenTenants')} aria-describedby={describedBy} aria-busy={loading}>
          {page.items.map((tenant) => (
            <label key={tenant.id} className="checkbox-row" title={tenant.id}>
              <input type="checkbox" checked={chosen.has(tenant.id)} onChange={() => onToggle(tenant.id)} />
              <span className="break-all">{tenant.name || tenant.id}</span>
            </label>
          ))}
        </div>
      ) : null}
      {page && page.totalRecords > TENANT_PAGE_SIZE ? (
        <div className="row warden-tenant-pages">
          <button type="button" className="button-icon" disabled={loading || query.page <= 1} title={t('table.previous')} aria-label={t('table.previous')} onClick={() => turn(-1)}>
            <ChevronLeftIcon size={16} />
          </button>
          <span className="muted text-sm">
            {t('table.showing', { from: formatters.number(from), to: formatters.number(from + page.items.length - 1), total: formatters.number(page.totalRecords) })}
          </span>
          <button type="button" className="button-icon" disabled={loading || !hasMore} title={t('table.next')} aria-label={t('table.next')} onClick={() => turn(1)}>
            <ChevronRightIcon size={16} />
          </button>
        </div>
      ) : null}

      <p className="warden-tenant-count" role="status">
        {t('warden.policies.chosenCount', { count: chosen.size })}
      </p>
      {named.length ? (
        <div className="chip-list">
          {named.map((id) => (
            <span key={id} className="chip">
              {names[id] ?? id}
              <button type="button" onClick={() => onToggle(id)} aria-label={t('warden.policies.removeTenant', { name: names[id] ?? id })}>
                ×
              </button>
            </span>
          ))}
        </div>
      ) : null}
    </div>
  );
}

/**
 * @param {object} props
 * @param {{Id: string, Name: string}|null} props.policy The policy to publish; null closes the dialog.
 * @param {(publication: import('../api/wardenApi.js').PolicyPublication) => void} props.onSaved
 */
export default function PublishPolicyDialog({ policy, onClose, onSaved }) {
  const { t } = useTranslation();
  const { api } = useAuth();
  const { notify } = useApp();
  const errorId = useId();
  const [loaded, setLoaded] = useState({ ready: false, error: null });
  const [attempt, setAttempt] = useState(0);
  const [scope, setScope] = useState('none');
  const [chosen, setChosen] = useState(() => new Set());
  const [names, setNames] = useState({});
  const [problem, setProblem] = useState(null);
  const [saving, setSaving] = useState(false);
  const policyId = policy?.Id ?? null;

  useEffect(() => {
    if (!policyId) return undefined;
    let alive = true;
    setLoaded({ ready: false, error: null });
    setProblem(null);
    setSaving(false);
    api.policyPublication(policyId).then(
      (publication) => {
        if (!alive) return;
        setScope(publication.scope);
        setChosen(new Set(publication.tenantIds));
        setLoaded({ ready: true, error: null });
      },
      (error) => alive && setLoaded({ ready: false, error }),
    );
    return () => {
      alive = false;
    };
  }, [api, policyId, attempt]);

  const addNames = useRef((tenants) => setNames((previous) => ({ ...previous, ...Object.fromEntries(tenants.map((tenant) => [tenant.id, tenant.name || tenant.id])) }))).current;

  const toggle = (id) => {
    setProblem(null);
    setChosen((previous) => {
      const next = new Set(previous);
      if (!next.delete(id)) next.add(id);
      return next;
    });
  };

  const save = async () => {
    if (scope === 'tenants' && chosen.size === 0) {
      setProblem(t('warden.policies.chooseOne'));
      return;
    }
    if (scope === 'tenants' && chosen.size > MAX_CHOSEN_TENANTS) {
      setProblem(t('warden.policies.tooMany', { max: MAX_CHOSEN_TENANTS }));
      return;
    }
    setSaving(true);
    setProblem(null);
    try {
      const publication = await api.publishPolicy(policyId, { scope, tenantIds: [...chosen] });
      notify(t('warden.policies.saved', { name: policy.Name }), 'success');
      onSaved(publication);
      onClose();
    } catch (error) {
      setProblem(refusalText(t, error));
    } finally {
      setSaving(false);
    }
  };

  return (
    <Modal
      open={Boolean(policy)}
      onClose={onClose}
      title={t('warden.policies.publishTitle', { name: policy?.Name })}
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={saving}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton className="button-primary" onClick={() => void save()} disabled={!loaded.ready || saving} aria-describedby={problem ? errorId : undefined}>
            {t('common.save')}
          </KeepFocusButton>
        </>
      }
    >
      {loaded.error ? (
        loaded.error.status === 404 ? <DialogBanner>{t('warden.policies.gone')}</DialogBanner> : <FailureState error={loaded.error} onRetry={() => setAttempt((previous) => previous + 1)} />
      ) : null}
      {!loaded.ready && !loaded.error ? <LoadingState /> : null}
      {loaded.ready ? (
        <div className="stack">
          <fieldset className="plain-fieldset warden-publish-scope">
            <legend className="warden-publish-message">{t('warden.policies.publishMessage')}</legend>
            {SCOPES.map((option) => (
              <label key={option.scope} className="checkbox-row">
                <input
                  type="radio"
                  name="publish-scope"
                  value={option.scope}
                  checked={scope === option.scope}
                  onChange={() => {
                    setScope(option.scope);
                    setProblem(null);
                  }}
                />
                <span>{t(option.labelKey)}</span>
              </label>
            ))}
          </fieldset>
          {scope === 'tenants' ? <TenantChoice chosen={chosen} onToggle={toggle} names={names} onNames={addNames} describedBy={problem ? errorId : undefined} /> : null}
          <p className="field-hint">{t('warden.policies.unpublishHint')}</p>
          {problem ? <DialogBanner id={errorId}>{problem}</DialogBanner> : null}
        </div>
      ) : null}
    </Modal>
  );
}
