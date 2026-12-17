function selectTab(group, chosen, focus = false) {
  for (const tab of group.querySelectorAll('[role="tab"]')) {
    const selected = tab.id === chosen;
    tab.setAttribute('aria-selected', String(selected));
    tab.tabIndex = selected ? 0 : -1;
    group.querySelector('#' + CSS.escape(tab.getAttribute('aria-controls'))).hidden = !selected;
    if (selected && focus) tab.focus();
  }
}

function showPage(panel, wanted, anchor) {
  const entries = [...panel.querySelectorAll('[data-page-entry]')];
  const size = Number(panel.dataset.pageSize);
  const pages = Math.max(1, Math.ceil(entries.length / size));
  // Keep the first visible older entry when new events arrive above it.
  const anchored = anchor ? entries.findIndex((entry) => entry.dataset.pageEntry === anchor) : -1;
  const start = anchored >= 0 ? anchored : Math.max(0, Math.min(wanted, (pages - 1) * size));
  panel.dataset.logPage = String(start);
  entries.forEach((entry, index) => {
    entry.hidden = index < start || index >= start + size;
  });
  const label = panel.querySelector('[data-page-label]');
  if (!label) return;
  label.textContent = 'Page ' + (Math.floor(start / size) + 1) + ' of ' + pages;
  panel.querySelector('[data-page-move="-1"]').disabled = start === 0;
  panel.querySelector('[data-page-move="1"]').disabled = start + size >= entries.length;
}

document.addEventListener('click', (event) => {
  const pager = event.target.closest('[data-page-move]');
  if (pager) {
    const panel = pager.closest('[data-log-page]');
    showPage(
      panel,
      Number(panel.dataset.logPage) + Number(pager.dataset.pageMove) * Number(panel.dataset.pageSize),
    );
    if (pager.disabled) panel.querySelector('[data-page-move]:enabled')?.focus();
  }
  const tab = event.target.closest('[data-run-tabs] [role="tab"]');
  if (tab) selectTab(tab.closest('[data-run-tabs]'), tab.id);
});

document.addEventListener('keydown', (event) => {
  const tab = event.target.closest('[data-run-tabs] [role="tab"]');
  if (!tab || !['ArrowRight', 'ArrowLeft', 'Home', 'End'].includes(event.key)) return;
  const group = tab.closest('[data-run-tabs]');
  const tabs = [...group.querySelectorAll('[role="tab"]')];
  const current = tabs.indexOf(tab);
  const next =
    event.key === 'Home'
      ? 0
      : event.key === 'End'
        ? tabs.length - 1
        : (current + tabs.length + (event.key === 'ArrowRight' ? 1 : -1)) % tabs.length;
  event.preventDefault();
  selectTab(group, tabs[next].id, true);
});

export function preserveRunTab(oldNode, newNode) {
  const active = oldNode.querySelector('[data-run-tabs] [role="tab"][aria-selected="true"]');
  const fresh = newNode.querySelector('[data-run-tabs]');
  if (!fresh) return;
  if (active) selectTab(fresh, active.id);
  for (const panel of oldNode.querySelectorAll('[data-log-page]')) {
    const replacement = fresh.querySelector('#' + CSS.escape(panel.id));
    const offset = Number(panel.dataset.logPage);
    const anchor =
      offset > 0 ? panel.querySelector('[data-page-entry]:not([hidden])')?.dataset.pageEntry : null;
    if (replacement) showPage(replacement, offset, anchor);
  }
}
