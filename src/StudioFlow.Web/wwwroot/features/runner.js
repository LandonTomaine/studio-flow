// Refresh just the runner. A heartbeat should never replace a project form or query the board.
const headers = { 'X-StudioFlow-Live': '1' };
const unavailable = 'Can’t check the runner. Refresh to check its status.';
let revision = 0;

export async function refreshRunner() {
  const form = document.querySelector('#runner-controls');
  if (!form || form.ariaBusy === 'true') return;
  const current = ++revision;
  const notice = document.querySelector('#runner-notice');
  try {
    const response = await fetch(form.action, { cache: 'no-store', headers });
    if (!response.ok) throw new Error();
    const html = await response.text();
    if (current !== revision) return;
    if (notice.textContent === unavailable) notice.textContent = '';
    if (response.status === 204) {
      document.querySelector('.tabs a[href$="/runs"]')?.remove();
      return form.remove();
    }
    const next = new DOMParser().parseFromString(html, 'text/html').querySelector('#runner-controls');
    if (!next) throw new Error();
    const focus = document.activeElement;
    const inside = form.contains(focus);
    form.replaceWith(next);
    if (inside) {
      const same = document.getElementById(focus.id);
      (same && !same.disabled ? same : next.querySelector('button'))?.focus({ preventScroll: true });
    }
  } catch {
    if (current === revision) notice.textContent = unavailable;
  }
}

document.addEventListener('click', (event) => {
  if (event.target.closest('#runner-check')) refreshRunner();
});

document.addEventListener('submit', async (event) => {
  const form = event.target;
  if (form.id !== 'runner-controls') return;
  event.preventDefault();
  if (form.ariaBusy === 'true' || !event.submitter) return;
  ++revision;
  form.ariaBusy = 'true';
  const notice = document.querySelector('#runner-notice');
  notice.textContent = '';
  try {
    const body = new FormData(form, event.submitter);
    const response = await fetch(form.action, { method: 'POST', body, headers });
    if (response.status === 400) notice.textContent = (await response.text()) || unavailable;
    else if (response.status !== 204) throw new Error();
  } catch {
    notice.textContent = 'Couldn’t confirm the request. Check the runner before trying again.';
  } finally {
    form.ariaBusy = 'false';
    refreshRunner();
  }
});
