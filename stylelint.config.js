export default {
  extends: ['stylelint-config-standard'],
  rules: {
    'selector-id-pattern': null,
    'no-descending-specificity': null,
    'color-no-invalid-hex': true,
    'selector-class-pattern': '^[a-z][a-z0-9-]*$',
  },
};
