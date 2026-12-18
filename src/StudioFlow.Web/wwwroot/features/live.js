import { preserveChoices } from './queue.js';
import { preserveRunTab } from './run-tabs.js';
import { refreshRunner } from './runner.js';

function showChecklist(node, all) {
  const button = node.querySelector('#toggle-checklist');
  button.setAttribute('aria-expanded', String(all));
  button.textContent = all ? 'Collapse checklist' : 'View full checklist';
  const steps = node.querySelector('#setup-steps');
  steps.classList.toggle('show-all', all);
  for (const group of steps.querySelectorAll('.phase')) {
    if (group.classList.contains('step')) {
      if (!all) group.open = group.classList.contains('focused');
      continue;
    }
    group.open = all || group.dataset.active === 'yes';
    if (!all && group.open) group.querySelector('.step.focused, .step:last-child').open = true;
  }
}

document.addEventListener('click', (event) => {
  const button = event.target.closest('#toggle-checklist');
  if (button) showChecklist(button.closest('[data-setup]'), button.getAttribute('aria-expanded') !== 'true');
});

export function watch(node, runner) {
  const { key, feature } = (node ?? runner).dataset;
  const setup = node?.hasAttribute('data-setup');
  const query = !node ? '?view=runner' : setup ? '?view=setup' : feature ? '?id=' + feature : '';
  const channel = new EventSource('/events/' + key + query);
  let updating = false;
  let pending = false;
  const message = (text) => {
    const output = node?.querySelector('#local-updates');
    if (output) output.textContent = text;
  };
  const refresh = async () => {
    if (updating) {
      pending = true;
      return;
    }
    updating = true;
    try {
      const response = await fetch(location.href, {
        cache: 'no-store',
        headers: { 'X-StudioFlow-Live': '1' },
      });
      if (!response.ok) throw new Error();
      const next = new DOMParser()
        .parseFromString(await response.text(), 'text/html')
        .querySelector('[data-live]');
      if (!next || next.dataset.key !== key) throw new Error();
      if (setup) {
        if (node.dataset.stamp === next.dataset.stamp) return message('');
        if (node.querySelector('#update-project'))
          return message('Setup changed. Check progress and review the latest settings before saving.');
        const changed = [...node.querySelectorAll('input:not([type=hidden])')].some(
          (input) => input.value !== input.defaultValue,
        );
        if (changed)
          return message('Setup changed. Your edits are still here. Check progress before saving.');
        if (node.querySelector('#setup-steps.show-all')) showChecklist(next, true);
        // Keep the locally verified optional link. A progress signal doesn't need a new board request.
        const tracking = node.querySelector('.setup-story');
        if (tracking && tracking.dataset.id === next.querySelector('.setup-story')?.dataset.id) {
          tracking.querySelector('input[name="stamp"]').value = next.dataset.stamp;
          next.querySelector('.setup-story')?.replaceWith(tracking);
        }
      }
      const focus = document.activeElement;
      const sameStep = next.dataset.current === node.dataset.current;
      const controls = 'details[id], input[id], select[name="target"][id], .ticket-scope-filter select[id]';
      for (const element of node.querySelectorAll(controls)) {
        const replacement = next.querySelector('#' + CSS.escape(element.id));
        if (!replacement) continue;
        if (element.tagName === 'DETAILS' && sameStep) replacement.open = element.open;
        if (element.type === 'checkbox' && element.value === replacement.value)
          replacement.checked = element.checked;
        if (element.type === 'search') replacement.value = element.value;
        if (
          element.tagName === 'SELECT' &&
          (element.name === 'target' || !element.selectedOptions[0]?.defaultSelected) &&
          [...replacement.options].some((o) => o.value === element.value && !o.disabled)
        )
          replacement.value = element.value;
      }
      preserveChoices(node, next);
      preserveRunTab(node, next);
      const wasInside = node.contains(focus);
      // Keep a pending clipboard response and its fallback only for an unchanged draft.
      for (const button of node.querySelectorAll('button[id][data-copy-fallback]')) {
        const fresh = next.querySelector('#' + CSS.escape(button.id));
        if (!fresh || fresh.disabled || fresh.dataset.copy !== button.dataset.copy) continue;
        const text = '#' + CSS.escape(button.dataset.copyFallback);
        if (node.querySelector(text)?.hidden === false) next.querySelector(text)?.removeAttribute('hidden');
        fresh.replaceWith(button);
      }
      node.replaceWith(next);
      node = next;
      node.querySelector('[data-filter]')?.dispatchEvent(new Event('input', { bubbles: true }));
      if (wasInside && focus.id) {
        const target = document.getElementById(focus.id);
        (target?.getClientRects().length ? target : node.querySelector('[aria-current="step"]'))?.focus({
          preventScroll: true,
        });
      }
    } catch {
      message('Local update failed. Rechecking…');
    } finally {
      updating = false;
      if (pending) {
        pending = false;
        refresh();
      }
    }
  };
  channel.onmessage = ({ data }) => {
    const signals = data.split(',');
    if (runner && signals.some((s) => ['connected', 'runner', 'runs', 'visibility'].includes(s)))
      refreshRunner();
    if (
      node &&
      signals.some(
        (s) =>
          s === 'connected' ||
          (setup ? s === 'setup' : s !== 'runner' || node.hasAttribute('data-queue-sensitive')),
      )
    )
      refresh();
  };
  channel.onerror = () => message('Reconnecting to local updates…');
  window.addEventListener(
    'pagehide',
    () => {
      channel.close();
      window.addEventListener(
        'pageshow',
        (event) => {
          if (event.persisted) watch(node, runner);
        },
        { once: true },
      );
    },
    { once: true },
  );
}
