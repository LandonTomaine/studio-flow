import js from '@eslint/js';
import globals from 'globals';

export default [
  { ignores: ['**/node_modules/**', '**/bin/**', '**/obj/**', '.artifacts/**'] },
  js.configs.recommended,
  {
    files: ['src/StudioFlow.Web/wwwroot/**/*.js'],
    languageOptions: { globals: globals.browser },
    rules: {
      'no-restricted-imports': [
        'error',
        {
          patterns: [
            {
              group: ['**/node_modules/**', 'node:*', '**/src/**', '../../*'],
              message: 'Browser modules must stay in wwwroot.',
            },
          ],
        },
      ],
      'no-eval': 'error',
      'no-implied-eval': 'error',
      'no-restricted-properties': ['error', { property: 'innerHTML', message: 'Use Razor or textContent.' }],
    },
  },
  {
    files: ['tools/**/*.mjs'],
    languageOptions: { globals: { ...globals.node, ...globals.browser } },
  },
];
