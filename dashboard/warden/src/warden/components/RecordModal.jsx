/**
 * View, create, edit, and duplicate one record through a purpose-built form (DASHBOARD_STYLE_AND_USABILITY.md,
 * Forms, Modals, Drawers, and Workflows). Fields come from the page's configuration; raw JSON is a read-only
 * section, never the editor.
 *
 * Field configuration: `{ name, labelKey, type, required, options, enumFamily, helpKey, createOnly, mono, readOnly }`
 * where `type` is `text`, `email`, `password`, `number`, `textarea`, `lines`, `checkbox`, `select`, `multiselect`, or `user`.
 * `password` fields are write-only: empty means "leave unchanged" when editing. A `user` field is a user ID chosen
 * with `UserPicker`: search the tenant's users by name or email, or paste an ID. A `lines` field is a list of strings
 * edited one per line (commas also separate). `validate(value, values)` returns an i18n key when the value is refused;
 * `min` and `max` go on a `number` input.
 */

import React, { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import Collapsible from '@components/Collapsible.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import JsonViewer from '@components/JsonViewer.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import Modal from '@components/Modal.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { enumLabel } from '../format.js';
import { FailureState } from './UnavailableState.jsx';
import UserPicker from './UserPicker.jsx';

/**
 * Match a wire value to a field option whatever its case: Warden returns enums camelCase (`hybrid`, `permit`) while
 * the options carry the PascalCase names the server also accepts.
 */
function optionValue(field, value) {
  if (!field.options || typeof value !== 'string') return value;
  const match = field.options.find((option) => String(option.value).toLowerCase() === value.toLowerCase());
  return match ? match.value : value;
}

/** The form's starting values for a record and a mode. */
export function initialValues(fields, record, mode) {
  const values = {};
  for (const field of fields) {
    const current = record?.[field.name];
    if (field.type === 'password') values[field.name] = '';
    else if (field.type === 'checkbox') values[field.name] = current ?? field.defaultValue ?? false;
    else if (field.type === 'lines') values[field.name] = Array.isArray(current) ? current.join('\n') : current ?? '';
    else if (field.type === 'multiselect') values[field.name] = Array.isArray(current) ? current.map((entry) => optionValue(field, entry)) : field.defaultValue ?? [];
    else values[field.name] = optionValue(field, current ?? field.defaultValue ?? '');
  }
  if (mode === 'duplicate') {
    for (const field of fields) if (field.unique) values[field.name] = '';
  }
  return values;
}

/** Client-side checks: required fields, then each field's own `validate`. Returns `{ field: messageKey }`. */
export function validate(fields, values, mode) {
  const errors = {};
  for (const field of fields) {
    if (!visibleIn(field, mode) || field.readOnly) continue;
    const value = values[field.name];
    const problem = field.validate ? field.validate(value, values, mode) : null;
    if (problem) {
      errors[field.name] = problem;
      continue;
    }
    const required = field.required === true || (field.required === 'create' && mode !== 'edit');
    if (!required) continue;
    const empty = field.type === 'multiselect' ? !value?.length : field.type === 'checkbox' ? false : String(value ?? '').trim() === '';
    if (empty) errors[field.name] = 'warden.form.required';
  }
  return errors;
}

/** The body to send: drop empty write-only fields and read-only fields; numbers as numbers. */
export function toBody(fields, values, mode) {
  const body = {};
  for (const field of fields) {
    if (!visibleIn(field, mode) || field.readOnly) continue;
    const value = values[field.name];
    if (field.type === 'password' && !value) continue;
    if (field.type === 'number') {
      if (value === '' || value === null || value === undefined) continue;
      body[field.name] = Number(value);
    } else if (field.type === 'lines') {
      body[field.name] = splitLines(value);
    } else if (field.type === 'text' || field.type === 'email' || field.type === 'textarea' || field.type === 'select' || field.type === 'user') {
      const trimmed = String(value ?? '').trim();
      if (trimmed === '' && !field.sendEmpty) continue;
      body[field.name] = trimmed;
    } else {
      body[field.name] = value;
    }
  }
  return body;
}

/** A `lines` field's text as the list it sends. */
function splitLines(value) {
  return String(value ?? '')
    .split(/[\n,]/)
    .map((line) => line.trim())
    .filter(Boolean);
}

function visibleIn(field, mode) {
  if (field.createOnly && mode === 'edit') return false;
  if (field.editOnly && mode !== 'edit') return false;
  return true;
}

function FieldControl({ field, value, onChange, error, disabled }) {
  const { t } = useTranslation();
  const id = `record-${field.name}`;
  const options = field.options || [];
  const optionLabel = (option) =>
    option.labelKey ? t(option.labelKey) : field.enumFamily ? enumLabel(t, field.enumFamily, option.value) : option.label ?? option.value;

  let control;
  switch (field.type) {
    case 'checkbox':
      control = (
        <label className="checkbox-row" htmlFor={id}>
          <input id={id} type="checkbox" checked={Boolean(value)} disabled={disabled} onChange={(event) => onChange(event.target.checked)} />
          <span>{t(field.labelKey)}</span>
        </label>
      );
      break;
    case 'select':
      control = (
        <select id={id} value={value ?? ''} disabled={disabled} onChange={(event) => onChange(event.target.value)}>
          {!field.required ? <option value="">{t('warden.common.none')}</option> : null}
          {options.map((option) => (
            <option key={option.value} value={option.value}>
              {optionLabel(option)}
            </option>
          ))}
        </select>
      );
      break;
    case 'multiselect':
      control = (
        <div className="warden-multiselect" role="group" aria-labelledby={`${id}-label`}>
          {options.map((option) => {
            const checked = (value || []).includes(option.value);
            return (
              <label key={option.value} className="checkbox-inline">
                <input
                  type="checkbox"
                  checked={checked}
                  disabled={disabled}
                  onChange={() => onChange(checked ? value.filter((entry) => entry !== option.value) : [...(value || []), option.value])}
                />
                <span>{optionLabel(option)}</span>
              </label>
            );
          })}
        </div>
      );
      break;
    case 'user':
      control = <UserPicker id={id} value={value} disabled={disabled} className={field.mono ? 'mono' : undefined} onChange={onChange} />;
      break;
    case 'lines':
      control = <textarea id={id} rows={3} value={value ?? ''} disabled={disabled} className={field.mono ? 'mono' : undefined} spellCheck={false} onChange={(event) => onChange(event.target.value)} />;
      break;
    case 'textarea':
      control = <textarea id={id} rows={3} value={value ?? ''} disabled={disabled} className={field.mono ? 'mono' : undefined} onChange={(event) => onChange(event.target.value)} />;
      break;
    default:
      control = (
        <input
          id={id}
          type={field.type === 'password' ? 'password' : field.type === 'number' ? 'number' : field.type === 'email' ? 'email' : 'text'}
          value={value ?? ''}
          disabled={disabled}
          min={field.type === 'number' ? field.min : undefined}
          max={field.type === 'number' ? field.max : undefined}
          autoComplete={field.type === 'password' ? 'new-password' : 'off'}
          spellCheck={false}
          className={field.mono ? 'mono' : undefined}
          onChange={(event) => onChange(event.target.value)}
        />
      );
  }

  return (
    <div className="form-field">
      {field.type !== 'checkbox' ? (
        <label htmlFor={id} id={`${id}-label`}>
          {t(field.labelKey)}
          {field.required === true ? <span className="warden-required" aria-hidden="true"> *</span> : null}
        </label>
      ) : null}
      {control}
      {field.helpKey ? <p className="field-hint">{t(field.helpKey)}</p> : null}
      {error ? <p className="field-error">{t(error)}</p> : null}
    </div>
  );
}

/** A record's value as display text, for the view mode. */
/** Fields holding an identifier (`tenantId`, `userId`, `accessKey`, ...): shown with the copy control. */
function isIdField(field) {
  return field.type !== 'password' && field.type !== 'select' && !field.enumFamily && (/(^id|Id|Guid)$/.test(field.name) || field.name === 'accessKey');
}

function displayValue(t, formatters, field, value) {
  if (value === null || value === undefined || value === '') return t('warden.common.none');
  if (isIdField(field) && (typeof value === 'string' || typeof value === 'number')) return <CopyableId value={value} />;
  if (field.type === 'checkbox' || typeof value === 'boolean') return value ? t('warden.common.yes') : t('warden.common.no');
  if (field.type === 'multiselect' || Array.isArray(value)) {
    const list = (value || []).map((entry) => (field.enumFamily ? enumLabel(t, field.enumFamily, entry) : String(entry)));
    return list.length ? formatters.list(list) : t('warden.common.none');
  }
  if (field.enumFamily) return enumLabel(t, field.enumFamily, value);
  return String(value);
}

export default function RecordModal({ open, mode, record, fields, title, onClose, onSave, readOnlyReason = null }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const [values, setValues] = useState(() => initialValues(fields, record, mode));
  const [errors, setErrors] = useState({});
  const [failure, setFailure] = useState(null);
  const [busy, setBusy] = useState(false);

  // Reset when another record or mode is opened.
  useEffect(() => {
    if (!open) return;
    setValues(initialValues(fields, record, mode));
    setErrors({});
    setFailure(null);
  }, [open, record, mode, fields]);

  const shown = useMemo(() => fields.filter((field) => visibleIn(field, mode) && !(mode === 'view' && field.type === 'password')), [fields, mode]);
  const viewing = mode === 'view';

  const save = async (event) => {
    event?.preventDefault();
    const found = validate(fields, values, mode);
    setErrors(found);
    if (Object.keys(found).length) return;
    setBusy(true);
    setFailure(null);
    try {
      await onSave(toBody(fields, values, mode));
    } catch (caught) {
      setFailure(caught);
      const fieldErrors = Array.isArray(caught?.details?.errors) ? caught.details.errors : Array.isArray(caught?.details) ? caught.details : [];
      const mapped = {};
      for (const entry of fieldErrors) if (entry?.field) mapped[entry.field] = entry.message;
      if (Object.keys(mapped).length) setErrors((previous) => ({ ...previous, ...mapped }));
    } finally {
      setBusy(false);
    }
  };

  const errorCount = Object.keys(errors).length;

  return (
    <Modal
      open={open}
      onClose={onClose}
      title={title}
      size={viewing ? 'large' : 'medium'}
      headerMeta={record?.id && mode !== 'create' && mode !== 'duplicate' ? <CopyableId value={record.id} /> : null}
      footer={
        viewing ? (
          <button type="button" className="button-secondary" onClick={onClose}>
            {t('warden.common.close')}
          </button>
        ) : (
          <>
            <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
              {t('warden.common.cancel')}
            </button>
            <KeepFocusButton type="submit" form="warden-record-form" className="button-primary" disabled={busy}>
              {busy ? t('warden.common.saving') : t('warden.common.save')}
            </KeepFocusButton>
          </>
        )
      }
    >
      {viewing ? (
        <div className="stack">
          {readOnlyReason ? <p className="banner banner-info">{readOnlyReason}</p> : null}
          <dl className="detail-grid">
            {shown.map((field) => (
              <React.Fragment key={field.name}>
                <dt>{t(field.labelKey)}</dt>
                <dd className={field.mono && !isIdField(field) ? 'mono break-all' : undefined}>{displayValue(t, formatters, field, record?.[field.name])}</dd>
              </React.Fragment>
            ))}
            <dt>{t('warden.fields.created')}</dt>
            <dd>{record?.createdUtc ? formatters.dateTime(record.createdUtc) : t('warden.common.none')}</dd>
            <dt>{t('warden.fields.updated')}</dt>
            <dd>{record?.lastUpdateUtc ? formatters.dateTime(record.lastUpdateUtc) : t('warden.common.none')}</dd>
          </dl>
          <Collapsible title={t('warden.common.rawJson')} defaultOpen={false}>
            <JsonViewer value={record} />
          </Collapsible>
        </div>
      ) : (
        <form id="warden-record-form" className="stack" onSubmit={save} noValidate>
          {errorCount ? (
            <div className="banner banner-warning" role="alert">
              {t('warden.form.fixErrors', { count: errorCount })}
            </div>
          ) : null}
          {failure ? <FailureState error={failure} /> : null}
          {shown.map((field) => (
            <FieldControl
              key={field.name}
              field={field}
              value={values[field.name]}
              disabled={busy || field.readOnly}
              error={errors[field.name]}
              onChange={(next) => setValues((previous) => ({ ...previous, [field.name]: next }))}
            />
          ))}
        </form>
      )}
    </Modal>
  );
}
