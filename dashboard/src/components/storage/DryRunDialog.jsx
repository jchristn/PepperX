/** Work out a rebalance without moving anything, then open the plan. */

import React, { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { Field } from '@components/FilterBar.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import Modal from '@components/Modal.jsx';
import { errorText } from '@utils/storage.js';
import { DialogBanner } from './StorageActionDialog.jsx';

export default function DryRunDialog({ open, tolerance, onClose }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const navigate = useNavigate();
  const [value, setValue] = useState('');
  const [refusal, setRefusal] = useState(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (!open) return;
    setValue(String(tolerance ?? 10));
    setRefusal(null);
  }, [open, tolerance]);

  const percent = Number(value);
  const isValid = value !== '' && percent >= 1 && percent <= 50;

  const submit = async () => {
    if (!isValid || busy) return;
    setBusy(true);
    setRefusal(null);
    try {
      const plan = await client.createRebalancePlan({ tolerancePercent: percent });
      onClose();
      navigate(`/storage/rebalance/${encodeURIComponent(plan.Id)}`, { state: { takesFocus: true } });
    } catch (caught) {
      setRefusal(caught);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={open}
      onClose={onClose}
      size="small"
      title={t('storage.rebalance.dryRunTitle')}
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton className="button-primary" onClick={() => void submit()} disabled={!isValid || busy} aria-describedby={refusal ? 'dry-run-refusal' : undefined}>
            {busy ? t('common.loading') : t('storage.rebalance.dryRunConfirm')}
          </KeepFocusButton>
        </>
      }
    >
      {refusal ? <DialogBanner id="dry-run-refusal">{errorText(t, refusal, { conflict: t('storage.reason.planRunning') })}</DialogBanner> : null}
      <p>{t('storage.rebalance.dryRunMessage')}</p>
      <Field id="dry-run-tolerance" label={`${t('storage.rebalance.tolerance')} (%)`} hint={t('storage.rebalance.toleranceHint')}>
        <input
          id="dry-run-tolerance"
          type="number"
          min="1"
          max="50"
          step="any"
          value={value}
          aria-invalid={!isValid}
          onChange={(event) => setValue(event.target.value)}
          onKeyDown={(event) => {
            if (event.key === 'Enter') void submit();
          }}
        />
      </Field>
    </Modal>
  );
}
