/**
 * A record page built from configuration (W16.7, W16.8): header with `+ Add`, KPI-free toolbar with search and
 * ordering, server-side paging above the table, a column selector, sortable Name and Created headers, a row menu
 * (View, Edit, View JSON, Duplicate, Delete, plus page actions), row click opening Edit (or View when the record or
 * the caller cannot edit), and custom confirmation dialogs.
 *
 * Every call goes through `api.collection(...)`, so the page knows nothing about URLs. A route that does not exist
 * on the server turns into the "not available on this server" state instead of an error.
 *
 * Configuration hooks beyond columns and fields: `fields` may be a function of the page context (so a form shows only
 * what the caller may set); `editable(item, ctx)` and `deletable(item, ctx)` gate the row; `filterFields` adds
 * server-side filters to the toolbar (sent as query parameters; `options` are wire values, or `{ value, label }` when the
 * label is not an enum label); `onDeleteError(error, item, ctx)` returns true when it
 * has explained a refused delete itself (for example in a dialog).
 *
 * Multi-delete: a caller who may delete gets the shared table checkboxes (`DataTable` `bulkDelete`). Rows go through
 * the item `DELETE` route four at a time (the management API has no delete-by-ID-list route). `deleteBlocked(item, ctx)`
 * answers why a row cannot be deleted (protected, built-in, the caller itself), which disables its checkbox and hides
 * its Delete action; without it, `deletable` or `isProtected` decide. `bulkLabelKey`, `bulkConfirmKey`, and
 * `bulkDoneKey` rename the action (Sessions revoke); `typedConfirm` makes the bulk confirmation ask for the count.
 *
 * Grouped rows: `groupRows(items)` answers the page's items as arrays, and a group of several shows its first item with a
 * button in the `groupColumn` cell that says how many there are and shows each. `groupCount(item)` is how many one item stands for. Paging counts items, not rows. A closed
 * group cannot be deleted, since only one of its items is on screen.
 */

import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import ActionMenu from '@components/ActionMenu.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import JsonViewer from '@components/JsonViewer.jsx';
import Modal from '@components/Modal.jsx';
import PageHeader from '@components/PageHeader.jsx';
import TableFrame from '@components/TableFrame.jsx';
import { persistedPageSize } from '@components/TablePagination.jsx';
import { PlusIcon } from '@components/Icons.jsx';
import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { useAuth } from '../auth/AuthContext.jsx';
import { duplicateOf, enumLabel } from '../format.js';
import RecordModal from './RecordModal.jsx';
import { ChooseTenantState, FailureState, UnavailableState } from './UnavailableState.jsx';

/** Column header that sorts through the server's ordering. */
function SortHeader({ label, ascending, descending, ordering, onOrdering }) {
  const { t } = useTranslation();
  const direction = ordering === ascending ? 'ascending' : ordering === descending ? 'descending' : null;
  const next = direction === 'ascending' ? descending : ascending;
  return (
    <button
      type="button"
      className={`sort-header${direction ? ' is-active' : ''}`}
      onClick={() => onOrdering(next)}
      aria-label={direction ? `${label}, ${t(direction === 'ascending' ? 'table.sortAscending' : 'table.sortDescending')}` : label}
    >
      {label}
      <span aria-hidden="true">{direction === 'ascending' ? ' ▲' : direction === 'descending' ? ' ▼' : ''}</span>
    </button>
  );
}

export default function ResourcePage({ config, embedded = false, notice = null }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { notify } = useApp();
  const navigate = useNavigate();
  const auth = useAuth();
  const { api, allows } = auth;
  const tenantId = config.tenantScoped ? auth.tenantId : null;

  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(() => persistedPageSize(`wardenTable.${config.id}`));
  const [ordering, setOrdering] = useState(config.defaultOrdering || 'CreatedDescending');
  const [searchDraft, setSearchDraft] = useState('');
  const [search, setSearch] = useState('');
  const [result, setResult] = useState({ items: [], totalRecords: 0 });
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [modal, setModal] = useState(null);
  const [json, setJson] = useState(null);
  const [confirm, setConfirm] = useState(null);
  const [extraDialog, setExtraDialog] = useState(null);
  const [filterDraft, setFilterDraft] = useState({});
  const [filters, setFilters] = useState({});
  const [openGroups, setOpenGroups] = useState(() => new Set());

  const needsTenant = config.tenantScoped && !tenantId;
  const collection = useMemo(() => (needsTenant ? null : api.collection(config.collection, tenantId)), [api, config.collection, tenantId, needsTenant]);
  const mayCreate = allows(config.permissions?.create ?? 'tenantAdmin') && collection?.has('create');
  const mayUpdate = allows(config.permissions?.update ?? 'tenantAdmin') && collection?.has('update');
  const mayDelete = allows(config.permissions?.remove ?? 'tenantAdmin') && collection?.has('remove');

  const load = useCallback(async () => {
    if (!collection) return;
    setLoading(true);
    setError(null);
    try {
      const next = await collection.list({ page, pageSize, ordering, search: search || undefined }, { ...(config.filters || {}), ...filters });
      setResult(next);
    } catch (caught) {
      setError(caught);
    } finally {
      setLoading(false);
    }
  }, [collection, page, pageSize, ordering, search, config.filters, filters]);

  useEffect(() => {
    void load();
  }, [load]);

  const ctx = { api, auth, navigate, tenantId, reload: load, notify, t, formatters, openDialog: setExtraDialog, allows };
  // Memoized: the record form resets when its field list changes identity.
  const fields = useMemo(() => (typeof config.fields === 'function' ? config.fields(ctx) : config.fields), [config, auth.whoami, tenantId]); // eslint-disable-line react-hooks/exhaustive-deps

  // ------------------------------------------------------------------ columns

  const allColumns = useMemo(() => config.columns(ctx), [config, t, formatters, tenantId]); // eslint-disable-line react-hooks/exhaustive-deps

  const groups = useMemo(() => (config.groupRows ? config.groupRows(result.items) : result.items.map((item) => [item])), [config, result.items]);
  const rows = useMemo(() => groups.flatMap((group) => (openGroups.has(group[0].id) ? group : [group[0]])), [groups, openGroups]);
  const groupSizes = new Map(groups.filter((group) => group.length > 1).map((group) => [group[0].id, group.length]));
  const countOf = (group) => group.reduce((sum, item) => sum + (config.groupCount?.(item) ?? 1), 0);
  const groupCounts = new Map(groups.map((group) => [group[0].id, countOf(group)]));
  const toggleGroup = (itemId) =>
    setOpenGroups((previous) => {
      const next = new Set(previous);
      if (!next.delete(itemId)) next.add(itemId);
      return next;
    });
  /** The button on a group's first row, after the content of its cell. */
  function groupCell(item, content) {
    const isOpen = openGroups.has(item.id);
    // An item can itself stand for several.
    if (!groupSizes.has(item.id)) {
      const own = config.groupCount?.(item) ?? 1;
      return own > 1 ? (
        <span className="warden-group">
          {content}
          <span className="muted">{t('warden.table.groupTimes', { count: own })}</span>
        </span>
      ) : (
        content
      );
    }
    const count = groupCounts.get(item.id);
    return (
      <span className="warden-group">
        {content}
        <button
          type="button"
          className="link-button"
          aria-expanded={isOpen}
          onClick={(event) => {
            event.stopPropagation();
            toggleGroup(item.id);
          }}
        >
          {t(isOpen ? 'warden.table.groupHide' : 'warden.table.groupShow', { count })}
        </button>
      </span>
    );
  }

  const sortable = { name: ['NameAscending', 'NameDescending'], createdUtc: ['CreatedAscending', 'CreatedDescending'] };
  // The table's Columns control (`useColumnVisibility`) decides which are shown: a pinned column cannot be hidden, a
  // `defaultHidden` one starts hidden. A sortable header is a control, so the column keeps its text as `columnLabel`.
  const columns = [
    ...allColumns
      .map((column) => ({ ...column, required: Boolean(column.pinned), columnLabel: typeof column.label === 'string' ? column.label : undefined }))
      .map((column) => (column.key === config.groupColumn ? { ...column, render: (item) => groupCell(item, column.render(item)) } : column))
      .map((column) =>
        sortable[column.key]
          ? {
              ...column,
              label: (
                <SortHeader
                  label={column.label}
                  ascending={sortable[column.key][0]}
                  descending={sortable[column.key][1]}
                  ordering={ordering}
                  onOrdering={(next) => {
                    setOrdering(next);
                    setPage(1);
                  }}
                />
              ),
            }
          : column,
      ),
    {
      key: '__actions',
      label: <span className="visually-hidden">{t('warden.table.actions')}</span>,
      style: { width: 48 },
      render: (item) => <ActionMenu items={rowActions(item)} label={t('warden.table.actionsFor', { name: config.titleOf?.(item) || item.id })} />,
    },
  ];

  // ------------------------------------------------------------------ actions

  const canEdit = (item) => mayUpdate && (config.editable ? config.editable(item, ctx) : !item.isProtected);
  /** Why a row cannot be deleted by anyone who may delete on this page, or null. */
  const deleteBlocked = (item) => {
    if (groupSizes.has(item.id) && !openGroups.has(item.id)) return t('warden.table.groupClosed');
    if (config.deleteBlocked) return config.deleteBlocked(item, ctx);
    if (config.deletable) return config.deletable(item, ctx) ? null : t('warden.bulk.notDeletable');
    return item.isProtected ? t('warden.bulk.protected') : null;
  };
  const canDelete = (item) => mayDelete && !deleteBlocked(item);

  function rowActions(item) {
    return [
      { key: 'view', label: t('warden.actions.view'), onClick: () => setModal({ mode: 'view', record: item }) },
      { key: 'edit', label: t('warden.actions.edit'), hidden: !canEdit(item), onClick: () => setModal({ mode: 'edit', record: item }) },
      { key: 'json', label: t('warden.actions.viewJson'), onClick: () => setJson(item) },
      {
        key: 'duplicate',
        label: t('warden.actions.duplicate'),
        hidden: !mayCreate || config.duplicable === false,
        onClick: () => setModal({ mode: 'duplicate', record: duplicateOf(item, config.uniqueFields) }),
      },
      ...(config.rowActions ? config.rowActions(item, ctx) : []),
      {
        key: 'delete',
        label: t(config.deleteLabelKey || 'warden.actions.delete'),
        variant: 'danger',
        hidden: !canDelete(item),
        onClick: () => setConfirm(item),
      },
    ];
  }

  const save = async (body) => {
    if (modal.mode === 'edit') {
      await collection.update(modal.record.id, { ...body });
      notify(t('warden.toasts.saved'), 'success');
    } else {
      const created = await collection.create(config.createBody ? config.createBody(body, ctx) : body);
      notify(t('warden.toasts.created'), 'success');
      config.onCreated?.(created, ctx);
    }
    setModal(null);
    await load();
  };

  const remove = async () => {
    try {
      await collection.remove(confirm.id);
      notify(t('warden.toasts.deleted'), 'success');
      setConfirm(null);
      await load();
    } catch (caught) {
      const item = confirm;
      setConfirm(null);
      if (config.onDeleteError?.(caught, item, ctx)) return;
      notify(caught?.message || t('warden.states.failed'), 'danger');
    }
  };

  const applyFilters = (event) => {
    event?.preventDefault();
    setSearch(searchDraft.trim());
    setFilters(Object.fromEntries(Object.entries(filterDraft).filter(([, value]) => value !== '' && value !== undefined && value !== null)));
    setPage(1);
  };

  // ------------------------------------------------------------------ render

  const headerActions = (
    <>
      {config.headerActions ? config.headerActions(ctx) : null}
      {mayCreate ? (
        <button type="button" className="button-primary" onClick={() => setModal({ mode: 'create', record: config.defaults || {} })} disabled={Boolean(error?.isMissingRoute)}>
          <PlusIcon size={14} /> {t('warden.actions.add')}
        </button>
      ) : null}
    </>
  );

  const header = embedded ? (
    <div className="row-between warden-section-header">
      <div>
        <h2 className="card-title">{t(`warden.pages.${config.id}.title`)}</h2>
        <p className="card-help">{t(`warden.pages.${config.id}.summary`)}</p>
      </div>
      <div className="row">{headerActions}</div>
    </div>
  ) : (
    <PageHeader
      title={t(`warden.nav.${config.id}`, { defaultValue: t(`warden.pages.${config.id}.title`) })}
      subtitle={t(`warden.pages.${config.id}.summary`)}
      actions={headerActions}
    />
  );

  if (needsTenant) {
    return (
      <div className={embedded ? 'warden-embedded' : 'page'}>
        {notice}
        {header}
        <ChooseTenantState />
      </div>
    );
  }

  const confirmName = confirm ? config.typedConfirm?.(confirm) : null;

  return (
    <div className={embedded ? 'warden-embedded' : 'page'}>
      {notice}
      {header}
      {config.intro ? config.intro(ctx) : null}

      {error?.isMissingRoute ? (
        <UnavailableState route={`GET ${config.routeLabel || config.collection}`} planItem={config.planItem || 'W15'} />
      ) : (
        <>
          {error ? <FailureState error={error} onRetry={() => void load()} /> : null}
          <TableFrame
            columns={columns}
            items={rows}
            totalRecords={result.totalRecords}
            pageNumber={page}
            pageSize={pageSize}
            onPageChange={setPage}
            onPageSizeChange={(next) => {
              setPageSize(next);
              setPage(1);
            }}
            onRefresh={() => void load()}
            autoRefresh={false}
            loading={loading}
            storageKey={`wardenTable.${config.id}`}
            rowId={config.rowId}
            selectionKey={`${tenantId || ''}|${ordering}|${search}|${JSON.stringify(filters)}`}
            bulkDelete={{
              enabled: Boolean(mayDelete),
              deleteOne: (item) => collection.remove(item.id),
              rowLabel: (item) => String(config.titleOf?.(item) || item.id),
              disabledReason: deleteBlocked,
              actionLabel: config.bulkLabelKey ? t(config.bulkLabelKey) : undefined,
              confirmMessage: config.bulkConfirmKey ? (count) => t(config.bulkConfirmKey, { count }) : undefined,
              successMessage: config.bulkDoneKey ? (count) => t(config.bulkDoneKey, { count }) : undefined,
              confirmDetail: config.deleteDetailKey ? () => t(config.deleteDetailKey) : undefined,
              requireCount: config.typedConfirm ? () => true : undefined,
              onDone: () => load(),
            }}
            emptyMessage={search ? t('warden.table.noMatches') : t(`warden.pages.${config.id}.empty`)}
            onRowClick={(item) => setModal({ mode: canEdit(item) ? 'edit' : 'view', record: item })}
            leftSlot={
              <form className="warden-table-search" onSubmit={applyFilters}>
                <label className="visually-hidden" htmlFor={`search-${config.id}`}>
                  {t('warden.table.search')}
                </label>
                <input id={`search-${config.id}`} type="search" value={searchDraft} placeholder={t('warden.table.searchPlaceholder')} onChange={(event) => setSearchDraft(event.target.value)} />
                {(config.filterFields || []).map((filter) => (
                  <React.Fragment key={filter.name}>
                    <label className="visually-hidden" htmlFor={`filter-${config.id}-${filter.name}`}>
                      {t(filter.labelKey)}
                    </label>
                    {filter.options ? (
                      <select
                        id={`filter-${config.id}-${filter.name}`}
                        value={filterDraft[filter.name] ?? ''}
                        onChange={(event) => setFilterDraft((previous) => ({ ...previous, [filter.name]: event.target.value }))}
                      >
                        <option value="">{t(filter.allKey || 'warden.table.anyValue', { field: t(filter.labelKey) })}</option>
                        {filter.options.map((option) =>
                          typeof option === 'object' ? (
                            <option key={option.value} value={option.value}>
                              {option.label}
                            </option>
                          ) : (
                            <option key={option} value={option}>
                              {filter.enumFamily ? enumLabel(t, filter.enumFamily, option) : option}
                            </option>
                          ),
                        )}
                      </select>
                    ) : (
                      <input
                        id={`filter-${config.id}-${filter.name}`}
                        type="search"
                        className={filter.mono ? 'mono' : undefined}
                        value={filterDraft[filter.name] ?? ''}
                        placeholder={t(filter.labelKey)}
                        onChange={(event) => setFilterDraft((previous) => ({ ...previous, [filter.name]: event.target.value }))}
                      />
                    )}
                  </React.Fragment>
                ))}
                <button type="submit" className="button-secondary button-small">
                  {t('warden.table.apply')}
                </button>
              </form>
            }
            columnsKey={`warden.${config.id}`}
          />
        </>
      )}

      {modal ? (
        <RecordModal
          open
          mode={modal.mode}
          record={modal.record}
          fields={fields}
          title={t(`warden.modal.${modal.mode}`, { noun: t(`warden.pages.${config.id}.noun`) })}
          readOnlyReason={modal.mode === 'view' && modal.record?.isProtected ? t('warden.states.protected') : null}
          onClose={() => setModal(null)}
          onSave={save}
        />
      ) : null}

      <Modal open={Boolean(json)} onClose={() => setJson(null)} title={t('warden.actions.viewJson')} size="large">
        <JsonViewer value={json} />
      </Modal>

      <ConfirmModal
        open={Boolean(confirm)}
        danger
        title={t('warden.confirm.deleteTitle', { noun: t(`warden.pages.${config.id}.noun`) })}
        message={t('warden.confirm.deleteMessage', { name: config.titleOf?.(confirm) || confirm?.id || '' })}
        detail={config.deleteDetailKey ? t(config.deleteDetailKey) : null}
        requireText={confirmName || null}
        requireTextLabel={confirmName ? t('warden.confirm.typeName', { name: confirmName }) : null}
        confirmLabel={t(config.deleteLabelKey || 'warden.actions.delete')}
        onConfirm={remove}
        onCancel={() => setConfirm(null)}
      />

      {extraDialog}
    </div>
  );
}
