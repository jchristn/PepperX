/**
 * ESLint flat configuration.
 *
 * Deliberately narrow: the rules here catch mistakes a reviewer would not (unused variables, missing
 * hook dependencies, keys on list items), and nothing here enforces formatting; that is not worth
 * arguing with a linter about.
 */

import js from '@eslint/js';
import globals from 'globals';
import react from 'eslint-plugin-react';
import reactHooks from 'eslint-plugin-react-hooks';

import noHardcodedStrings from './eslint/no-hardcoded-strings.js';

/**
 * Words that stay untranslated on purpose (product names and protocol names; see I18N_GLOSSARY.md).
 */
export const UNTRANSLATED = ['PepperX', 'PepperX Warden', 'Warden', 'JSON', 'curl', 'GitHub', 'OpenAPI', 'RESP', 'S3', 'MCP', 'REST', 'gRPC', 'OK'];

export default [
  { ignores: ['dist/**', 'node_modules/**', 'qa/**', 'scripts/**', 'eslint/**'] },

  js.configs.recommended,

  {
    files: ['src/**/*.{js,jsx}'],
    languageOptions: {
      ecmaVersion: 2023,
      sourceType: 'module',
      globals: { ...globals.browser },
      parserOptions: { ecmaFeatures: { jsx: true } },
    },
    settings: { react: { version: 'detect' } },
    plugins: { react, 'react-hooks': reactHooks },
    rules: {
      ...react.configs.flat.recommended.rules,
      ...reactHooks.configs.recommended.rules,

      // The JSX transform makes the React import unnecessary, and prop-types duplicate what the
      // components already document.
      'react/react-in-jsx-scope': 'off',
      'react/prop-types': 'off',

      'no-unused-vars': ['error', { argsIgnorePattern: '^_', varsIgnorePattern: '^_' }],
      'no-console': ['warn', { allow: ['warn', 'error'] }],
      eqeqeq: ['error', 'smart'],
      'react/no-array-index-key': 'warn',
    },
  },

  // Hard-coded UI text (W16.9). Tests may render literal text on purpose.
  {
    files: ['src/**/*.jsx'],
    ignores: [
      'src/**/__tests__/**',
      // Copied PepperX views whose only literals are code samples and command names (FT.AGGREGATE, HASH, a JSON
      // `null`, schema and filter placeholders). Revisit when W16.6 brings them onto the data plane.
      'src/components/values/JsonTree.jsx',
      'src/views/ObjectsView.jsx',
      'src/views/QueryView.jsx',
      'src/views/RequestHistoryView.jsx',
    ],
    plugins: { warden: { rules: { 'no-hardcoded-strings': noHardcodedStrings } } },
    rules: { 'warden/no-hardcoded-strings': ['error', { allow: UNTRANSLATED }] },
  },

  {
    files: ['src/**/__tests__/**/*.{js,jsx}'],
    languageOptions: { globals: { ...globals.browser, ...globals.node } },
  },
];
