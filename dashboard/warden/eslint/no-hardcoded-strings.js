/**
 * ESLint rule: user-visible text in JSX must come from `t()` (W16.9, I18N.md "newly introduced hard-coded UI strings").
 *
 * Reports JSX text that contains a letter, and string literals in the attributes a user or a screen reader sees
 * (`title`, `aria-label`, `placeholder`, `alt`, `label`, and friends). Text made only of digits, punctuation,
 * and symbols passes, and so do the names in `allow` (product names and protocol words that stay untranslated by
 * policy, listed in the glossary).
 */

const VISIBLE_ATTRIBUTES = new Set([
  'title',
  'aria-label',
  'aria-description',
  'aria-placeholder',
  'aria-roledescription',
  'aria-valuetext',
  'placeholder',
  'alt',
  'label',
]);

const LETTER = /\p{L}/u;

function stringOf(node) {
  if (!node) return null;
  if (node.type === 'Literal' && typeof node.value === 'string') return node.value;
  if (node.type === 'TemplateLiteral' && node.expressions.length === 0) return node.quasis[0].value.cooked;
  if (node.type === 'JSXExpressionContainer') return stringOf(node.expression);
  return null;
}

export default {
  meta: {
    type: 'problem',
    docs: { description: 'Disallow user-visible text in JSX that does not come from the i18n layer.' },
    schema: [
      {
        type: 'object',
        properties: { allow: { type: 'array', items: { type: 'string' } } },
        additionalProperties: false,
      },
    ],
    messages: {
      text: 'Hard-coded UI text "{{text}}": use t() and add the key to every catalog.',
      attribute: 'Hard-coded "{{name}}" text "{{text}}": use t() and add the key to every catalog.',
    },
  },
  create(context) {
    const allow = new Set((context.options[0] && context.options[0].allow) || []);
    const visible = (text) => {
      const trimmed = String(text).replace(/\s+/g, ' ').trim();
      return trimmed && LETTER.test(trimmed) && !allow.has(trimmed) ? trimmed : null;
    };

    return {
      JSXText(node) {
        const text = visible(node.value);
        if (text) context.report({ node, messageId: 'text', data: { text } });
      },
      JSXExpressionContainer(node) {
        // `{'Text'}` as a child is still JSX text.
        if (node.parent && node.parent.type === 'JSXAttribute') return;
        const text = visible(stringOf(node.expression) ?? '');
        if (text) context.report({ node, messageId: 'text', data: { text } });
      },
      JSXAttribute(node) {
        const name = node.name && node.name.type === 'JSXIdentifier' ? node.name.name : null;
        if (!name || !VISIBLE_ATTRIBUTES.has(name)) return;
        const text = visible(stringOf(node.value) ?? '');
        if (text) context.report({ node, messageId: 'attribute', data: { name, text } });
      },
    };
  },
};
