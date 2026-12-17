import { watch } from './features/live.js';

const live = document.querySelector('[data-live]');
const runner = document.querySelector('#project-runner');
if (live || runner) watch(live, runner);
if (/^#story-\d+$/.test(location.hash)) {
  const story = document.getElementById(location.hash.slice(1));
  for (let node = story; node; node = node.parentElement) if (node.tagName === 'DETAILS') node.open = true;
  story?.scrollIntoView({ block: 'start' });
}
document.addEventListener('change', (event) => {
  if (event.target.matches('[data-navigate]')) location.assign(event.target.value);
});
document.addEventListener('click', async (event) => {
  const item = event.target.closest('button, a');
  if (!item) return;
  if (item.dataset.dialog) document.getElementById(item.dataset.dialog).showModal();
  if (item.hasAttribute('data-dismiss')) item.closest('dialog').close();
  if (item.dataset.copy) {
    const text = item.firstChild.textContent;
    try {
      await navigator.clipboard.writeText(item.dataset.copy);
      item.firstChild.textContent =
        item.dataset.copied ?? (item.id === 'copy-thread' ? 'Thread ID copied' : 'Command copied');
    } catch {
      if (item.dataset.copyFallback) document.getElementById(item.dataset.copyFallback).hidden = false;
      item.firstChild.textContent = 'Select and copy the text instead';
    }
    setTimeout(() => {
      item.firstChild.textContent = text;
    }, 1800);
  }
  if (item.hasAttribute('data-reveal')) {
    const target = document.getElementById(item.hash.slice(1));
    if (target) {
      for (let node = target; node; node = node.parentElement)
        if (node.tagName === 'DETAILS') node.open = true;
      event.preventDefault();
      history.replaceState(history.state, '', item.hash);
      const destination = target.querySelector('summary') ?? target;
      target.scrollIntoView({ block: 'start' });
      destination.focus({ preventScroll: true });
    }
  }
});
document.addEventListener('input', (event) => {
  const filter = event.target.dataset.filter;
  if (!filter) return;
  for (const row of document.getElementById(filter).children) {
    row.hidden = !row.textContent.toLowerCase().includes(event.target.value.trim().toLowerCase());
  }
});
if (document.querySelector('[data-wizard]')) import('./onboarding/register.js');
