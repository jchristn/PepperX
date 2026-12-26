/**
 * The Files section of a container (design/files/UX.md): `ContainerFilesFields` in the create dialog, folded because the
 * defaults suit most, and `ContainerFilesDetails` in the details dialog.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import Collapsible from '@components/Collapsible.jsx';
import PermissionBits, { PermissionEditor } from '@components/files/PermissionBits.jsx';
import { Field } from '@components/FilterBar.jsx';
import { MAX_OWNER_ID, NAME_CASES, PIECE_SIZES, fileDefaults, isOwnerId, modeText } from '@utils/containerFiles.js';

export function ContainerFilesFields({ draft, settings = null, error = null, onChange }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const defaults = fileDefaults(settings);
  const set = (field, value) => onChange({ ...draft, [field]: value });
  const setDefault = (field, value) => onChange({ ...draft, [field]: value, touched: true });
  const idError = (value) => (isOwnerId(value) ? null : t('files.idInvalid', { max: String(MAX_OWNER_ID) }));

  return (
    <Collapsible title={t('containers.filesSection')} defaultOpen={false}>
      <div className="container-files">
        <Field id="create-piece-bytes" label={t('containers.chunkSize')} hint={t('containers.chunkSizeHint')} error={error}>
          <select id="create-piece-bytes" value={draft.pieceBytes} onChange={(event) => set('pieceBytes', event.target.value)}>
            <option value="">{defaults.isKnown ? t('containers.chunkSizeRecommended', { size: formatters.bytes(defaults.PieceBytes) }) : t('containers.chunkSizeDefault')}</option>
            {PIECE_SIZES.filter((size) => !defaults.isKnown || size !== defaults.PieceBytes).map((size) => (
              <option key={size} value={size}>
                {formatters.bytes(size)}
              </option>
            ))}
          </select>
        </Field>

        <fieldset className="form-field plain-fieldset" aria-describedby="create-name-case-hint">
          <legend>{t('containers.nameCase')}</legend>
          <div className="radio-stack">
            {NAME_CASES.map((value) => (
              <label key={value} className="checkbox-row" htmlFor={`create-name-case-${value}`}>
                <input id={`create-name-case-${value}`} type="radio" name="create-name-case" checked={draft.nameCase === value} onChange={() => set('nameCase', value)} />
                <span>{t(`containers.nameCase${value}`)}</span>
              </label>
            ))}
          </div>
          <p className="field-hint" id="create-name-case-hint">
            {t('containers.nameCaseHint')}
          </p>
        </fieldset>

        <Collapsible title={t('containers.fileDefaults')} defaultOpen={false}>
          <div className="container-files">
            {defaults.isKnown || draft.touched ? (
              <p className="field-hint">{t('containers.fileDefaultsSummary', { uid: draft.uid, gid: draft.gid, fileMode: modeText(draft.fileMode), directoryMode: modeText(draft.directoryMode) })}</p>
            ) : (
              <p className="field-hint">{t('containers.fileDefaultsFollow')}</p>
            )}
            <div className="form-columns">
              <Field id="create-files-uid" label={t('containers.defaultOwner')} error={idError(draft.uid)}>
                <input id="create-files-uid" type="text" inputMode="numeric" value={draft.uid} onChange={(event) => setDefault('uid', event.target.value)} />
              </Field>
              <Field id="create-files-gid" label={t('containers.defaultGroup')} error={idError(draft.gid)}>
                <input id="create-files-gid" type="text" inputMode="numeric" value={draft.gid} onChange={(event) => setDefault('gid', event.target.value)} />
              </Field>
            </div>
            <p className="field-hint">{t('containers.defaultOwnerHint')}</p>
            <PermissionEditor id="create-file-mode" legend={t('containers.defaultFileMode')} value={draft.fileMode} onChange={(mode) => setDefault('fileMode', mode)} />
            <PermissionEditor id="create-directory-mode" legend={t('containers.defaultDirectoryMode')} value={draft.directoryMode} onChange={(mode) => setDefault('directoryMode', mode)} />
          </div>
        </Collapsible>
      </div>
    </Collapsible>
  );
}

/** The file settings of a container. The node's copy also lists its exports and shares; Warden has the Shares page. */
export function ContainerFilesDetails({ container }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const defaults = fileDefaults();
  // An older controller sends none of these.
  if (!container.PieceBytes && !container.NameCase) return null;
  return (
    <>
      <h3 className="detail-heading">{t('containers.filesSection')}</h3>
      <dl className="detail-grid">
        <dt>{t('containers.chunkSize')}</dt>
        <dd>{formatters.bytes(container.PieceBytes ?? defaults.PieceBytes)}</dd>
        <dt>{t('containers.nameCase')}</dt>
        <dd>{t(`containers.nameCase${container.NameCase ?? 'Sensitive'}Short`)}</dd>
        {[
          ['containers.defaultOwner', container.DefaultUid],
          ['containers.defaultGroup', container.DefaultGid],
        ].map(([label, value]) => (
          <React.Fragment key={label}>
            <dt>{t(label)}</dt>
            <dd>{value ?? <span className="muted">{t('containers.followsSettings')}</span>}</dd>
          </React.Fragment>
        ))}
        {[
          ['containers.defaultFileMode', container.DefaultFileMode],
          ['containers.defaultDirectoryMode', container.DefaultDirectoryMode],
        ].map(([label, value]) => (
          <React.Fragment key={label}>
            <dt>{t(label)}</dt>
            <dd>{value === undefined || value === null ? <span className="muted">{t('containers.followsSettings')}</span> : <PermissionBits mode={value} />}</dd>
          </React.Fragment>
        ))}
      </dl>
    </>
  );
}
