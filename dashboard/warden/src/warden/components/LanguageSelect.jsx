/**
 * Language selector, shown on the login page and in the topbar (I18N.md, Language Selection). Lists autonyms.
 * Pseudo-locales appear only in development builds.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import { GlobeIcon } from '@components/Icons.jsx';
import { currentLocale, setLocale } from '../../i18n/index.js';
import { selectableLocales } from '../../i18n/localeRegistry.js';

export default function LanguageSelect({ id = 'warden-language' }) {
  // useTranslation re-renders this component when the language changes.
  const { t } = useTranslation();
  const active = currentLocale();

  return (
    <label className="topbar-locale" htmlFor={id}>
      <GlobeIcon size={16} />
      <span className="visually-hidden">{t('warden.shell.language')}</span>
      <select id={id} value={active} onChange={(event) => void setLocale(event.target.value)} title={t('warden.shell.language')}>
        {selectableLocales().map((entry) => (
          <option key={entry.code} value={entry.code}>
            {entry.nativeName}
          </option>
        ))}
      </select>
    </label>
  );
}
