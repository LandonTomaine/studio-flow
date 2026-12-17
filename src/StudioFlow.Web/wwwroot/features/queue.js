const selected = (field) => field.selectedOptions[0]?.textContent ?? '';
function describe(choices) {
  const { model, effort, reviewer } = choices.closest('form').elements;
  const hint = choices.querySelector('[data-choice-hint]');
  for (const option of effort.querySelectorAll('[data-models]')) {
    const compatible = !!model.value && option.dataset.models.split(' ').includes(model.value);
    option.hidden = option.disabled = !compatible && !option.selected;
  }
  const invalid =
    effort.value &&
    (!model.value || !effort.selectedOptions[0].dataset.models?.split(' ').includes(model.value));
  const manual = reviewer.querySelector('[data-requires-auto]');
  const restricted =
    !!manual?.dataset.requiresAuto &&
    (!model.value || manual.dataset.requiresAuto.split(' ').includes(model.value));
  if (manual) manual.disabled = manual.hidden = restricted && !manual.selected;
  const unavailable = (field) => field.selectedOptions[0]?.hasAttribute('data-unavailable');
  const modelError = unavailable(model) ? 'Choose an available model.' : '';
  const effortError = invalid ? 'Choose a reasoning level supported by this model.' : '';
  const reviewError =
    unavailable(reviewer) || (restricted && manual.selected) ? 'Choose a supported reviewer.' : '';
  model.setCustomValidity(modelError);
  effort.setCustomValidity(effortError);
  reviewer.setCustomValidity(reviewError);
  const error = modelError || effortError || reviewError;
  hint.classList.toggle('warning', !!error);
  hint.textContent =
    error ||
    (!model.value
      ? 'Select a model to see its reasoning levels.'
      : choices.closest('#queue-defaults')
        ? ''
        : 'Changes apply only to this ticket.');
  const ticket = choices.closest('.ticket-settings');
  if (!ticket) return;
  const fields = [model, effort, reviewer];
  const defaults =
    ticket.dataset.defaults === 'yes' && fields.every((field) => field.selectedOptions[0]?.defaultSelected);
  if (defaults) delete choices.dataset.edited;
  // Only an edit opts into an override. A restored, mismatched field must not silently override the summary.
  const restored = ticket.dataset.defaults === 'yes' && !defaults && !choices.dataset.edited;
  choices.closest('form').elements.choiceSource.value = defaults || restored ? 'defaults' : 'ticket';
  const label = ticket.querySelector('[data-choice-label]');
  if (defaults || choices.dataset.edited) {
    label.textContent =
      error || fields.some((field) => !field.value)
        ? 'Review settings before queueing.'
        : [defaults ? 'User defaults' : 'This ticket', ...fields.map(selected)].join(' · ');
  }
  if (restored) label.textContent = 'Review restored choices or reload user defaults.';
  if (error || restored || choices.querySelector('[role=alert]')) ticket.querySelector('details').open = true;
}

// A fast selection or a browser-restored value can precede module startup.
function synchronize() {
  document.querySelectorAll('[data-choices]').forEach(describe);
}
synchronize();
window.addEventListener('pageshow', synchronize);

// A manual draft needs no runner settings. Reveal missing choices only when
// someone actually tries to queue and the browser needs to focus a field.
document.addEventListener(
  'invalid',
  (event) => {
    const options = event.target.closest('details.ticket-options');
    if (options) options.open = true;
  },
  true,
);

document.addEventListener('change', (event) => {
  const choices = event.target.closest('[data-choices]');
  if (!choices) return;
  choices.dataset.edited = 'true';
  describe(choices);
});

// Keep a deliberate, unsent ticket override through SSE refresh. A changed
// default should still reach untouched tickets. Preserve removed choices as
// unavailable so a disappearing option cannot select a different model.
export function preserveChoices(previous, next) {
  for (const choices of previous.querySelectorAll('[data-choices][data-edited]')) {
    const newer = next.querySelector('#' + CSS.escape(choices.id));
    if (!newer) continue;
    for (const prior of choices.querySelectorAll('select')) {
      const field = newer.querySelector('#' + CSS.escape(prior.id));
      if (![...field.options].some((option) => option.value === prior.value)) {
        const unavailable = new Option(prior.value + ' · unavailable', prior.value);
        unavailable.dataset.models = '';
        unavailable.setAttribute('data-unavailable', '');
        field.add(unavailable);
      }
      field.value = prior.value;
    }
    newer.dataset.edited = 'true';
  }
  next.querySelectorAll('[data-choices]').forEach(describe);
}
