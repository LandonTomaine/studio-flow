const form = document.querySelector('[data-wizard]');
const sections = [...form.querySelectorAll('[data-step]')];
const next = form.querySelector('[data-next]');
const back = form.querySelector('[data-back]');
const finish = form.querySelector('[type="submit"]');
let step = 0;

function show(index) {
  step = index;
  const last = index === sections.length - 1;
  sections.forEach((section, i) => {
    section.hidden = index !== i;
  });
  back.hidden = index === 0;
  next.hidden = last;
  finish.hidden = !last;
  if (last) {
    const preview = form.querySelector('[data-review]');
    preview.replaceChildren();
    for (const field of form.querySelectorAll('label input, label textarea')) {
      if (!field.value) continue;
      const term = document.createElement('dt');
      const detail = document.createElement('dd');
      const label = field.closest('label');
      if (field.type === 'checkbox') {
        term.textContent = label.textContent.trim();
        detail.textContent = field.checked ? 'Yes' : 'No';
      } else {
        term.textContent = label.firstChild.textContent;
        detail.textContent = field.value;
      }
      preview.append(term, detail);
    }
  }
  const heading = sections[step].querySelector('h2');
  heading.tabIndex = -1;
  heading.focus();
}

function advance() {
  for (const field of sections[step].querySelectorAll('input, textarea')) if (!field.reportValidity()) return;
  show(step + 1);
}

next.addEventListener('click', advance);
back.addEventListener('click', () => show(step - 1));
form.noValidate = true;
form.addEventListener('submit', (event) => {
  if (step < sections.length - 1) {
    event.preventDefault();
    advance();
  }
});

const add = form.querySelector('[data-add-target]');
add?.addEventListener('click', () => {
  const targets = form.querySelectorAll('[data-target]');
  const index = targets.length;
  const copy = targets[0].cloneNode(true);
  copy.querySelector('legend').textContent = 'Code repo ' + (index + 1);
  for (const field of copy.querySelectorAll('input')) {
    field.name = field.name.replace('[0]', '[' + index + ']');
    field.id = field.id.replace('_0__', '_' + index + '__');
    field.value = field.name.endsWith('Workflow') ? 'studioflow/workflow.md' : '';
  }
  const remove = document.createElement('button');
  remove.type = 'button';
  remove.className = 'link';
  remove.textContent = 'Remove last code repo';
  remove.addEventListener('click', () => {
    if (copy.nextElementSibling === add) {
      copy.remove();
      const prior = form.querySelectorAll('[data-target] button');
      if (prior.length) prior[prior.length - 1].hidden = false;
      add.focus();
    }
  });
  const previous = targets[index - 1].querySelector('button');
  if (previous) previous.hidden = true;
  copy.append(remove);
  add.before(copy);
  copy.querySelector('input').focus();
});
show(0);
