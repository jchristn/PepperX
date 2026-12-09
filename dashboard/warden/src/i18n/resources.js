/**
 * Translation catalogs.
 *
 * One JSON file per supported locale, in the shape i18next expects. English is the source of truth;
 * every other catalog mirrors its key structure exactly.
 *
 * The Warden strings live in `warden/<locale>.json` and are merged under the `warden` key, so the PepperX
 * catalogs copied from `dashboard/` stay easy to diff against their source (PARITY.md). Development builds and
 * tests also get the two pseudo-locales, generated from English.
 */

import en from './en.json';
import es from './es.json';
import fr from './fr.json';
import de from './de.json';
import zh from './zh.json';
import ja from './ja.json';
import wardenEn from './warden/en.json';
import wardenEs from './warden/es.json';
import wardenFr from './warden/fr.json';
import wardenDe from './warden/de.json';
import wardenZh from './warden/zh.json';
import wardenJa from './warden/ja.json';
import { expand, pseudoCatalog, rtl } from './pseudo.js';
import { pseudoLocalesEnabled } from './localeRegistry.js';

const merge = (base, warden) => ({ ...base, warden });

/** Catalogs keyed by locale code, in the shape i18next expects. */
const resources = {
  en: { translation: merge(en, wardenEn) },
  es: { translation: merge(es, wardenEs) },
  fr: { translation: merge(fr, wardenFr) },
  de: { translation: merge(de, wardenDe) },
  zh: { translation: merge(zh, wardenZh) },
  ja: { translation: merge(ja, wardenJa) },
};

if (pseudoLocalesEnabled()) {
  resources['en-XA'] = { translation: pseudoCatalog(resources.en.translation, expand) };
  resources['ar-XB'] = { translation: pseudoCatalog(resources.en.translation, rtl) };
}

export default resources;
