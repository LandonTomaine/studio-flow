// Returning from Codex may reveal an install or an updated project review. Only recheck by GET.
let away = !document.hasFocus();
let submitted = false;
window.addEventListener('blur', () => {
  away = true;
});
document.addEventListener('submit', (event) => {
  submitted = true;
  const button = event.submitter;
  if (button?.dataset.wait) {
    button.disabled = true;
    button.textContent = button.dataset.wait;
  }
});
window.addEventListener('focus', () => {
  if (away && !submitted) {
    away = false;
    window.location.replace('/setup');
  }
});
