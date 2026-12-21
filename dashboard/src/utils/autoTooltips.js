/**
 * Hover tooltips for every control and value, in the current language.
 *
 * Components write a `title` where a tooltip says more than the visible text (icon buttons, menu items with a reason,
 * column headers with an explanation, and so on). Everything else that a pointer can rest on gets the text it is
 * labelled with, so no button, link, dropdown, field, tab, header, cell, badge, or metric is left without one:
 * `aria-label`, the element named by `aria-labelledby`, `data-tooltip`, a field's label or placeholder, or the
 * element's own text. Such titles are recorded in `data-auto-title` and follow the text when it changes, which is how
 * they follow a change of language. A `title` that a component wrote is never replaced.
 *
 * One `MutationObserver` on the document does this for both dashboards, for pages, dialogs, and menus rendered in
 * portals alike. `applyAutoTooltips(root)` runs one pass, for tests.
 */

const SELECTOR = [
  'button',
  'a[href]',
  'select',
  'input:not([type="hidden"])',
  'textarea',
  'summary',
  'label',
  'th',
  'td',
  '[role="tab"]',
  '[role="menuitem"]',
  '[role="button"]',
  '[role="switch"]',
  '[role="option"]',
  '.badge',
  '.chip',
  '.metric',
  '.card-title',
  '.page-title',
].join(',');

const MAX_LENGTH = 300;

function clean(text) {
  const collapsed = String(text || '').replace(/\s+/g, ' ').trim();
  return collapsed.length > MAX_LENGTH ? `${collapsed.slice(0, MAX_LENGTH - 1)}…` : collapsed;
}

function labelledByText(element) {
  const ids = element.getAttribute('aria-labelledby');
  if (!ids) return '';
  return ids
    .split(/\s+/)
    .map((id) => element.ownerDocument.getElementById(id)?.textContent || '')
    .join(' ');
}

function fieldLabel(element) {
  const labels = element.labels ? Array.from(element.labels) : [];
  return labels.map((label) => label.textContent).join(' ');
}

/** The tooltip an element gets when it has none of its own, or '' for none. */
export function describeElement(element) {
  const tag = element.tagName;
  const isField = tag === 'INPUT' || tag === 'SELECT' || tag === 'TEXTAREA';
  const candidates = [
    element.getAttribute('data-tooltip'),
    element.getAttribute('aria-label'),
    labelledByText(element),
    isField ? fieldLabel(element) : '',
    isField ? element.getAttribute('placeholder') : '',
    tag === 'SELECT' ? element.selectedOptions?.[0]?.textContent : '',
    isField ? '' : element.textContent,
  ];
  for (const candidate of candidates) {
    const text = clean(candidate);
    if (text) return text;
  }
  return '';
}

/** One pass over `root`: give every element that should have a tooltip, and has none of its own, its label. */
export function applyAutoTooltips(root = document.body) {
  if (!root?.querySelectorAll) return;
  const elements = root.matches?.(SELECTOR) ? [root, ...root.querySelectorAll(SELECTOR)] : root.querySelectorAll(SELECTOR);
  for (const element of elements) {
    // `data-auto-title` holds the text this module wrote. A title that differs from it was written by a component.
    const marker = element.getAttribute('data-auto-title');
    const title = element.getAttribute('title');
    if (title !== null && (marker === null || title !== marker)) {
      if (marker !== null) element.removeAttribute('data-auto-title');
      continue;
    }
    const text = describeElement(element);
    if (text) {
      if (title !== text) element.setAttribute('title', text);
      if (marker !== text) element.setAttribute('data-auto-title', text);
    } else if (marker !== null) {
      element.removeAttribute('title');
      element.removeAttribute('data-auto-title');
    }
  }
}

let observer = null;

/** Start keeping tooltips on the whole document. Calling it again does nothing. */
export function installAutoTooltips(doc = document) {
  if (observer || typeof MutationObserver === 'undefined' || !doc?.body) return;
  let timer = null;
  const run = () => {
    timer = null;
    observer.disconnect();
    applyAutoTooltips(doc.body);
    observe();
  };
  const schedule = () => {
    if (timer === null) timer = setTimeout(run, 60);
  };
  const observe = () =>
    observer.observe(doc.body, {
      subtree: true,
      childList: true,
      characterData: true,
      attributes: true,
      attributeFilter: ['aria-label', 'aria-labelledby', 'placeholder', 'data-tooltip', 'title'],
    });
  observer = new MutationObserver(schedule);
  observe();
  schedule();
}
