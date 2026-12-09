/**
 * Central locale registry.
 *
 * Adding a language means adding an entry here and a catalog in `resources.js`; no application
 * logic changes.
 */

/** Key under which the selected locale is persisted. */
export const STORAGE_KEY = 'pepperx.locale';

/** Locale used when nothing else resolves. */
export const DEFAULT_LOCALE = 'en';

/**
 * Supported locales, keyed by BCP 47 code.
 *
 * `nativeName` is what the selector shows; people recognize their own language faster in its own
 * script than in English.
 */
export const LOCALES = {
  en: { code: 'en', englishName: 'English', nativeName: 'English', dir: 'ltr', fallback: null },
  es: { code: 'es', englishName: 'Spanish', nativeName: 'Español', dir: 'ltr', fallback: 'en' },
  fr: { code: 'fr', englishName: 'French', nativeName: 'Français', dir: 'ltr', fallback: 'en' },
  de: { code: 'de', englishName: 'German', nativeName: 'Deutsch', dir: 'ltr', fallback: 'en' },
  zh: { code: 'zh', englishName: 'Chinese (Simplified)', nativeName: '中文', dir: 'ltr', fallback: 'en' },
  ja: { code: 'ja', englishName: 'Japanese', nativeName: '日本語', dir: 'ltr', fallback: 'en' },
};

/**
 * Pseudo-locales (W16.9): `en-XA` stretches every string by about 40 percent inside brackets to expose clipping,
 * and `ar-XB` renders right to left to expose layout that assumes LTR. Generated from English at startup, never
 * shipped as catalogs, and offered in the selector only in development builds and tests.
 */
export const PSEUDO_LOCALES = {
  'en-XA': { code: 'en-XA', englishName: 'Pseudo (long)', nativeName: '[Ƥşḗŭḓǿ ŀǿƞɠ]', dir: 'ltr', fallback: 'en', pseudo: 'expand' },
  'ar-XB': { code: 'ar-XB', englishName: 'Pseudo (RTL)', nativeName: 'Pseudo RTL', dir: 'rtl', fallback: 'en', pseudo: 'rtl' },
};

/** Whether pseudo-locales are available: development builds and tests only. */
export function pseudoLocalesEnabled() {
  try {
    return Boolean(import.meta.env?.DEV);
  } catch {
    return false;
  }
}

/** Every locale the app can switch to in this build. */
export function allLocales() {
  return pseudoLocalesEnabled() ? { ...LOCALES, ...PSEUDO_LOCALES } : LOCALES;
}

/** Locale codes in the order the selector should list them. */
export const LOCALE_CODES = Object.keys(LOCALES);

/** Locales for the selector, autonyms first, pseudo-locales last in development. */
export function selectableLocales() {
  return Object.values(allLocales());
}

/**
 * Map an arbitrary locale string onto a supported code.
 *
 * Browsers report region-qualified locales (`de-AT`, `ja-JP`), so an exact match is tried first and
 * the language subtag second.
 */
export function normalizeLocale(value) {
  if (!value) return DEFAULT_LOCALE;
  const locales = allLocales();
  if (locales[value]) return value;

  const match = Object.keys(locales).find((code) => code.toLowerCase() === String(value).toLowerCase());
  if (match) return match;

  const [language] = String(value).split('-');
  if (LOCALES[language]) return language;
  return DEFAULT_LOCALE;
}

/** Text direction for a locale. */
export function directionFor(locale) {
  return allLocales()[normalizeLocale(locale)]?.dir ?? 'ltr';
}

/** Apply the locale to the document root so CSS and assistive technology follow it. */
export function applyDocumentLocale(locale) {
  const normalized = normalizeLocale(locale);
  if (typeof document === 'undefined') return normalized;

  document.documentElement.lang = normalized;
  document.documentElement.dir = directionFor(normalized);
  return normalized;
}
