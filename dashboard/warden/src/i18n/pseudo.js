/**
 * Pseudo-localization (W16.9, I18N.md "Add pseudo-locales early for expansion and RTL testing").
 *
 * Interpolations (`{{name}}`), nesting (`$t(key)`), and tags (`<0>`) are kept intact so a pseudo string still
 * formats; only the human text around them changes.
 */

const ACCENTED = {
  a: 'ȧ', b: 'ƀ', c: 'ƈ', d: 'ḓ', e: 'ḗ', f: 'ƒ', g: 'ɠ', h: 'ħ', i: 'ī', j: 'ĵ', k: 'ķ', l: 'ŀ', m: 'ḿ',
  n: 'ƞ', o: 'ǿ', p: 'ƥ', q: 'ɋ', r: 'ř', s: 'ş', t: 'ŧ', u: 'ŭ', v: 'ṽ', w: 'ẇ', x: 'ẋ', y: 'ẏ', z: 'ẑ',
  A: 'Ȧ', B: 'Ɓ', C: 'Ƈ', D: 'Ḓ', E: 'Ḗ', F: 'Ƒ', G: 'Ɠ', H: 'Ħ', I: 'Ī', J: 'Ĵ', K: 'Ķ', L: 'Ŀ', M: 'Ḿ',
  N: 'Ƞ', O: 'Ǿ', P: 'Ƥ', Q: 'Ɋ', R: 'Ř', S: 'Ş', T: 'Ŧ', U: 'Ŭ', V: 'Ṽ', W: 'Ẇ', X: 'Ẋ', Y: 'Ẏ', Z: 'Ẑ',
};

const PROTECTED = /(\{\{[^}]+\}\}|\$t\([^)]*\)|<\/?\d+\/?>)/g;

/** Stretch a string by about 40 percent with accented letters, inside brackets. */
export function expand(text) {
  const parts = String(text).split(PROTECTED);
  const body = parts
    .map((part, index) => (index % 2 === 1 ? part : part.replace(/[A-Za-z]/g, (letter) => ACCENTED[letter] || letter)))
    .join('');
  const letters = String(text).replace(PROTECTED, '').replace(/\s/g, '').length;
  const padding = '~'.repeat(Math.ceil(letters * 0.4));
  return `[${body}${padding ? ` ${padding}` : ''}]`;
}

/** Wrap a string in right-to-left embedding marks so it renders RTL. */
export function rtl(text) {
  return `‫${text}‬`;
}

/** Apply a transform to every string leaf of a catalog. */
export function pseudoCatalog(catalog, transform) {
  if (typeof catalog === 'string') return transform(catalog);
  if (!catalog || typeof catalog !== 'object') return catalog;
  const result = Array.isArray(catalog) ? [] : {};
  for (const [key, value] of Object.entries(catalog)) result[key] = pseudoCatalog(value, transform);
  return result;
}
