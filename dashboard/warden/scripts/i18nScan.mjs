/**
 * Static checks over the translation catalogs and the source tree (W16.9, I18N.md "Testing, CI, And Workflow").
 *
 * - Missing: a `t('some.key')` call whose key is not in the English catalog.
 * - Orphan: an English key that no source file references.
 * - Catalog parity: every locale has exactly the English key set (also asserted by the copied PepperX test).
 * - Encoding: catalogs are valid UTF-8 JSON with no replacement characters and no em-dashes or en-dashes.
 *
 * Hard-coded strings are an ESLint rule (`eslint/no-hardcoded-strings.js`) because it needs the JSX tree.
 *
 * A key counts as referenced when it appears as a whole string literal anywhere in the source (so a navigation
 * table holding `labelKey: 'nav.home'` counts), or when it starts with the static prefix of a template literal or
 * concatenation (`t(\`warden.enum.${family}.${value}\`)` covers every `warden.enum.` key). Plural forms count through
 * their base key. Plain Node: runs in the CLI and in Vitest.
 */

import fs from 'node:fs';
import path from 'node:path';

const PLURAL_SUFFIX = /_(zero|one|two|few|many|other)$/;
const SOURCE_FILE = /\.(js|jsx|mjs)$/;

/** Flatten a nested catalog into dotted keys. */
export function flattenKeys(catalog, prefix = '') {
  const keys = [];
  for (const [name, value] of Object.entries(catalog)) {
    const key = prefix ? `${prefix}.${name}` : name;
    if (value && typeof value === 'object') keys.push(...flattenKeys(value, key));
    else keys.push(key);
  }
  return keys;
}

/** Every source file under `root`, skipping tests (tests may name keys that do not exist on purpose). */
export function sourceFiles(root) {
  const files = [];
  const walk = (directory) => {
    for (const entry of fs.readdirSync(directory, { withFileTypes: true })) {
      const full = path.join(directory, entry.name);
      if (entry.isDirectory()) {
        if (entry.name !== '__tests__' && entry.name !== 'node_modules') walk(full);
      } else if (SOURCE_FILE.test(entry.name)) {
        files.push(full);
      }
    }
  };
  walk(root);
  return files;
}

/** Literals and dynamic prefixes found in the given source texts. */
export function collectReferences(texts) {
  const literals = new Set();
  const prefixes = new Set();
  for (const text of texts) {
    for (const match of text.matchAll(/['"`]([A-Za-z][\w-]*(?:\.[\w-]+)+)['"`]/g)) literals.add(match[1]);
    for (const match of text.matchAll(/`([A-Za-z][\w-]*\.[\w.-]*)\$\{/g)) prefixes.add(match[1]);
    for (const match of text.matchAll(/['"]([A-Za-z][\w-]*\.[\w.-]*)['"]\s*\+/g)) prefixes.add(match[1]);
    // `wireText(t, 'cluster.backendName', value)` (utils/storage.js) appends the value of the API to the prefix.
    for (const match of text.matchAll(/\bwireText\(\s*t,\s*['"]([\w.-]+)['"]/g)) prefixes.add(`${match[1]}.`);
  }
  return { literals, prefixes };
}

/** Keys passed to `t('...')` or `i18n.t('...')` as a plain literal, with the file they came from. */
export function collectTranslationCalls(files) {
  const calls = [];
  for (const file of files) {
    const text = fs.readFileSync(file, 'utf8');
    for (const match of text.matchAll(/\bt\(\s*(['"])([^'"]+)\1/g)) calls.push({ file, key: match[2] });
  }
  return calls;
}

/** Keys called in source that the English catalog lacks. */
export function findMissing(calls, keys) {
  const known = new Set(keys);
  const pluralBases = new Set(keys.filter((key) => PLURAL_SUFFIX.test(key)).map((key) => key.replace(PLURAL_SUFFIX, '')));
  return calls.filter(({ key }) => !known.has(key) && !pluralBases.has(key));
}

/** English keys that nothing references. */
export function findOrphans(keys, { literals, prefixes }) {
  const prefixList = [...prefixes];
  return keys.filter((key) => {
    const base = key.replace(PLURAL_SUFFIX, '');
    if (literals.has(key) || literals.has(base)) return false;
    return !prefixList.some((prefix) => key.startsWith(prefix));
  });
}

/** Locales whose key set differs from English, with the differences. */
export function findCatalogDrift(catalogs, sourceLocale = 'en') {
  const source = new Set(flattenKeys(catalogs[sourceLocale]));
  const drift = [];
  for (const [locale, catalog] of Object.entries(catalogs)) {
    if (locale === sourceLocale) continue;
    const keys = new Set(flattenKeys(catalog));
    const missing = [...source].filter((key) => !keys.has(key));
    const extra = [...keys].filter((key) => !source.has(key));
    if (missing.length || extra.length) drift.push({ locale, missing, extra });
  }
  return drift;
}

/** Problems with a catalog file's bytes: invalid UTF-8, replacement characters, or banned dashes. */
export function encodingProblems(file) {
  const bytes = fs.readFileSync(file);
  const problems = [];
  let text;
  try {
    text = new TextDecoder('utf-8', { fatal: true }).decode(bytes);
  } catch {
    return [`${path.basename(file)}: not valid UTF-8`];
  }
  if (text.includes('�')) problems.push(`${path.basename(file)}: contains U+FFFD (a corrupted character)`);
  if (/[\u2013\u2014]/.test(text)) problems.push(`${path.basename(file)}: contains an em-dash or en-dash`);
  try {
    JSON.parse(text);
  } catch (error) {
    problems.push(`${path.basename(file)}: ${error.message}`);
  }
  return problems;
}

/** Literal `warden.a.b` keys used outside `t(...)` (form field `labelKey`s, config `deleteLabelKey`s) that English lacks. */
export function findMissingLiterals(literals, keys) {
  const known = new Set(keys);
  const pluralBases = new Set(keys.filter((key) => PLURAL_SUFFIX.test(key)).map((key) => key.replace(PLURAL_SUFFIX, '')));
  return [...literals].filter((key) => /^warden\.\w+\.[\w.]+$/.test(key) && !known.has(key) && !pluralBases.has(key)).sort();
}

/** Read one directory's `<locale>.json` catalogs, recording encoding problems. */
function readCatalogs(directory, encoding) {
  const catalogs = {};
  if (!fs.existsSync(directory)) return catalogs;
  for (const name of fs.readdirSync(directory).filter((entry) => entry.endsWith('.json'))) {
    const file = path.join(directory, name);
    const problems = encodingProblems(file);
    encoding.push(...problems);
    if (!problems.some((problem) => problem.includes('not valid') || problem.includes('JSON'))) catalogs[name.replace(/\.json$/, '')] = JSON.parse(fs.readFileSync(file, 'utf8'));
  }
  return catalogs;
}

/**
 * Run every check against an app's `src` directory. Warden's own strings live in `i18n/warden/<locale>.json` and are
 * merged under the `warden` key, exactly as `i18n/resources.js` does at run time.
 */
export function runChecks(srcRoot) {
  const i18nDir = path.join(srcRoot, 'i18n');
  const encoding = [];
  const catalogs = readCatalogs(i18nDir, encoding);
  const wardenCatalogs = readCatalogs(path.join(i18nDir, 'warden'), encoding);
  for (const [locale, catalog] of Object.entries(wardenCatalogs)) {
    catalogs[locale] = { ...(catalogs[locale] || {}), warden: catalog };
  }

  const keys = flattenKeys(catalogs.en || {});
  const files = sourceFiles(srcRoot);
  const texts = files.map((file) => fs.readFileSync(file, 'utf8'));
  const references = collectReferences(texts);
  const missing = findMissing(collectTranslationCalls(files), keys).map(({ file, key }) => ({
    file: path.relative(srcRoot, file),
    key,
  }));
  for (const key of findMissingLiterals(references.literals, keys)) {
    if (!missing.some((entry) => entry.key === key)) missing.push({ file: '(literal)', key });
  }
  const orphans = findOrphans(keys, references);
  const drift = findCatalogDrift(catalogs);
  return { keys: keys.length, missing, orphans, drift, encoding };
}
