import { chromium } from 'playwright';
import { AxeBuilder } from '@axe-core/playwright';
import assert from 'node:assert/strict';
import { execFileSync, spawn } from 'node:child_process';
import { once } from 'node:events';
import { createInterface } from 'node:readline';
import { mkdir, mkdtemp, readFile, realpath, rename, rm, unlink, writeFile } from 'node:fs/promises';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { basename, dirname, join, resolve } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../', import.meta.url));
const tempRoot = await realpath(tmpdir());
const work = await mkdtemp(join(tempRoot, 'studio-flow-smoke-'));
const home = join(work, 'home');
const documents = join(home, 'studioflow', 'features', '10');
const remote = 'https://dev.azure.com/example/proof/_git/reader';
const git = (...args) =>
  execFileSync(
    'git',
    [
      '-c',
      'user.name=Studio Flow test',
      '-c',
      'user.email=studio-flow@example.invalid',
      '-c',
      'commit.gpgSign=false',
      ...args,
    ],
    { cwd: home, encoding: 'utf8', windowsHide: true },
  );
const probe = createServer().listen(0, '127.0.0.1');
await once(probe, 'listening');
const port = probe.address().port;
const origin = 'http://127.0.0.1:' + port;
await new Promise((done) => probe.close(done));
const host = spawn(
  'dotnet',
  [resolve(root, 'tests/StudioFlow.BrowserHost/bin/Release/net11.0/StudioFlow.BrowserHost.dll'), work],
  {
    env: {
      ...process.env,
      STUDIOFLOW_PORT: String(port),
      Logging__LogLevel__Default: 'Warning',
    },
    cwd: join(root, 'src', 'StudioFlow.Web'),
    windowsHide: true,
    stdio: ['pipe', 'pipe', 'inherit'],
  },
);
const closed = once(host, 'exit');
const output = createInterface({ input: host.stdout });
output.on('line', (line) => {
  if (line.startsWith('Saved preview') || line.startsWith('Saved setup-') || line === 'Saved send-draft')
    host.emit('saved', line);
  else console.log(line);
});
let browser;
let page;
const issues = [];
async function accessible(label) {
  const result = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'])
    .analyze();
  for (const item of result.violations) {
    const nodes = item.nodes
      .slice(0, 4)
      .map((n) => n.target.join(' ') + ' ' + n.failureSummary)
      .join(', ');
    issues.push(label + ' ' + item.id + ' ' + nodes);
  }
}
async function noOverflow() {
  assert.equal(
    await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth),
    true,
    'Unexpected horizontal scrolling on ' + page.url(),
  );
}
async function step(number) {
  await page.locator('[data-current="' + number + '"]').waitFor();
  assert.equal(await page.locator('[aria-current="step"]').count(), 1);
  assert.equal(await page.locator('[aria-current="step"] > span').first().innerText(), number);
  assert.equal(await page.locator('.current').count(), 1);
  assert.equal(
    await page
      .getByRole('button', {
        name: /advance|next phase|complete step|create feature|approve/i,
      })
      .count(),
    0,
  );
}
// Match LocalFiles.Write. A live reader must never see a partially
// serialized test record while another page is navigating.
async function replaceFixture(path, content) {
  const temporary = path + '.pending';
  await writeFile(temporary, content, { flag: 'wx' });
  // A Windows live reader can briefly hold the old fixture open during the atomic replacement.
  for (let attempt = 0; ; attempt++) {
    try {
      return await rename(temporary, path);
    } catch (error) {
      if (process.platform !== 'win32' || error.code !== 'EPERM' || attempt === 3) throw error;
      await delay(15 * 2 ** attempt);
    }
  }
}
async function setFlag(name, on) {
  if (on) await writeFile(join(work, name), 'test fixture');
  else await unlink(join(work, name));
}
async function useControl(selector) {
  await Promise.all([
    page.waitForEvent('framenavigated', {
      predicate: (frame) => frame === page.mainFrame(),
    }),
    page.locator(selector).click(),
  ]);
  await page.waitForLoadState('domcontentloaded');
}
const screenshot = async (name) => {
  if (process.env.STUDIOFLOW_SMOKE_CAPTURE)
    await page.screenshot({
      fullPage: true,
      animations: 'disabled',
      path: join(process.env.STUDIOFLOW_SMOKE_CAPTURE, name + '.png'),
    });
};

async function fixtureAction(command) {
  const saved = once(host, 'saved', { signal: AbortSignal.timeout(12500) });
  host.stdin.write(command + '\n');
  const [message] = await saved;
  assert.equal(message, 'Saved ' + command);
  await page.reload();
}

async function reviewInBrowser(command) {
  await fixtureAction(command);
  await page.getByRole('button', { name: 'Register on this computer' }).waitFor();
}

async function checkBootstrap() {
  const requests = async () =>
    (await readFile(join(work, 'bootstrap-requests'), 'utf8')).trim().split(/\r?\n/);
  const button = (name) => page.getByRole('button', { name, exact: true });
  await page.goto(origin);
  await screenshot('setup-projects');
  await page.getByRole('link', { name: 'Set up a project', exact: true }).click();
  const install = button('Install Studio Flow in Codex');
  const start = button('Prepare setup for Codex');
  const resume = button('Continue setup in Codex');
  await install.waitFor();
  await screenshot('setup-install');
  assert.equal(await start.count(), 0);
  const action = new URL(await install.locator('..').getAttribute('action'), origin);
  assert.equal((await fetch(action, { method: 'POST', headers: { Origin: origin } })).status, 400);
  assert.equal(
    (
      await fetch(action, {
        method: 'POST',
        headers: { Origin: 'https://example.invalid' },
      })
    ).status,
    403,
  );
  await assert.rejects(requests, { code: 'ENOENT' });
  await install.locator('..').evaluate((form) => {
    for (const name of ['path', 'prompt', 'threadId', 'board', 'marketplacePath']) {
      const input = document.createElement('input');
      input.name = name;
      input.value = 'untrusted-example';
      form.append(input);
    }
  });
  await install.click();
  await page.getByText(/In Codex, choose Install/).waitFor();
  const [first] = await requests();
  const link = new URL(first);
  assert.equal(link.protocol, 'codex:');
  assert.equal(link.host, 'plugins');
  assert.equal(link.pathname, '/studio-flow');
  assert.deepEqual(
    [...link.searchParams],
    [['marketplacePath', resolve(root, '.agents/plugins/marketplace.json')]],
  );
  await page.reload();
  await install.waitFor();
  assert.equal(await start.count(), 0);
  await setFlag('no-desktop', true);
  await page.reload();
  await button('Open Codex').waitFor();
  assert.equal(await start.count(), 0);
  await setFlag('no-desktop', false);
  await setFlag('plugin-installed', true);
  await page.getByRole('link', { name: 'Check again' }).click();
  await start.waitFor();
  assert.equal(await page.locator('a[href^="codex:"]').count(), 0);
  await screenshot('setup-ready-fixture');
  const preview = page.locator('.setup-preview summary');
  await preview.press('Enter');
  const previewItems = page.locator('.setup-preview > div');
  assert.equal(await previewItems.count(), 11);
  assert.equal(await previewItems.locator('span').first().innerText(), 'Start here');
  assert.equal(await previewItems.getByText('Done', { exact: true }).count(), 0);
  await screenshot('checklist-before-registration');
  await preview.press('Enter');
  await page.setViewportSize({ width: 360, height: 800 });
  await noOverflow();
  await screenshot('setup-ready-mobile');
  await page.setViewportSize({ width: 1440, height: 960 });
  assert.deepEqual(await requests(), [first]);
  assert.equal(await install.count(), 0);
  const saved = await start.evaluate((b) => ({
    action: b.form.action,
    form: Object.fromEntries(new FormData(b.form)),
  }));
  assert.equal((await fetch(saved.action, { method: 'POST', headers: { Origin: origin } })).status, 400);
  await start.click();
  const copy = button('Copy setup text');
  await copy.waitFor();
  assert.deepEqual(await requests(), [first]);
  await checkLocalFolder('main', 'setup');
  await page.getByText(/Answer the questions in Codex. Return here to review your project/).waitFor();
  await page.getByRole('link', { name: 'Advanced setup' }).waitFor();
  const session = async () => JSON.parse(await readFile(join(work, 'local', 'setup', 'active.json'), 'utf8'));
  const pending = await session();
  assert.equal(await page.locator('form[action*="handler=Skills"]').count(), 0);
  assert.equal(pending.thread, '00000000-0000-0000-0000-000000000000');
  assert.ok(!pending.turn && !pending.review);
  const file = join(work, 'local', 'setup', 'draft-' + pending.draft.id.replaceAll('-', '') + '.json');
  const facts = JSON.parse(await readFile(file, 'utf8'));
  assert.equal(facts.site, origin);
  assert.equal(facts.STUDIOFLOW_PORT, Number(port));
  assert.equal(facts.STUDIOFLOW_DATA, join(work, 'local'));
  assert.equal(facts.workspace, resolve(root));
  assert.equal(facts.helper, resolve(root, 'src/StudioFlow.Cli/bin/Release/net11.0/StudioFlow.Cli.dll'));
  assert.equal(basename(facts.dotnet), process.platform === 'win32' ? 'dotnet.exe' : 'dotnet');
  const prompt = '$studio-flow:bootstrap-project "' + file + '"';
  assert.equal(await copy.getAttribute('data-copy'), prompt);
  await screenshot('setup-draft');
  await accessible('unsent setup');
  await page.setViewportSize({ width: 360, height: 800 });
  await noOverflow();
  await page.evaluate(() => {
    Object.defineProperty(navigator, 'clipboard', {
      value: {
        writeText: async (text) => {
          window.setupCopy = text;
        },
      },
    });
  });
  await copy.press('Enter');
  assert.equal(await page.evaluate(() => window.setupCopy), prompt);
  assert.deepEqual(await requests(), [first]);
  await page.evaluate(() => (window.setupCopy = null));
  await openDraft('main', prompt);
  assert.equal(await page.evaluate(() => window.setupCopy), null);
  assert.deepEqual(await session(), pending);
  assert.deepEqual(await requests(), [first]);
  await page.reload();
  await copy.waitFor();
  await page.evaluate(() => {
    Object.defineProperty(navigator, 'clipboard', {
      value: {
        writeText: async () => {
          throw new Error('Clipboard unavailable');
        },
      },
    });
  });
  await openDraft('main', prompt, 'click');
  assert.equal(await page.locator('#setup-text').isVisible(), false);
  assert.deepEqual(await requests(), [first]);
  await copy.click();
  assert.equal(await page.locator('#setup-text').innerText(), prompt);
  await noOverflow();
  await screenshot('setup-copy-mobile');
  await page.setViewportSize({ width: 1440, height: 960 });
  await page.request.post(saved.action, {
    form: {
      ...saved.form,
      threadId: 'untrusted',
      prompt: 'other',
      path: 'other-workspace',
    },
    headers: { Origin: origin },
    maxRedirects: 0,
  });
  await page.reload();
  assert.deepEqual(await session(), pending);
  assert.deepEqual(await requests(), [first]);
  assert.equal(await start.count(), 0);
  assert.equal(await resume.count(), 0);
  assert.equal(await page.locator('input[name=reviewId]').count(), 0);
  await page.getByRole('link', { name: 'Advanced setup' }).click();
  await page.getByRole('link', { name: 'Join shared project' }).waitFor();
  await page.getByRole('link', { name: 'Register project' }).waitFor();
  await page.getByRole('link', { name: 'Set up a project', exact: true }).click();
  await copy.waitFor();
  assert.deepEqual(await session(), pending);
  assert.deepEqual(await requests(), [first]);
  await fixtureAction('send-draft');
  await resume.waitFor();
  const linked = await session();
  assert.notEqual(linked.thread, pending.thread);
  assert.equal(linked.turn, 'first');
  assert.ok(!linked.review);
  assert.deepEqual(await requests(), [first]);
  assert.equal(await page.locator('a[href^="codex:"]').count(), 0);
  await resume.click();
  await page.getByText(/If the conversation didn’t appear/).waitFor();
  const opened = 'codex://threads/' + linked.thread;
  assert.deepEqual(await requests(), [first, opened]);
  const guided = join(work, 'guided');
  git('init', '-b', 'main', guided);
  git('-C', guided, 'remote', 'add', 'origin', remote);
  await writeFile(
    join(guided, 'availability.test.mjs'),
    "import test from 'node:test'; import assert from 'node:assert/strict'; test('only available items', () => assert.deepEqual([0,1].filter(n => n > 0), [1]));",
  );
  await writeFile(join(guided, 'AGENTS.md'), 'Test changed behavior and preserve the local catalogue.');
  git('-C', guided, 'add', 'AGENTS.md', 'availability.test.mjs');
  git('-C', guided, 'commit', '-m', 'Start the guided setup fixture');
  await reviewInBrowser('preview');
  const reviewed = await session();
  assert.equal(reviewed.thread, linked.thread);
  assert.equal(reviewed.turn, linked.turn);
  assert.equal(reviewed.review.choice.key, 'guided');
  await page.reload();
  assert.deepEqual(await session(), reviewed);
  await page.getByText('Home and code', { exact: true }).waitFor();
  await page.getByText('All iterations · Assign sprints in Azure DevOps.').waitFor();
  await assert.rejects(readFile(join(work, 'local', 'projects', 'guided.json')), { code: 'ENOENT' });
  await page.getByText('Pilot developer').waitFor();
  assert.equal((await page.locator('main').innerText()).includes('untrusted'), false);
  assert.match(await page.locator('main').innerText(), /folder paths stay out of Git/);
  await screenshot('setup-review-fixture');
  await page.setViewportSize({ width: 360, height: 800 });
  await noOverflow();
  await screenshot('setup-review-mobile');
  await accessible('setup review');
  await page.setViewportSize({ width: 1440, height: 960 });
  assert.deepEqual(await requests(), [first, opened]);
  console.log(
    'Setup passed. Protected unsent draft and copy, simulated user send, separate CLI link and replay, Resume, CLI preview and reload without registration.',
  );
}

async function checkTeamSetup() {
  const tracking = join(work, 'tracking');
  const second = join(work, 'second');
  const web = join(work, 'web');
  const api = join(work, 'api');
  for (const [folder, url] of [
    [tracking, remote],
    [web, remote.replace('/reader', '/web')],
    [api, remote.replace('/reader', '/api')],
  ]) {
    git('init', '-b', 'main', folder);
    git('-C', folder, 'remote', 'add', 'origin', url);
    git('-C', folder, 'commit', '--allow-empty', '-m', 'Fixture baseline');
  }
  const setup = async (key, command, homeFolder) => {
    const registration = join(work, 'local', 'projects', key + '.json');
    await page.goto(origin);
    await page.getByRole('link', { name: 'Set up a project', exact: true }).click();
    await page.getByRole('button', { name: 'Prepare setup for Codex' }).click();
    await page.getByRole('button', { name: 'Copy setup text' }).waitFor();
    await checkLocalFolder('main', 'setup');
    await fixtureAction('send-draft');
    await page.getByRole('button', { name: 'Continue setup in Codex' }).waitFor();
    await reviewInBrowser(command);
    const receipt = page.locator('input[name=reviewId]');
    const id = await receipt.inputValue();
    await page.goto(origin);
    await page.getByRole('link', { name: 'Set up a project', exact: true }).click();
    assert.equal(await receipt.inputValue(), id);
    assert.equal(await page.getByRole('button', { name: 'Prepare setup for Codex' }).count(), 0);
    const content = await page.locator('main').innerText();
    for (const path of [homeFolder, web, api]) assert.ok(content.includes(path));
    assert.ok(content.includes(key === 'team' ? 'Join your team’s project' : 'New project'));
    if (key === 'team') assert.ok(content.includes('studio:team'));
    await assert.rejects(readFile(registration), { code: 'ENOENT' });
    await page.setViewportSize({ width: 1440, height: 960 });
    await noOverflow();
    await screenshot('setup-' + key + '-desktop');
    await page.setViewportSize({ width: 360, height: 800 });
    await noOverflow();
    await accessible(key + ' review');
    await screenshot('setup-' + key + '-mobile');
    const register = page.getByRole('button', {
      name: 'Register on this computer',
    });
    await register.focus();
    await register.press('Enter');
    await page.waitForURL(origin + '/projects/' + key + '/setup');
    await page.locator('#open-finish-setup').waitFor();
    await setupStep('2');
    const joining = key === 'team';
    assert.equal(await page.locator('.context-guide').count(), joining ? 0 : 1);
    assert.equal(
      (await page.locator('#setup-step-2').innerText()).includes('Keep the team’s guidance'),
      joining,
    );
    assert.equal(await page.locator('#runner-controls').count(), 1);
    await noOverflow();
    const saved = JSON.parse(await readFile(registration, 'utf8'));
    assert.equal(saved.home, homeFolder);
    assert.deepEqual(saved.directories, { web, api });
    assert.equal(saved.map.targets.length, 2);
    assert.equal(saved.map.scope.iteration, key === 'team' ? '@current' : '*');
    assert.equal(saved.map.scope.requireProjectTag, key === 'team' ? true : undefined);
    const board = await page.locator('.setup-rail').innerText();
    assert.ok(board.includes(key === 'team' ? 'Current sprint' : 'All iterations'));
    return saved.map;
  };
  const map = await setup('catalogue', 'preview-many', tracking);
  for (const folder of [tracking, web, api]) assert.equal(git('-C', folder, 'status', '--porcelain'), '');
  // Prepare the team's committed map and a second local checkout. No Azure access.
  const team = {
    ...map,
    key: 'team',
    name: 'Library team',
    scope: { ...map.scope, iteration: '@current', requireProjectTag: true },
    targets: map.targets.map((t) => ({
      ...t,
      workflow: 'team/' + t.name + '.md',
      validate: 'node --test',
    })),
  };
  const file = 'studioflow/projects/team.json';
  await mkdir(join(tracking, 'studioflow', 'projects'), { recursive: true });
  await writeFile(join(tracking, file), JSON.stringify(team));
  git('-C', tracking, 'add', file);
  git('-C', tracking, 'commit', '-m', 'Shared team fixture');
  git('clone', '--quiet', '--no-local', tracking, second);
  git('-C', second, 'remote', 'set-url', 'origin', remote);
  const head = git('-C', second, 'rev-parse', 'HEAD');
  const before = await readFile(join(second, file), 'utf8');
  assert.deepEqual(await setup('team', 'preview-team', second), team);
  assert.equal(await readFile(join(second, file), 'utf8'), before);
  assert.equal(git('-C', second, 'rev-parse', 'HEAD'), head);
  for (const folder of [tracking, second, web, api])
    assert.equal(git('-C', folder, 'status', '--porcelain'), '');
  console.log(
    'Guided setup passed. Single repo, separate Home and two code repos, second checkout join, review after interruption and local-only registration.',
  );
}

async function chooseFeature(inspect = false) {
  await page.getByRole('link', { name: 'Features', exact: true }).click();
  await page.waitForURL(origin + '/projects/pilot/features');
  assert.equal(await page.locator('#feature-picker').count(), 0);
  assert.equal(await page.locator('#feature-list a').count(), 2);
  assert.equal(await page.locator('.current').count(), 0);
  if (inspect) {
    await screenshot('features-populated');
    await accessible('choose a Feature');
  }
  await page.locator('#feature-list a[href$="/features/10"]').click();
  await page.waitForURL(origin + '/projects/pilot/features/10');
}

async function checkLocalFolder(selector, prefix) {
  const panel = page.locator(selector);
  const guidance = await panel.innerText();
  assert.match(guidance, /Codex → Local/);
  assert.doesNotMatch(guidance, /Choose Work|Alt\+2|ChatGPT Work|for Work/);
  assert.match(guidance, /Nothing is sent until you press Enter/);
  assert.equal(await panel.locator('#' + prefix + '-folder').innerText(), resolve(root));
  assert.equal(
    await panel.getByRole('button', { name: 'Copy folder' }).getAttribute('data-copy'),
    resolve(root),
  );
  assert.equal(await panel.locator('a[href^="codex:"]').count(), 1);
}

async function openDraft(selector, prompt, gesture = 'keyboard', name = 'Open draft in Codex') {
  const link = page.locator(selector).getByRole('link', { name, exact: true });
  const encode = (value) =>
    encodeURIComponent(value).replace(/[!'()*]/g, (c) => '%' + c.charCodeAt(0).toString(16).toUpperCase());
  const expected = 'codex://new?path=' + encode(resolve(root)) + '&prompt=' + encode(prompt);
  assert.ok(
    (await link.getAttribute('href')) === expected,
    'Expected just the local workspace and exact prompt',
  );
  // The fixture intercepts the external protocol. No clipboard write or POST is needed.
  const writes = [];
  const record = (request) => {
    if (request.method() !== 'GET') writes.push(request.method());
  };
  page.on('request', record);
  await page.evaluate(() => (window.draftClick = null));
  if (gesture === 'click') await link.click();
  else await link.press('Enter');
  page.off('request', record);
  assert.deepEqual(writes, []);
  assert.ok(
    await page.evaluate((url) => window.draftClick === url, expected),
    'Expected the unsent draft link',
  );
}

async function checkContinueFeature() {
  const draft = page.locator('#draft-workflow');
  const prompt = "$workflow feature 8 project 'pilot'";
  const location = page.url();
  await openDraft('#draft-workflow', prompt, 'click', 'Continue Feature in Codex');
  assert.equal(page.url(), location);
  assert.equal(await page.locator('#project-draft').count(), 0);
  await draft.getByText('Not opening?', { exact: true }).click();
  assert.equal(await draft.locator('#workflow-folder').innerText(), resolve(root));
  await page.evaluate(() => {
    Object.defineProperty(navigator, 'clipboard', {
      value: { writeText: async (text) => (window.featureCopy = text) },
      configurable: true,
    });
  });
  await draft.getByRole('button', { name: 'Copy prompt' }).click();
  assert.equal(await page.evaluate(() => window.featureCopy), prompt);
  const fallback = draft.locator('#text-workflow');
  const before = await fallback.elementHandle();
  // Trigger a real live refresh without changing the fixture's Feature or prompt.
  git('update-index', '--force-write-index');
  await page.waitForFunction((old) => !old.isConnected, before);
  assert.equal(await fallback.isVisible(), true);
  assert.equal(await fallback.innerText(), prompt);
}

async function draftAction(action, invocation, missing = false) {
  const requests = async () =>
    (await readFile(join(work, 'bootstrap-requests'), 'utf8')).trim().split(/\r?\n/);
  const before = await requests();
  const button = page.locator('#open-' + action);
  const saved = await button.evaluate((b) => ({
    action: b.form.action,
    form: Object.fromEntries(new FormData(b.form, b)),
  }));
  const post = (form) =>
    page.request.post(saved.action, {
      form,
      headers: { Origin: origin },
      maxRedirects: 0,
    });
  assert.equal((await post({})).status(), 400);
  assert.equal((await post({ ...saved.form, purpose: 'do anything' })).status(), 400);
  if (action === 'setup-story')
    assert.equal((await post({ ...saved.form, purpose: 'finish-setup' })).status(), 400);
  assert.deepEqual(await requests(), before);
  assert.equal(await page.locator('#copy-' + action).getAttribute('data-copy'), invocation);
  if (missing) await setFlag('no-desktop', true);
  await button.evaluate((b) => {
    for (const name of ['path', 'prompt', 'key', 'command']) {
      const field = document.createElement('input');
      field.name = name;
      field.value = 'wrong-project';
      b.form.append(field);
    }
  });
  await page.evaluate(() => {
    Object.defineProperty(navigator, 'clipboard', {
      value: {
        writeText: async () => sessionStorage.setItem('draft-copied', 'unexpected'),
      },
      configurable: true,
    });
  });
  await useControl('#open-' + action);
  assert.equal(await page.evaluate(() => sessionStorage.getItem('draft-copied')), null);
  assert.deepEqual(await requests(), before);
  await page.locator('#project-draft').waitFor();
  await openDraft('#project-draft', invocation);
  if (missing) await setFlag('no-desktop', false);
  await checkLocalFolder('#project-draft', 'project');
  assert.equal(await page.locator('#project-draft code').last().innerText(), invocation);
  const copy = page.locator('#project-draft').getByRole('button', { name: 'Copy text' });
  await page.evaluate(() => {
    Object.defineProperty(navigator, 'clipboard', {
      value: { writeText: async (value) => (window.lastCopied = value) },
      configurable: true,
    });
  });
  await copy.press('Enter');
  assert.equal(await page.evaluate(() => window.lastCopied), invocation);
  assert.deepEqual(await requests(), before);
  if (action === 'new-feature') await screenshot('new-feature-codex-copy');
  await page.reload();
  assert.deepEqual(await requests(), before);
  assert.equal(await page.locator('#project-draft').count(), 0);
}

async function projectSettings() {
  const more = page.getByRole('button', { name: 'More', exact: true });
  await more.press('Enter');
  await page.getByRole('link', { name: 'Project settings', exact: true }).press('Enter');
}
async function phone(name) {
  const previous = page.viewportSize();
  await page.setViewportSize({ width: 390, height: 844 });
  await noOverflow();
  await screenshot(name + '-phone');
  await page.setViewportSize(previous);
}
async function enableRunner() {
  assert.deepEqual(await page.locator('.tabs a').allInnerTexts(), ['Home', 'Features', 'Work items']);
  assert.equal(await page.locator('#runner-controls').count(), 0);
  await screenshot('runner-off-by-default');
  await page.goto(origin + '/projects/pilot/features/10');
  await page.locator('#work-11').waitFor();
  assert.equal(await page.locator('#runner-controls, #queue-11, #options-11').count(), 0);
  assert.doesNotMatch(await page.locator('.current').innerText(), /queue/i);
  await projectSettings();
  await useControl('#toggle-runner-option');
  await page.locator('#runner-start').waitFor();
  await page.getByRole('link', { name: 'Home', exact: true }).click();
  await page.locator('#runner-start').waitFor();
}

async function checkProjectHome() {
  await page.setViewportSize({ width: 1440, height: 960 });
  assert.deepEqual(await page.locator('.tabs a').allInnerTexts(), ['Home', 'Features', 'Work items', 'Runs']);
  assert.equal(await page.locator('#continue-setup').count(), 0);
  assert.equal(await page.locator('#project-setup').getAttribute('href'), '/projects/pilot/setup');
  await screenshot('project-home');
  await phone('project-home');
  const more = page.getByRole('button', { name: 'More', exact: true });
  await page.setViewportSize({ width: 390, height: 844 });
  await more.press('Enter');
  await page.getByRole('link', { name: 'Project settings', exact: true }).waitFor();
  await noOverflow();
  await accessible('phone navigation');
  await page.keyboard.press('Escape');
  assert.equal(await page.locator('#project-more').isVisible(), false);
  await page.setViewportSize({ width: 1440, height: 960 });
  await accessible('project home');
  await checkNewFeature('pilot');
  await draftAction('ticket', "$workflow ticket project 'pilot'");
  await page.locator('.brand').click();
  assert.equal(await page.locator('#local-projects a').count(), 1);
  assert.equal(await page.locator('.local').count(), 0);
  await page.locator('#local-projects a').click();
  await page.waitForURL(origin + '/projects/pilot');
  await page.locator('.switch').click();
  await page.locator('#project-options a').click();
  await page.waitForURL(origin + '/projects/pilot');
  await draftAction('new-feature', "$workflow new-feature project 'pilot'");
  await page.getByRole('link', { name: 'Browse Features' }).click();
  assert.equal(await page.locator('#feature-picker').count(), 0);
  await page.locator('#feature-list a[href$="/features/8"]').click();
  await checkContinueFeature();
  await page.getByRole('link', { name: 'Work items', exact: true }).click();
  const scope = page.locator('.board-scope dd');
  assert.deepEqual(await scope.allInnerTexts(), ['team']);
  assert.equal(
    await page.getByRole('link', { name: 'Open board' }).getAttribute('href'),
    'https://dev.azure.com/example/proof/_boards/board/t/team/Stories',
  );
  assert.match(await page.locator('#item-11 .eyebrow').textContent(), /User Story #11/);
  assert.match(await page.locator('#item-11 .item-status').innerText(), /Build.*Active.*Not queued/s);
  const bug = page.locator('#item-17');
  assert.match(await bug.textContent(), /Bug #17.*No linked feature/s);
  assert.match(await bug.innerText(), /board doesn’t track Bugs/);
  assert.deepEqual(
    await bug.locator('button,a[href^="/projects/"]').evaluateAll((nodes) => nodes.map((n) => n.id)),
    ['qa-17'],
  );
  assert.equal(
    await bug.getByRole('link', { name: 'Open in Azure DevOps' }).getAttribute('href'),
    'https://dev.azure.com/example/proof/_workitems/edit/17',
  );
  await screenshot('tickets');
  await phone('tickets');
  await page.locator('#find-ticket').fill('17');
  assert.equal(await page.locator('#items .ticket:visible').count(), 1);
  await page.locator('#find-ticket').fill('');
  await accessible('tickets');
  await page.locator('#item-11').getByRole('link', { name: 'View story' }).click();
  assert.equal(await page.locator('#queue-11').count(), 0);
  await page.locator('#story-11 button[form="runner-controls"]').waitFor();
  assert.equal(await page.locator('#story-11').isVisible(), true);
  await assert.rejects(readFile(join(work, 'local', 'runs', 'version')), {
    code: 'ENOENT',
  });
}

async function setupStep(value) {
  const status = page.locator('#setup-status');
  await page.locator(`#setup-status[data-step="${value}"]`).waitFor();
  assert.equal(await status.getAttribute('data-step'), value, await page.locator('main').innerText());
  assert.equal(await page.locator('[aria-current="step"]').count(), value === 'done' ? 0 : 1);
  if (value !== 'done') assert.doesNotMatch(await page.locator('main').innerText(), /Studio Flow is updated/);
  assert.equal(await page.locator('#feature-picker').count(), 0);
  assert.equal(
    await page.locator('#runner-controls').count(),
    await page.locator('.tabs a[href$="/runs"]').count(),
  );
}

function setupCli(key, ...args) {
  // Only local registration commands. The fixture host supplies remote policy reads.
  assert.ok(!['verify', 'policies', 'install-hook'].includes(args[0]));
  const helper = join(root, 'src/StudioFlow.Cli/bin/Release/net11.0/StudioFlow.Cli.dll');
  return JSON.parse(
    execFileSync('dotnet', [helper, 'project-setup', key, ...args], {
      cwd: root,
      stdio: 'pipe',
      windowsHide: true,
      encoding: 'utf8',
      env: {
        ...process.env,
        STUDIOFLOW_PORT: String(port),
        STUDIOFLOW_DATA: join(work, 'local'),
      },
    }),
  );
}

async function setupPilot() {
  const inspected = setupCli(
    'pilot',
    'inspect',
    '--confirmed',
    setupCli('pilot').stamp,
    'Keep the team guide.',
  );
  assert.equal(inspected.step, '3');
  const inventory = setupCli('pilot', 'review-checks', 'app', '--confirmed', inspected.stamp, 'acknowledged');
  const choices = setupCli('pilot', 'plan-improvements', 'app', '--confirmed', inventory.stamp, 'keep');
  assert.equal(choices.step, '6.1');
  const decision = setupCli(
    'pilot',
    'workflow',
    'app',
    '--confirmed',
    choices.stamp,
    'studioflow/workflow.md',
  );
  assert.equal(decision.step, '6.2');
  const review = setupCli('pilot', 'reviewed', '--confirmed', decision.stamp);
  assert.equal(review.canSave, true);
  await page.reload();
  await setupStep('6.3');
  await useControl('#update-project');
  await setupStep('6.4');
  await fixtureAction('setup-verify-pilot');
  await setupStep('done');
}

async function fullChecklist(status, done) {
  const toggle = page.getByRole('button', { name: 'View full checklist' });
  await toggle.press('Enter');
  const close = page.getByRole('button', { name: 'Collapse checklist' });
  assert.equal(await close.getAttribute('aria-expanded'), 'true');
  assert.equal(await page.locator('#setup-steps > .phase:is([open], .step)').count(), 6);
  assert.equal(await page.locator('#setup-steps > .phase .step:only-child').count(), 0);
  const steps = page.locator('#setup-steps .step');
  const rows = await steps.evaluateAll((all) =>
    all.map((step) => [
      step.dataset.item,
      step.querySelector('summary b').innerText,
      step.querySelector('summary .item-state, summary .verified').innerText.trim(),
    ]),
  );
  assert.deepEqual(
    rows,
    status.checklist.map((s) => [s.number, s.title + (s.optional ? ' · optional' : ''), s.status]),
  );
  assert.equal(await page.locator('#checklist-count').innerText(), done + ' of 10 required steps done');
  assert.equal(
    await steps.locator('.why:visible').count(),
    status.checklist.length - (status.step === 'done' ? 0 : 1),
  );
  await noOverflow();
  return close;
}

async function contextGuide() {
  const guide = await readFile(join(root, 'docs/working/setup-context.md'), 'utf8');
  const section = guide;
  assert.match(section, /`inspect --confirmed S "[^"]+"`/, 'The guide must use the current CLI.');
  assert.equal(
    await page
      .locator('#setup-steps summary b')
      .filter({ hasText: /^Context engineering$/ })
      .count(),
    1,
  );
  const topics = [
    'Run the project',
    'Business scope and language',
    'Architecture and code examples',
    'Tests',
  ];

  const list = page.getByRole('list', { name: 'Context engineering guide' });
  await list.waitFor();
  assert.deepEqual(await list.locator('li strong').allInnerTexts(), topics);
  const productTopic = await list.locator('li').nth(1).innerText();
  assert.match(productTopic, /what does it do today/);
  assert.doesNotMatch(productTopic, /out of scope/);
  assert.match(
    await page.locator('[data-item="2"] .explanation').innerText(),
    /(?:Review the text in Codex|Docs review).*code examples.*tests prove the behavior/s,
  );
  assert.equal(await list.locator('input, button, .verified, [aria-checked]').count(), 0);
}

async function finishSetupDraft() {
  const file = join(work, 'local', 'projects', 'guided.json');
  const invocation = "$finish-setup project 'guided' \"" + file + '" ' + origin;
  const registration = await readFile(file, 'utf8');
  const requests = () => readFile(join(work, 'bootstrap-requests'), 'utf8');
  const before = await requests();
  await setFlag('no-desktop', true);
  await page.goto(origin + '/projects/guided/setup?key=pilot&purpose=setup-story&path=other&prompt=wrong');
  await setFlag('no-desktop', false);
  const url = page.url();
  const panel = '#draft-finish-setup';
  const toggle = page.locator('#finish-setup-help > summary');
  const copy = page.getByRole('button', { name: 'Copy prompt', exact: true });
  await page.evaluate(() => {
    window.finishClicks = 0;
    document.querySelector('#open-finish-setup').addEventListener('click', () => window.finishClicks++);
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { writeText: async (value) => (window.lastCopied = value) },
    });
  });
  assert.equal(await copy.isVisible(), false);
  await openDraft(panel, invocation, 'click', 'Finish setup in Codex');
  assert.equal(await page.evaluate(() => window.finishClicks), 1);
  assert.equal(await page.evaluate(() => window.lastCopied), undefined);
  assert.equal(page.url(), url);
  assert.equal(await page.locator('#project-draft, #draft-finish-setup form').count(), 0);
  assert.equal(await toggle.innerText(), 'Not opening?');
  await toggle.press('Enter');
  await checkLocalFolder(panel, 'finish-setup');
  await copy.press('Enter');
  assert.equal(await page.evaluate(() => window.lastCopied), invocation);
  await page.evaluate(() => {
    navigator.clipboard.writeText = async () => {
      throw new Error('Clipboard unavailable');
    };
  });
  await copy.press('Enter');
  await page.locator('#text-finish-setup').waitFor();
  assert.equal(await page.locator('#text-finish-setup').innerText(), invocation);
  await noOverflow();
  await accessible('manual setup fallback');
  await screenshot('finish-setup-fallback');
  await toggle.press('Enter');
  assert.equal(await readFile(file, 'utf8'), registration);
  assert.equal(await requests(), before);
  await setupStep('2');
  console.log(
    'Finish setup passed. One direct Local link, no POST, send, banner or clipboard dependency. Keyboard fallback and clipboard refusal preserved the project.',
  );
}

async function checkIncomplete() {
  await page.setViewportSize({ width: 1440, height: 960 });
  await setupStep('2');
  await page.locator('#open-finish-setup').waitFor();
  assert.equal(await page.locator('#update-project').count(), 0);
  await page.reload();
  await setupStep('2');
  assert.equal(await page.locator('[aria-current="step"] b').innerText(), 'Context engineering');
  await contextGuide();
  await screenshot('project-registered');
  await accessible('initial project setup');
  const initial = setupCli('guided');
  assert.equal(initial.mapFile, null, 'Context engineering must not surface an unreviewed map');
  const bootstrap = join(root, 'plugins/studio-flow/skills/bootstrap-project');
  const guide = 'docs/working/setup-actions.md';
  assert.match(await readFile(join(bootstrap, 'SKILL.md'), 'utf8'), /\(references\/checklist\.md\)/);
  assert.ok((await readFile(join(bootstrap, 'references/checklist.md'), 'utf8')).includes(guide));
  const resume = await readFile(join(root, '.agents/skills/finish-setup/SKILL.md'), 'utf8');
  assert.ok(resume.includes(guide + '#resume'), 'Both setup skills must follow the same saved decisions');
  const outline = await readFile(join(root, guide), 'utf8');
  const context = await readFile(join(root, 'docs/working/setup-context.md'), 'utf8');
  const instructions = outline.replace(
    '## 3. Review existing checks',
    context + '\n## 3. Review existing checks',
  );
  assert.deepEqual(
    [...instructions.matchAll(/^\*\*(\d+(?:\.\d+)?) (.+?)(?: · optional)?\.\*\*/gm)].map(
      ([, number, title]) => [number, title],
    ),
    initial.checklist.map((item) => [item.number, item.title]),
    'Keep the guidance in step with the saved Project Setup checklist',
  );
  const close = await fullChecklist(initial, 1);
  assert.deepEqual(
    initial.checklist.map((item) => item.status),
    [
      'Done',
      'Current',
      'Not done',
      'Not done',
      'Not chosen',
      'Not done',
      'Not done',
      'Not done',
      'Not done',
      'Not done',
      'Not done',
    ],
  );
  assert.match(await page.locator('.coverage-counts').innerText(), /Needs review 19/);
  await screenshot('checklist-first');
  await accessible('first checklist');
  await close.press('Enter');
  assert.equal(await page.locator('#setup-steps .phase[open]').count(), 1);
  assert.equal(setupCli('guided').stamp, initial.stamp);
  await page.setViewportSize({ width: 360, height: 810 });
  await noOverflow();
  await contextGuide();
  await screenshot('project-registered-mobile');
  await fullChecklist(initial, 1);
  await screenshot('checklist-first-mobile');
  await close.press('Enter');
  await finishSetupDraft();
  await projectSettings();
  await page.getByRole('link', { name: 'Open Project Setup' }).waitFor();
  assert.equal(await page.locator('#update-project, #review-project').count(), 0);
  await noOverflow();
  await screenshot('settings-incomplete-mobile');
  await page.setViewportSize({ width: 1440, height: 960 });
  await screenshot('settings-incomplete');
  await page.locator('#advanced-settings summary').click();
  await page.getByRole('link', { name: 'Download project settings' }).waitFor();
  await screenshot('settings-advanced');
  assert.equal(await page.getByRole('link', { name: 'Runs', exact: true }).count(), 0);
  assert.ok(await page.getByRole('heading', { name: 'User defaults' }).isVisible());
  assert.equal(await page.locator('#save-defaults').count(), 0);
  await page.getByRole('button', { name: 'Enable runner and queueing' }).click();
  await page.getByRole('button', { name: 'Disable runner and queueing' }).waitFor();
  await page.getByRole('link', { name: 'Runs', exact: true }).waitFor();
  await page.locator('#save-defaults').waitFor();
  assert.deepEqual(
    await page.locator('#queue-defaults select').evaluateAll((fields) => fields.map((field) => field.value)),
    ['alpha', 'persistent', 'auto'],
    'A second project should use the same saved defaults.',
  );
  await page.locator('.brand').click();
  await screenshot('projects');
  await accessible('registered projects');
  assert.equal(await page.locator('#local-projects a').count(), 3);
  await page.locator('#local-projects a[href$="/guided"]').click();
  await page.waitForURL(origin + '/projects/guided');
  assert.match(await page.locator('#continue-setup').innerText(), /1 of 10 done.*2.+Context engineering/s);
  await screenshot('home-incomplete');
  await phone('home-incomplete');
  await page.locator('#continue-setup a').press('Enter');
  await setupStep('2');
  await page.getByRole('link', { name: 'Back to home' }).click();
  assert.equal(setupCli('guided').stamp, initial.stamp);
}

async function optionalSetupStory() {
  const disclosure = page.locator('#track-setup summary');
  const id = page.getByLabel('Story ID', { exact: true });
  const link = page.getByRole('button', { name: 'Link story' });
  await disclosure.press('Enter');
  await draftAction(
    'setup-story',
    "$finish-setup setup-story project 'guided' \"" +
      join(work, 'local', 'projects', 'guided.json') +
      '" ' +
      origin,
    true,
  );
  await disclosure.press('Enter');
  await id.fill('10');
  await link.click();
  await page.locator('#track-setup [role=alert]').waitFor();
  assert.equal(await page.locator('#setup-link').count(), 0);
  await id.fill('11');
  await link.click();
  const story = page.locator('#setup-link');
  await story.waitFor();
  assert.equal(await story.getAttribute('href'), 'https://dev.azure.com/example/proof/_workitems/edit/11');
  assert.match(await story.innerText(), /11 · Filter/);
  await screenshot('setup-story');
  await setFlag('unavailable', true);
  await page.reload();
  await page.locator('#story-unavailable').waitFor();
  assert.equal(await story.count(), 0);
  await disclosure.press('Enter');
  await page.getByRole('button', { name: 'Unlink locally' }).click();
  await page.getByText('Setup story · skipped', { exact: true }).waitFor();
  await setupStep('2');
  await setFlag('unavailable', false);
}

async function finishGuidedSetup() {
  const folder = join(work, 'guided');
  const clean = () => assert.equal(git('-C', folder, 'status', '--porcelain'), '');
  const read = (...args) => setupCli('guided', ...args);
  function rejectUnconfirmed(state, choice, value) {
    assert.throws(
      () => read(choice, 'app', state.stamp, value),
      (error) => error.status === 2 && /Confirm just the pending choice/.test(error.stderr),
    );
    assert.equal(read().stamp, state.stamp, 'An unconfirmed suggestion must leave setup unchanged');
  }
  const button = page.locator('#update-project');
  await page.getByRole('link', { name: 'Home', exact: true }).click();
  await page.locator('#project-setup').press('Enter');
  await setupStep('2');
  await optionalSetupStory();
  const sessionMark = await page.evaluate(async () => {
    const other = new EventSource('/events/pilot?view=setup');
    const events = [];
    window.otherProjectUpdates = () => {
      other.close();
      return events;
    };
    await new Promise((accept, reject) => {
      other.onerror = reject;
      other.onmessage = ({ data }) => {
        events.push(data);
        if (data === 'connected') accept();
      };
    });
    return (window.setupMarker = 'same document');
  });
  const before = read();
  const collapse = await fullChecklist(before, 1);
  const docsPlan = 'Keep AGENTS.md. Link availability.test.mjs for the availability rule.';
  assert.throws(
    () => read('inspect'),
    (e) => e.status === 2 && /record the docs review/.test(e.stderr),
  );
  assert.throws(() => read('inspect', '--confirmed', 'stale', docsPlan), /Setup changed/);
  assert.equal(read().stamp, before.stamp);
  await setupStep('2');
  clean();
  const inspected = read('inspect', '--confirmed', before.stamp, docsPlan);
  assert.equal(inspected.setup.contextPlan, docsPlan);
  await setupStep('3');
  assert.equal(inspected.setup.repos[0].fast, null);
  rejectUnconfirmed(inspected, 'review-checks', 'acknowledged');
  const inventory = read('review-checks', 'app', '--confirmed', inspected.stamp, 'acknowledged');
  await setupStep('4');
  const improvements = read('plan-improvements', 'app', '--confirmed', inventory.stamp, 'keep');
  assert.equal(improvements.step, '5.1');
  const planned = read('hook', 'app', '--confirmed', improvements.stamp, 'skip');
  assert.equal(planned.step, '5.1');
  await page.locator('#setup-status[data-step="5.1"]').waitFor();
  await collapse.waitFor();
  assert.equal(
    await page.locator('#setup-steps [data-item="5.1"] code').first().innerText(),
    inspected.setup.repos[0].inspection.suggested,
  );
  assert.equal(await page.locator('#setup-steps > .phase:is([open], .step)').count(), 6);
  assert.equal(await page.locator('#checklist-count').innerText(), '4 of 10 required steps done');
  await collapse.press('Enter');
  await setupStep('5.1');
  assert.equal(await page.evaluate(() => window.setupMarker), sessionMark);
  assert.match(
    await page.locator('[aria-current=step] + .explanation').innerText(),
    /Fast checks catch mistakes/,
  );
  assert.match(await page.locator('#pipelines').innerText(), /CI\/CD setup · Coming later/);
  assert.equal(await page.locator('#pipelines button, #pipelines input, #pipelines a').count(), 0);
  await screenshot('setup-21-fast');
  await page.locator('#track-setup summary').press('Enter');
  const waitingId = page.getByLabel('Story ID', { exact: true });
  await waitingId.fill('11');
  assert.equal(inspected.setup.repos[0].fast, null);
  assert.equal(inspected.setup.repos[0].inspection.suggested, 'node --test');
  rejectUnconfirmed(planned, 'fast', 'node --test');
  assert.equal(inspected.current.targets[0].validate, '');
  assert.equal(inspected.current.targets[0].workflow, '');
  assert.equal(await button.count(), 0);
  clean();
  await screenshot('setup-21-unsaved');
  await accessible('decide fast');
  const selected = read('fast', 'app', '--confirmed', planned.stamp, 'node --test');
  assert.equal(selected.step, '5.2');
  await page.locator('#local-updates').filter({ hasText: 'Your edits are still here' }).waitFor();
  assert.equal(await waitingId.inputValue(), '11');
  assert.deepEqual(await page.evaluate(() => window.otherProjectUpdates()), ['connected']);
  await page.locator('#check-setup').click();
  await setupStep('5.2');
  await fixtureAction('setup-policies');
  await page.getByRole('link', { name: 'Home', exact: true }).click();
  assert.match(await page.locator('#continue-setup').innerText(), /5 of 10 done.*5\.2 · Full checks/s);
  await page.getByRole('link', { name: 'Continue setup' }).click();
  await setupStep('5.2');
  await page.reload();
  const resumed = read();
  assert.equal(resumed.step, '5.2');
  assert.equal(resumed.setup.contextPlan, docsPlan);
  assert.equal(resumed.setup.repos[0].fast, 'node --test');
  assert.equal(resumed.setup.repos[0].full, null);
  rejectUnconfirmed(resumed, 'local', 'node --test');
  assert.equal(resumed.current.targets[0].validate, '');
  assert.equal(await button.count(), 0);
  clean();
  await screenshot('setup-22-resumed');
  await fullChecklist(resumed, 5);
  assert.equal(await page.locator('[data-item="5.2"] .item-state').innerText(), 'Current');
  await screenshot('checklist-resumed');
  await collapse.press('Enter');
  const full = read('local', 'app', '--confirmed', resumed.stamp, 'node --test');
  assert.equal(full.setup.repos[0].hook, 'Skipped');
  rejectUnconfirmed(full, 'workflow', 'studioflow/workflow.md');
  await setupStep('6.1');
  await screenshot('delivery-decision');
  const chosen = read('workflow', 'app', '--confirmed', full.stamp, 'studioflow/workflow.md');
  assert.equal(chosen.step, '6.2');
  assert.equal(chosen.mapFile, 'studioflow/projects/guided.json');
  await page.reload();
  assert.equal(await button.count(), 0);
  await setupStep('6.2');
  assert.match(await page.locator('main').innerText(), /guided\.json/);
  assert.match(await page.locator('#setup-status').innerText(), /Waiting for you/);
  assert.ok((await page.locator('[aria-current=step] + .explanation').innerText()).includes(docsPlan));
  await screenshot('files-review');
  clean();
  // Only the fixture author performs these separately approved repo edits.
  await mkdir(join(folder, 'studioflow/projects'), { recursive: true });
  const workflow = join(folder, 'studioflow/workflow.md');
  await writeFile(
    workflow,
    'Read [guidance](../AGENTS.md). Run node --test. Report one reproducible availability example.',
  );
  const map = join(folder, 'studioflow/projects/guided.json');
  await writeFile(map, JSON.stringify(chosen.proposed));
  const checks = join(folder, 'studioflow/checks.md');
  const decisions = [
    '| Check | Decision | Evidence or reason |',
    '| --- | --- | --- |',
    '| Unit tests | Covered | Local · node --test |',
    '| Dependency security | Covered | CI · ci/security.yml#packages |',
    '| Secret scanning | Deferred | Agree scope at the next team review |',
    '| Visual checks | Not applicable | Command line app with no UI |',
    '| Performance budgets | Not planned | No latency target this release |',
  ].join('\n');
  await mkdir(join(folder, 'ci'));
  await writeFile(
    join(folder, 'ci/security.yml'),
    'jobs:\n  - job: packages\n    steps:\n      - script: npm audit --audit-level=moderate\n',
  );
  await writeFile(checks, decisions);
  git('-C', folder, 'add', 'studioflow', 'ci');
  git('-C', folder, 'commit', '-m', 'Approved single-ticket fixture');
  const plan = read();
  assert.equal(plan.canSave, false);
  assert.equal(plan.problem, null);
  assert.equal(plan.coverage[0].pending, true);
  read('reviewed', '--confirmed', plan.stamp);
  await page.locator('#setup-status[data-step="6.3"]').waitFor();
  await setupStep('6.3');
  await button.waitFor();
  const diff = await page.locator('.setup-review').innerText();
  assert.match(diff, /Not set → node --test/);
  assert.match(diff, /Not set → studioflow\/workflow\.md/);
  assert.ok(diff.includes(map));
  assert.match(diff, /doesn’t edit repo files, commit or push/);
  assert.equal(
    (
      await page.request.post(origin + '/projects/guided/setup', {
        form: { stamp: plan.stamp },
      })
    ).status(),
    400,
  );
  await screenshot('setup-33-save');
  await accessible('inline setup review');
  await page.setViewportSize({ width: 360, height: 810 });
  await noOverflow();
  await screenshot('setup-33-mobile');
  await page.setViewportSize({ width: 1440, height: 960 });
  await button.press('Enter');
  await page.locator('#setup-status[data-step="6.4"]').waitFor();
  await setupStep('6.4');
  assert.equal(new URL(page.url()).pathname, '/projects/guided/setup');
  assert.equal(read().current.targets[0].validate, 'node --test');
  await screenshot('setup-41-pending');
  await fixtureAction('setup-verify');
  await setupStep('done');
  const verified = read();
  assert.equal(verified.setup.repos[0].proof.fast, 1);
  assert.equal(verified.setup.repos[0].proof.full, 1);
  assert.equal(verified.setup.repos[0].hook, 'Skipped');
  assert.match(await page.locator('#setup-status').innerText(), /Studio Flow is updated/);
  assert.equal(await page.locator('#setup-steps .phase[open]').count(), 0);
  await accessible('verified setup');
  await screenshot('setup-done');
  await page.reload();
  const repoList = page.locator('#quality-checks [data-repo=app]');
  await repoList.locator('summary').first().press('Enter');
  const rows = repoList.locator(':scope > .check-rows');
  assert.match(await rows.innerText(), /Covered\s+CI · ci\/security.yml#packages/);
  assert.match(await rows.innerText(), /Deferred\s+Agree scope/);
  assert.match(await rows.innerText(), /Not applicable\s+Command line app/);
  assert.match(await rows.innerText(), /Not planned\s+No latency/);
  await screenshot('checks-covered');
  await fullChecklist(verified, 10);
  assert.equal(await page.locator('[data-item="4.1"] .item-state').innerText(), 'Skipped');
  const summary = await repoList.locator('.coverage-counts').innerText();
  for (const label of ['Covered 2', 'Deferred 1', 'Not planned 1', 'Not applicable 1', 'Needs review 14'])
    assert.ok(summary.includes(label), label);
  await screenshot('checklist-mixed');
  await page.setViewportSize({ width: 375, height: 810 });
  await noOverflow();
  await accessible('mixed checklist');
  await screenshot('checklist-mixed-mobile');
  await collapse.press('Enter');
  await page.setViewportSize({ width: 1440, height: 960 });
  await repoList.locator('.all-checks summary').press('Enter');
  const all = await repoList.locator('.all-checks').innerText();
  for (const title of [
    'OpenAPI validation',
    'Breaking changes and client contracts',
    'Accessibility',
    'Static analysis',
    'Database upgrades',
    'Needs review',
  ])
    assert.ok(all.includes(title));
  assert.doesNotMatch(all, /Redocly|oasdiff/);
  await page.setViewportSize({ width: 375, height: 810 });
  await noOverflow();
  await accessible('optional quality choices');
  await screenshot('checks-mobile');
  await page.setViewportSize({ width: 1440, height: 960 });
  await writeFile(checks, decisions.replace('Deferred', 'Not planned'));
  await page.reload();
  await setupStep('done');
  await repoList.locator('summary').first().press('Enter');
  assert.match(await rows.innerText(), /Needs review\s+Proposed Not planned/);
  const changed = read();
  assert.equal(changed.coverage[0].pending, true);
  await screenshot('checks-review-required');
  const reviewed = read('quality', 'app', '--confirmed', changed.stamp, changed.coverage[0].stamp);
  assert.equal(reviewed.coverage[0].pending, false);
  assert.equal(reviewed.step, 'done');
  await page.reload();
  await repoList.locator('summary').first().press('Enter');
  assert.match(await rows.innerText(), /Not planned\s+Agree scope/);
  await writeFile(checks, decisions);
  const restored = read();
  assert.equal(restored.coverage[0].pending, true);
  const complete = read('quality', 'app', '--confirmed', restored.stamp, restored.coverage[0].stamp);
  await page.reload();
  await page.getByRole('link', { name: 'Back to home' }).click();
  assert.equal(await page.locator('#continue-setup').count(), 0);
  await page.locator('#project-setup').press('Enter');
  await setupStep('done');
  await fullChecklist(complete, 10);
  const context = page.locator('[data-item="2"] > summary');
  await context.press('Enter');
  await contextGuide();
  assert.ok((await page.locator('[data-item="2"] .explanation').innerText()).includes(docsPlan));
  await screenshot('context-reopened');
  await phone('context-reopened');
  assert.equal(read().stamp, complete.stamp);
  await context.press('Enter');
  await page.locator('#revisit-checks > summary').press('Enter');
  await openDraft(
    '#revisit-checks',
    "$finish-setup project 'guided' \"" + join(work, 'local', 'projects', 'guided.json') + '" ' + origin,
    'keyboard',
    'Finish setup in Codex',
  );
  assert.equal(read().stamp, complete.stamp);
  await page.locator('#revisit-checks > summary').press('Enter');
  const fast = page.locator('[data-item="5.1"]');
  await fast.locator('summary').press('Enter');
  assert.match(await fast.locator('.explanation').innerText(), /Agreed command · node --test/);
  assert.equal(await button.count(), 0);
  assert.equal(read().stamp, complete.stamp, 'Reading an agreed choice must not reopen the decision');
  await screenshot('setup-revisit');
  await phone('setup-revisit');
  await accessible('completed setup');
  await page.getByRole('link', { name: 'Work items', exact: true }).click();
  assert.equal(await page.locator('#work-12, #queue-12').count(), 0);
  assert.match(await page.locator('#reason-12').innerText(), /Reconnect Azure DevOps|Feature refinement/);
  assert.equal(
    await page.locator('#items a[href*="/runs/"]').count(),
    0,
    'A matching story ID in another project must not import its run',
  );
  clean();
  console.log(
    'Project Setup passed. CLI and checklist agree at registration, live inspection, resumed choice and verification. Explicit fast and full decisions, hooks skipped, reviewed files, inline save, CI coverage, deferred, not planned, N/A and pending, real Node check, no automatic delivery.',
  );
}

async function runnerAction(command, mode, tab = page) {
  await tab.waitForLoadState('domcontentloaded');
  const url = tab.url();
  const stamp = await tab.evaluate(() => performance.timeOrigin);
  const result = tab.waitForResponse(
    (r) => r.request().method() === 'POST' && r.url().endsWith('?handler=Runner'),
  );
  await tab.locator('#runner-' + command).press('Enter');
  assert.equal((await result).status(), 204);
  await tab.locator('[data-runner="' + mode + '"]').waitFor();
  assert.equal(await tab.evaluate(() => performance.timeOrigin), stamp);
  assert.equal(tab.url(), url);
  assert.equal(await tab.locator('[data-runner]').count(), 1);
}

async function checkRunner() {
  await page.getByRole('link', { name: 'Runs', exact: true }).click();
  const status = async (mode) => page.locator('[data-runner="' + mode + '"]').waitFor();
  const heartbeat = async () =>
    JSON.parse(await readFile(join(work, 'local', 'runner', 'status.json'), 'utf8'));
  await status('Offline');
  await screenshot('runner-offline');
  await accessible('offline runner');
  const saved = await page.locator('#runner-start').evaluate((b) => ({
    url: b.form.action,
    form: Object.fromEntries(new FormData(b.form, b)),
  }));
  const post = (form, requestOrigin = origin) =>
    page.request.post(saved.url, {
      form,
      headers: { Origin: requestOrigin },
      maxRedirects: 0,
    });
  assert.equal((await post({ command: 'start' })).status(), 400);
  assert.equal((await post(saved.form, 'https://example.invalid')).status(), 403);
  assert.equal((await post({ ...saved.form, version: 'bad' })).status(), 400);
  assert.equal((await post({ ...saved.form, command: 'launch-unrelated-command' })).status(), 400);
  assert.equal(new URL(saved.url).searchParams.get('handler'), 'Runner');
  assert.deepEqual(Object.keys(saved.form).sort(), ['__RequestVerificationToken', 'command', 'version']);
  await assert.rejects(readFile(join(work, 'local', 'runner', 'status.json')), {
    code: 'ENOENT',
  });
  await runnerAction('start', 'Running');
  const first = await heartbeat();
  assert.ok(first.process > 0 && first.process !== host.pid && !first.active);
  try {
    assert.equal((await post(saved.form)).status(), 302);
    assert.equal((await heartbeat()).owner, first.owner);
    await page.reload();
    await page.locator('#notice').filter({ hasText: 'runner changed' }).waitFor();
    await page.goto(origin + '/projects/pilot/tickets');
    await page.locator('#find-ticket').fill('17');
    const other = await page.context().newPage();
    await other.goto(origin + '/projects/pilot/setup');
    await runnerAction('pause', 'Paused', other);
    await status('Paused');
    await other.close();
    assert.equal(await page.locator('#find-ticket').inputValue(), '17');
    assert.equal(await page.locator('#items .ticket:visible').count(), 1);
    assert.equal((await heartbeat()).owner, first.owner);
    await screenshot('runner-paused');
    await accessible('paused runner');
    await projectSettings();
    await page.locator('#model-default').selectOption('beta');
    await runnerAction('resume', 'Running');
    assert.equal(await page.locator('#model-default').inputValue(), 'beta');
    assert.equal(await page.evaluate(() => document.activeElement.id), 'runner-pause');
    await useControl('#toggle-runner-option');
    await page.locator('#notice').filter({ hasText: 'Stop the runner' }).waitFor();
    await page.getByRole('link', { name: 'Home', exact: true }).click();
    await page.setViewportSize({ width: 360, height: 800 });
    await noOverflow();
    await screenshot('runner-running-mobile');
    await runnerAction('drain', 'Offline');
    await page.setViewportSize({ width: 1440, height: 960 });
    await page.goto(origin + '/projects/pilot/features/10#story-11');
    assert.equal(await page.locator('#queue-11').count(), 0);
    await runnerAction('start', 'Running');
    await page.locator('#queue-11').waitFor();
    assert.equal(await page.locator('#model-11').isVisible(), false);
    assert.equal(await page.locator('#model-11').inputValue(), '');
    assert.equal(await page.locator('#story-11 form').evaluate((form) => form.checkValidity()), false);
    await page.locator('#model-11').waitFor();
    assert.equal(await page.locator('#story-11 a[href$="#queue-defaults"]').innerText(), 'Set user defaults');
    await page.locator('#model-11').selectOption('beta');
    assert.equal(await page.locator('#model-11').inputValue(), 'beta');
    assert.notEqual((await heartbeat()).owner, first.owner);
  } finally {
    if (await page.locator('#runner-stop').isVisible()) await runnerAction('stop', 'Offline');
  }
  await status('Offline');
  assert.equal((await heartbeat()).process, 0);
  await assert.rejects(readFile(join(work, 'local', 'runs', 'version')), {
    code: 'ENOENT',
  });
  console.log(
    'Runner passed. Real isolated startup, auth, replay refusal, pause, resume, drain, restart, stop. Empty queue.',
  );
}

async function checkManualWorkItems() {
  await setFlag('standalone', true);
  await setFlag('bugs', true);
  await page.goto(origin + '/projects/pilot/tickets');
  await useControl('#sync-now');
  await screenshot('manual-bugs');
  assert.doesNotMatch(await page.locator('#items').innerText(), /\bqueue\b/i);
  for (const [id, context, type] of [
    [11, 'Feature #10', 'User Story'],
    [18, 'Standalone', 'User Story'],
    [13, 'Feature #10', 'Bug'],
    [17, 'Standalone', 'Bug'],
  ]) {
    const row = page.locator('#item-' + id);
    assert.equal(await row.locator('#queue-' + id).count(), 0);
    await row.getByRole('button', { name: 'Work in Codex' }).click();
    const label = type === 'Bug' ? 'bug' : 'story';
    await page
      .getByRole('heading', {
        name: 'Work on ' + label + ' #' + id + ' in Codex',
      })
      .waitFor();
    const prompt = await page.locator('#draft-prompt').textContent();
    assert.ok(prompt.includes(context + ', ' + type + ' #' + id), prompt);
    await row.locator('#qa-' + id).click();
    await page
      .getByRole('heading', {
        name: 'Plan QA cases for ' + label + ' #' + id + ' in Codex',
      })
      .waitFor();
    const cases = await page.locator('#draft-prompt').textContent();
    assert.ok(cases.startsWith("$acceptance-cases Studio Flow project 'pilot'"), cases);
    assert.ok(cases.includes(context + ', ' + type + ' #' + id), cases);
    assert.equal(await page.locator('#story-draft a[href^="codex:"]').count(), 1);
    assert.equal(await row.locator('a[href*="/runs/"]').count(), 0);
  }
  await setFlag('existing', true);
  await useControl('#sync-now');
  await page.goto(origin + '/projects/pilot/features/8');
  await page.locator('#linked-work a[href="#story-21"]').click();
  await useControl('#work-21');
  await page.getByRole('heading', { name: 'Work on story #21 in Codex' }).waitFor();
  assert.match(await page.locator('#draft-prompt').textContent(), /Feature #8, User Story #21, target 'app'/);
  console.log('An existing linked ticket opened without a local Feature checkpoint.');
  await setFlag('existing', false);
  await setFlag('bugs', false);
  await setFlag('standalone', false);
  await page.goto(origin + '/projects/pilot/tickets');
  await useControl('#sync-now');
  console.log('Manual Work items passed for linked and standalone stories and Bugs with the runner off.');
}
async function checkPendingFilters() {
  const tickets = origin + '/projects/pilot/tickets';
  await setFlag('filter-options', true);
  await page.goto(tickets);
  await useControl('#sync-now');
  const area = page.locator('#ticket-area');
  const iteration = page.locator('#ticket-iteration');
  const search = page.locator('#find-ticket');
  const apply = page.getByRole('button', { name: 'Apply filters' });
  const applied = page.url();
  await area.selectOption('proof\\library');
  await iteration.selectOption('next');
  await search.fill('11');
  await apply.focus();
  const before = await apply.elementHandle();
  const preferences = join(work, 'local', 'queue-defaults.json');
  await replaceFixture(preferences, await readFile(preferences, 'utf8'));
  await page.waitForFunction((old) => !old.isConnected, before);
  assert.deepEqual(
    [
      await area.inputValue(),
      await iteration.inputValue(),
      await search.inputValue(),
      await apply.evaluate((el) => el === document.activeElement),
    ],
    ['proof\\library', 'next', '11', true],
  );
  assert.equal(page.url(), applied);
  await apply.press('Enter');
  await page.waitForURL((url) => url.searchParams.get('iteration') === 'next');
  assert.equal(new URL(page.url()).searchParams.get('area'), 'proof\\library');
  await page.getByRole('link', { name: /^Closed \(/ }).click();
  await page.waitForURL((url) => url.searchParams.get('filter') === 'closed');
  assert.match(await page.locator('.ticket-status-filter [aria-current]').innerText(), /^Closed /);
  await page.goto(origin + '/projects/guided/tickets');
  assert.match(await page.locator('.ticket-status-filter [aria-current]').innerText(), /^Open /);
  await page.goto(tickets);
  await page.waitForURL((url) => url.searchParams.get('filter') === 'closed');
  assert.deepEqual([await area.inputValue(), await iteration.inputValue()], ['proof\\library', 'next']);
  await page.goto(tickets + '#item-11');
  assert.match(await page.locator('.ticket-status-filter [aria-current]').innerText(), /^Open /);
  await page.goto(tickets + '?filter=all');
  assert.match(await page.locator('.ticket-status-filter [aria-current]').innerText(), /^All /);
  await page.goto(tickets + '?filter=open');
  await setFlag('filter-options', false);
  await page.goto(tickets + '?filter=open');
  await useControl('#sync-now');
}

async function checkStandaloneQueue() {
  await checkPendingFilters();
  await setFlag('standalone', true);
  await setFlag('unassigned', true);
  await page.goto(origin + '/projects/pilot/tickets');
  await useControl('#sync-now');
  assert.equal(await page.locator('#work-18, #queue-18').count(), 0);
  assert.match(await page.locator('#reason-18').innerText(), /add studio:pilot/);
  await screenshot('shared-unassigned');
  await setFlag('unassigned', false);
  await useControl('#sync-now');
  assert.ok(await page.locator('#work-18').isVisible());
  assert.equal(await page.locator('#queue-19').count(), 0);
  assert.match(await page.locator('#reason-19').innerText(), /Refinement/);
  assert.equal(await page.locator('#item-17 .item-status dd').count(), 1);
  assert.equal(await page.locator('#queue-18').count(), 0);
  assert.ok(await page.locator('#item-18 button[form="runner-controls"]').isVisible());

  host.stdin.write('runner-allow-queue\n');
  await page.locator('[data-runner="Paused"]').waitFor();
  await expectSavedQueue(18);
  await setFlag('empty-criteria', true);
  await useControl('#sync-now');
  assert.equal(await page.locator('#work-18, #queue-18').count(), 0);
  assert.match(await page.locator('#reason-18').innerText(), /acceptance criteria/);
  await setFlag('empty-criteria', false);
  await useControl('#sync-now');
  await expectSavedQueue(18);
  const current = await queueSubmission(18);
  for (const changes of [
    { choiceSource: '' },
    { choiceSource: 'ticket', reviewer: '' },
    { choiceSource: 'ticket', reviewer: 'user' },
    { choiceSource: 'ticket', model: 'unknown' },
    { choiceSource: 'ticket', effort: 'medium' },
  ])
    await expectQueueRefusal(current, changes, '/projects/pilot/tickets#item-18');
  const settings = join(work, 'local', 'queue-defaults.json');
  const saved = await readFile(settings, 'utf8');
  await setFlag('no-auto', true);
  await useControl('#queue-18');
  await page.locator('#retry-options-18').waitFor();
  await screenshot('queue-unavailable');
  assert.equal(await page.locator('#reviewer-18').inputValue(), 'auto');
  assert.ok(await page.locator('#work-18').isVisible());
  await useControl('#work-18');
  await page.locator('#story-draft').waitFor();
  assert.equal(await readFile(settings, 'utf8'), saved);
  await setFlag('no-auto', false);
  await page.reload();
  await expectSavedQueue(18);
  await screenshot('runner-standalone');
  await phone('runner-standalone');
  await setFlag('before-build', true);
  await page.goto(origin + '/projects/pilot/tickets');
  await useControl('#sync-now');
  await page.locator('#item-18').filter({ hasText: 'No linked QA cases' }).waitFor();
  await useControl('#qa-18');
  await page.getByRole('heading', { name: 'Plan QA cases for story #18 in Codex' }).waitFor();
  assert.match(await page.locator('#item-18').innerText(), /Backlog/);
  await page.goto(origin + '/projects/pilot/features/10');
  await useControl('#linked-work #qa-11');
  await page.getByRole('heading', { name: 'Plan QA cases for story #11 in Codex' }).waitFor();
  assert.match(await page.locator('#draft-prompt').textContent(), /Feature #10, User Story #11/);
  console.log('Unsent QA drafts passed before Build and from the Feature. Tickets unchanged.');
  await useControl('#sync-now');
  assert.match(await page.locator('#item-18').innerText(), /Queueing moves this story to Build/);
  await accessible('standalone queue options');
  await useControl('#queue-18');
  await page.locator('#run-status').filter({ hasText: 'Queued' }).waitFor();
  assert.match(await page.locator('#run-settings').innerText(), /alpha.*Persistent.*Auto-review/s);
  const rejected = page.url();
  assert.equal(await readFile(join(work, 'moved-to-build'), 'utf8'), '18');
  console.log('Backlog ticket moved to Build once through the standalone queue form.');
  host.stdin.write('reject-model\n');
  await page.getByRole('button', { name: 'Choose a different model' }).click();
  await page.waitForURL(/\/tickets#item-18$/);
  await page.locator('#options-18').press('Enter');
  await page.locator('#model-18').selectOption('beta');
  await page.locator('#effort-18').selectOption('medium');
  await page.locator('#reviewer-18').selectOption('user');
  await page.locator('#options-18').press('Enter');
  assert.match(
    await page.locator('#item-18 [data-choice-label]').innerText(),
    /This ticket · Beta · Medium · Manual review/,
  );
  await useControl('#queue-18');
  assert.equal(await readFile(settings, 'utf8'), saved);
  console.log(
    'Standalone queue passed. Saved defaults, refused incomplete and unavailable choices, retained supervised draft and collapsed override.',
  );
  assert.notEqual(page.url(), rejected);
  host.stdin.write('runner-offline\n');
  await page.locator('[data-runner="Offline"]').waitFor();
  await page.locator('#run-status').filter({ hasText: 'Queued' }).waitFor();
  assert.match(await page.locator('#run-settings').innerText(), /beta.*Medium.*Manual review/s);
  assert.match(await page.locator('#runner-hint').innerText(), /#18 is queued/);
  assert.equal(await page.locator('#runner-start').count(), 1);
  assert.equal(await page.locator('#runner-active, #thread-id').count(), 0);
  await screenshot('runner-queued');
  await phone('runner-queued');
  // Ticket 11 is still in manual control. A restart must not quietly give its slot to ticket 18.
  const queuedUrl = page.url();
  await page.locator('#runner-review').filter({ hasText: '#11' }).click();
  assert.equal(await page.locator('#run-status').innerText(), 'Manual control in Codex');
  await page.locator('#release-ticket summary').click();
  const finishedInCodex = page.locator('#release-ticket input[name="finished"]');
  assert.equal(await finishedInCodex.evaluate((input) => input.matches(':required:invalid')), true);
  await finishedInCodex.check();
  await page.getByRole('button', { name: 'Cancel ticket and release queue' }).click();
  await page.locator('#run-status', { hasText: 'Cancelled' }).waitFor();
  await page.goto(queuedUrl);
  assert.equal(await page.locator('#runner-review').count(), 0);
  const stamp = await page.evaluate(() => performance.timeOrigin);
  await runnerAction('start', 'Starting');
  host.stdin.write('runner-connect\n');
  await page.locator('#runner-active').filter({ hasText: '#18' }).waitFor();
  await page.locator('#run-status').filter({ hasText: 'Working in Codex' }).waitFor();
  const workingIcon = page.locator('#activity-status[data-active="true"] svg');
  await workingIcon.waitFor();
  assert.equal(await page.locator('#activity-status').innerText(), 'Working in Codex');
  assert.match(await page.locator('#activity-list').innerText(), /Added to the queue/);
  assert.doesNotMatch(await page.locator('#activity-list').innerText(), /Waiting for the runner/);
  assert.equal(await workingIcon.evaluate((svg) => getComputedStyle(svg).animationName), 'none');
  await page.emulateMedia({ reducedMotion: 'no-preference' });
  assert.equal(await workingIcon.evaluate((svg) => getComputedStyle(svg).animationName), 'working');
  await page.emulateMedia({ reducedMotion: 'reduce' });
  assert.equal(await page.locator('.machine .badge').count(), 0);
  assert.ok(await page.locator('#runner-stop').isDisabled());
  assert.equal(await page.locator('#stop').isEnabled(), true);
  await screenshot('runner-active');
  await phone('runner-active');
  await accessible('active runner');
  await runnerAction('pause', 'Paused');
  assert.ok(await page.locator('#runner-stop').isDisabled());
  await runnerAction('drain', 'Draining');
  assert.equal(await page.locator('#runner-start, #runner-resume, #runner-stop').count(), 0);
  host.stdin.write('runner-stale\n');
  await page.locator('[data-runner="Unconfirmed"]').waitFor();
  await page
    .locator('#activity-status[data-active="false"]')
    .filter({ hasText: 'Runner status unknown' })
    .waitFor();
  assert.equal(await page.locator('#runner-controls [name=command]').count(), 0);
  await page.locator('#runner-check').press('Enter');
  host.stdin.write('runner-exit\n');
  await page.locator('#runner-start').waitFor();
  await page.locator('#run-status').filter({ hasText: 'Codex reported ready' }).waitFor();
  assert.equal(await page.evaluate(() => performance.timeOrigin), stamp);
  const original = page.url();
  const runId = original.split('/').at(-1);
  const previousPath = join(work, 'local', 'runs', runId.replaceAll('-', '') + '.json');
  const previous = JSON.parse(await readFile(previousPath, 'utf8'));
  previous.stage = 'Blocked';
  previous.hold = 'TakenOver';
  previous.codexReport = null;
  previous.manualHandoff = true;
  previous.thread ??= '11111111-1111-1111-1111-111111111111';
  await replaceFixture(previousPath, JSON.stringify(previous));
  await replaceFixture(join(work, 'local', 'runs', 'version'), 'manual handoff');
  host.stdin.write('runner-allow-queue\n');
  await page.locator('[data-runner="Paused"]').waitFor();
  await page.locator('#continue-in-studio').waitFor();
  assert.match(await page.locator('#run-message').innerText(), /new chat for this ticket/);
  assert.equal(await page.locator('#resume').count(), 0);
  const handback = page.getByRole('form', { name: 'Hand back to the runner' });
  const finished = handback.getByRole('checkbox', { name: /done working in Codex/ });
  assert.equal(await finished.evaluate((box) => box.validity.valueMissing), true);
  await handback.getByRole('button', { name: 'Return to runner' }).click();
  assert.equal(page.url(), original);
  assert.equal(await finished.evaluate((box) => box.validity.valueMissing), true);
  await finished.check();
  await useControl('#continue-in-studio');
  assert.notEqual(page.url(), original);
  const continuation = page.url();
  assert.match(await page.locator('#run-status').innerText(), /Queued/);
  assert.match(await page.locator('.run-head').innerText(), /Continued from an earlier run/);
  assert.doesNotMatch(await page.locator('.run-head').innerText(), /Resuming this ticket in a new chat/);
  assert.equal(await page.locator('#thread-id').count(), 0);
  await page.goto(original);
  assert.match(await page.locator('#run-status').innerText(), /Continued in a new chat/);
  assert.equal(
    await page.getByRole('link', { name: 'Open the continuation' }).getAttribute('href'),
    new URL(continuation).pathname,
  );
  host.stdin.write('runner-offline\n');
  await page.locator('[data-runner="Offline"]').waitFor();
  await page.getByRole('link', { name: 'Runs', exact: true }).click();
  assert.match(await page.locator('.run-list').innerText(), /Standalone story/);
  await setFlag('standalone', false);
  console.log(
    'Standalone story passed. Real queue, simulated active turn, protected stop, drain and stale owner.',
  );
}

async function checkNewFeature(key, blocked = false) {
  await page.waitForLoadState('domcontentloaded');
  const prompt = `$workflow new-feature project '${key}'`;
  const copy = page.getByRole('button', {
    name: 'Copy New Feature text for Codex',
  });
  assert.equal(await copy.getAttribute('data-copy'), prompt);
  // Capture the real button's clipboard call without reading or replacing a user's clipboard.
  await page.evaluate((deny) => {
    let value;
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: {
        async writeText(text) {
          if (deny) throw new Error('Clipboard unavailable');
          value = text;
        },
        async readText() {
          return value;
        },
      },
    });
  }, blocked);
  const before = page.url();
  const writes = [];
  const record = (request) => {
    if (request.method() !== 'GET') writes.push(request.method());
  };
  page.on('request', record);
  await copy.press('Enter');
  if (blocked) {
    await page.locator('#text-new-feature').waitFor();
    assert.equal(await page.locator('#text-new-feature').innerText(), prompt);
  } else {
    await page.locator('#copy-new-feature').filter({ hasText: 'Copied' }).waitFor();
    assert.equal(await page.evaluate(() => navigator.clipboard.readText()), prompt);
  }
  page.off('request', record);
  assert.deepEqual(writes, []);
  assert.equal(page.url(), before);
  await noOverflow();
}

async function register(projectKey = 'pilot') {
  const first = projectKey === 'pilot';
  const project = first ? 'proof' : 'second';
  const checkout = first ? home : join(work, 'forms-home');
  const originUrl = first ? remote : 'https://dev.azure.com/example/second/_git/forms';
  if (!first) {
    git('init', '-b', 'main', checkout);
    git('-C', checkout, 'remote', 'add', 'origin', originUrl);
    git('-C', checkout, 'commit', '--allow-empty', '-m', 'Seed the separate project');
  }
  await page.goto(origin);
  await page
    .getByRole('heading', {
      name: first ? 'Connect a project' : 'Projects',
      exact: true,
    })
    .waitFor();
  await page.locator('#advanced > summary').click();
  if (first) {
    await page.getByRole('link', { name: 'Join shared project' }).click();
    await page.getByRole('heading', { name: 'Existing Home Repo' }).waitFor();
    await page.locator('[data-next]').waitFor();
    await page.getByRole('heading', { level: 1 }).click();
    await screenshot('join');
    await page.getByRole('link', { name: 'Cancel' }).click();
    await page.locator('#advanced > summary').click();
  }
  await page.getByRole('link', { name: 'Register project' }).click();
  if (first) {
    await page.locator('[data-next]').waitFor();
    assert.equal(await page.locator('[role="alert"].validation-summary-valid').isVisible(), false);
    await page.getByRole('heading', { level: 1 }).click();
    await screenshot('register');
  }
  const field = (name) => page.locator('[name="Form.' + name + '"]');
  for (const [key, value] of Object.entries({
    Key: projectKey,
    Name: first ? 'Pilot' : 'Second project',
    Home: checkout,
    Remote: originUrl,
    'Targets[0].Command': 'node --test',
    'Targets[0].Builds': '42',
  }))
    await field(key).fill(value);
  await page.locator('[data-add-target]').click();
  assert.equal(await page.locator('[data-target]').count(), 2);
  await page.getByRole('button', { name: 'Remove last code repo' }).click();
  await page.locator('[data-next]').click();
  for (const [key, value] of Object.entries({
    Org: 'example',
    Project: project,
    Team: 'team',
    Area: project,
    Tenant: first
      ? JSON.parse(await readFile(join(home, 'studioflow/projects/pilot.json'), 'utf8')).scope.tenant
      : '33333333-3333-3333-3333-333333333333',
    SignOff: '66666666-6666-6666-6666-666666666666',
  }))
    await field(key).fill(value);
  await page.locator('[data-next]').click();
  assert.ok((await page.locator('[data-review]').innerText()).includes(originUrl));
  const tagChoice = page.locator('[data-review] dt:has-text("project tag") + dd');
  assert.deepEqual(await tagChoice.allTextContents(), ['No']);
  if (first) {
    for (const checked of [true, false]) {
      await page.locator('[data-back]').click();
      await page.getByRole('checkbox', { name: /project tag/i }).setChecked(checked);
      await page.locator('[data-next]').click();
      assert.deepEqual(await tagChoice.allTextContents(), [checked ? 'Yes' : 'No']);
    }
  }
  await page.locator('[data-wizard] [type=submit]').click();
  await page.waitForURL(origin + '/projects/' + projectKey + '/setup');
  await setupStep('2');
  if (first) await setupPilot();
  await page.getByRole('link', { name: 'Home', exact: true }).click();
  await page.locator('.project-home').waitFor();
  assert.equal(await page.locator('.current, #feature-picker').count(), 0);
}
async function checkRegistrationUpdate() {
  await projectSettings();
  const config = join(home, 'studioflow', 'projects', 'pilot.json');
  const original = await readFile(config, 'utf8');
  const parsed = JSON.parse(original);
  parsed.name = 'Proposed pilot';
  await replaceFixture(config, JSON.stringify(parsed));
  await page.getByRole('link', { name: 'Review in Project Setup' }).click();
  const input = page.locator('[name="paths[app]"]');
  assert.equal(await input.inputValue(), home);
  parsed.name = 'Updated pilot';
  await replaceFixture(config, JSON.stringify(parsed));
  await useControl('#update-project');
  assert.match(await page.locator('[role="alert"]').innerText(), /map changed/i);
  await input.fill(join(home, 'unconfigured'));
  await useControl('#update-project');
  assert.match(await page.locator('[role="alert"]').innerText(), /checkout/i);
  await input.fill(home);
  await useControl('#update-project');
  await page.locator('.switch').filter({ hasText: 'Updated pilot' }).waitFor();
  assert.equal(await readFile(config, 'utf8'), JSON.stringify(parsed));
  await replaceFixture(config, original);
  await page.reload();
  await useControl('#update-project');
  await page.locator('.switch').filter({ hasText: 'Pilot' }).waitFor();
  await setupPilot();
  await chooseFeature(true);
}

async function checkFeature() {
  await step('5.2');
  await noOverflow();
  assert.equal(await page.locator('.phase[open]').count(), 1);
  assert.equal(await page.locator('.phase > summary .verified').count(), 4);
  await page.getByRole('link', { name: /Already open/ }).waitFor();
  await accessible('feature');
  assert.match(await page.locator('#reason-11').innerText(), /Code repo · reader/);
  await screenshot('feature-delivery');
  await phone('feature-delivery');
  await checkNewFeature('pilot');
  const azure = page.getByRole('link', {
    name: /Open Feature in Azure DevOps/,
  });
  assert.match(await azure.getAttribute('href'), /\/_workitems\/edit\/10$/);
  const picker = page.getByRole('combobox', { name: 'Change Feature' });
  await picker.focus();
  await page.keyboard.press('ArrowDown');
  await page.waitForURL(origin + '/projects/pilot/features/8');
  await step('1.1');
  assert.match(await azure.getAttribute('href'), /\/_workitems\/edit\/8$/);
  assert.equal(
    await page.locator('#copy-workflow').getAttribute('data-copy'),
    "$workflow feature 8 project 'pilot'",
  );
  assert.match(await page.locator('.current.waiting').innerText(), /Waiting for you/);
  const localDesign = join(dirname(documents), '8', 'TDD.md');
  await mkdir(dirname(localDesign), { recursive: true });
  await replaceFixture(localDesign, '# Local technical design');
  await step('3.1');
  assert.match(await page.locator('.current').innerText(), /Technical design draft.*Shared workflow: 1.1/s);
  assert.equal(await page.locator('.phase .verified').count(), 0);
  const featureActivity = join(work, 'local', 'projects-state', 'pilot', 'studioflow', 'features', '8');
  await mkdir(featureActivity, { recursive: true });
  const resume = join(featureActivity, 'activity.json');
  await replaceFixture(resume, JSON.stringify('Resume at 5.1: Review Test Plans coverage.'));
  await step('5.1');
  assert.match(
    await page.locator('.current').innerText(),
    /5.1.*Review Test Plans coverage.*Shared workflow: 1.1/s,
  );
  assert.equal(await page.locator('.phase .verified').count(), 0);
  await unlink(resume);
  await unlink(localDesign);
  await step('1.1');
  await screenshot('feature-intake');
  await phone('feature-intake');
  assert.equal(await page.locator('.phase .verified').count(), 0);
  await page.setViewportSize({ width: 320, height: 760 });
  await checkNewFeature('pilot', true);
  await screenshot('feature-mobile');
  const heading = page.locator('#feature-title');
  assert.ok((await heading.innerText()).includes('Gather requirements'));
  assert.ok(
    await heading.evaluate((h) => h.scrollWidth <= h.clientWidth && h.scrollHeight <= h.clientHeight),
  );
  await picker.focus();
  assert.equal(
    await page.locator('.feature-choice').evaluate((el) => getComputedStyle(el).outlineStyle),
    'solid',
  );
  await page.setViewportSize({ width: 375, height: 810 });
  await page.goto(origin + '/projects/pilot/features/10');
  await step('5.2');
  await noOverflow();
  await checkNewFeature('pilot', true);
  await page.locator('[id="open-PRD.md"]').focus();
  await page.keyboard.press('Enter');
  const preview = page.locator('[id="doc-PRD.md"] article');
  await preview.waitFor();
  assert.equal(await preview.locator('script, [href^="javascript:"]').count(), 0);
  const prd = join(documents, 'PRD.md');
  const saved = await readFile(prd, 'utf8');
  const navigation = await page.evaluate(() => performance.timeOrigin);
  await replaceFixture(prd, '# Editing a book\n\nLive preview from Git.');
  await preview.getByText('Live preview from Git.').waitFor();
  assert.equal(await page.locator('#text-new-feature').isVisible(), true, 'Live updates hid the fallback');
  assert.equal(await page.locator('#text-new-feature').innerText(), "$workflow new-feature project 'pilot'");
  assert.equal(await page.evaluate(() => performance.timeOrigin), navigation);
  assert.equal(await page.evaluate(() => document.activeElement.id), 'summary-PRD.md');
  assert.equal(await page.locator('#queue-11').isDisabled(), true);
  await replaceFixture(prd, saved);
  await preview.getByText('Compare titles.').waitFor();
  await page.locator('#review-cases').click();
  await page.locator('#case-find').check();
  await useControl('#select-cases');
  assert.equal(await page.locator('#case-find').isChecked(), true);
  assert.match(await page.locator('#cases').textContent(), /Draft.+review required/);
  assert.match(await page.locator('#cases').textContent(), /no execution recorded/);
  await noOverflow();
  await page.setViewportSize({ width: 1440, height: 960 });
}
async function checkDefaultChoices() {
  await page.getByRole('button', { name: 'More', exact: true }).press('Enter');
  await page.getByRole('link', { name: 'User defaults', exact: true }).press('Enter');
  await page.waitForURL(origin + '/projects/pilot/settings#queue-defaults');
  await page.getByRole('heading', { name: 'On this computer' }).waitFor();
  await page.getByRole('heading', { name: 'Shared with the team' }).waitFor();
  const shared = page.locator('.panel.setup').filter({ hasText: 'Shared with the team' });
  assert.ok(!(await shared.textContent()).includes(work), 'Team settings must not contain local paths.');
  const field = (name) => page.locator('#' + name + '-default');
  const values = () => Promise.all(['model', 'effort', 'reviewer'].map((name) => field(name).inputValue()));
  const preferences = join(work, 'local', 'queue-defaults.json');
  assert.deepEqual(await values(), ['', '', 'auto']);
  await assert.rejects(readFile(preferences), { code: 'ENOENT' });
  await setFlag('no-auto', true);
  await page.reload();
  assert.deepEqual(await values(), ['', '', '']);
  await setFlag('no-auto', false);
  await page.reload();
  const access = await page.locator('#queue-defaults .queue-access').innerText();
  assert.match(access, /same access.*Codex.*no extra access.*Full access.*outside the checkout.*can deny/s);
  assert.match(await page.locator('#queue-defaults').innerText(), /across all projects on this computer/);
  await screenshot('settings');
  await field('model').selectOption('alpha');
  assert.equal(await field('reviewer').locator('[value=user]').isDisabled(), true);
  await field('effort').selectOption('persistent');
  await useControl('#save-defaults');
  await page.locator('#queue-defaults [role=status]').waitFor();
  await page.reload();
  assert.deepEqual(await values(), ['alpha', 'persistent', 'auto']);
  await screenshot('defaults-saved');
  const configuration = await readFile(join(home, 'studioflow', 'projects', 'pilot.json'), 'utf8');
  assert.doesNotMatch(configuration, /reviewer|persistent|alpha/i);
  await accessible('queue defaults');
  await page.setViewportSize({ width: 375, height: 810 });
  await noOverflow();
  await screenshot('settings-mobile');
  await page.setViewportSize({ width: 1440, height: 960 });
  // An older, incomplete preference must not silently accept the Settings suggestion.
  const complete = await readFile(preferences, 'utf8');
  await replaceFixture(preferences, JSON.stringify({ model: 'alpha', effort: 'persistent' }));
  await chooseFeature();
  await page.locator('#queue-11').click();
  await page.locator('#reviewer-11').waitFor();
  assert.equal(await page.locator('#reviewer-11').inputValue(), '');
  assert.equal(await page.locator('#work-11').isEnabled(), true);
  await replaceFixture(preferences, complete);
  await page.reload();
  await expectSavedQueue(11);
  const stale = await queueSubmission(11);
  await page.locator('#story-11 a[href$="#queue-defaults"]').click();
  await page.waitForURL(origin + '/projects/pilot/settings#queue-defaults');
  await field('model').selectOption('beta');
  await field('effort').selectOption('medium');
  await field('reviewer').selectOption('user');
  await useControl('#save-defaults');
  await page.reload();
  assert.deepEqual(await values(), ['beta', 'medium', 'user']);
  await expectQueueRefusal(stale, {}, '/projects/pilot/features/10#notice');
  await page.goto(origin + '/projects/pilot/features/10#notice');
  assert.match(await page.locator('#notice').innerText(), /User defaults changed/);
  assert.match(
    await page.locator('#story-11 [data-choice-label]').innerText(),
    /Beta · Medium · Manual review/,
  );
  await page.locator('#story-11 a[href$="#queue-defaults"]').click();
  await field('model').selectOption('alpha');
  assert.equal(await field('reviewer').evaluate((el) => el.validity.valid), false);
  assert.equal(await field('reviewer').inputValue(), 'user');
  await field('reviewer').selectOption('auto');
  await field('effort').selectOption('persistent');
  await useControl('#save-defaults');
  const saved = await readFile(preferences, 'utf8');
  await field('model').selectOption('beta');
  assert.equal(await field('effort').evaluate((el) => el.validity.valid), false);
  await field('effort').selectOption('medium');
  await setFlag('catalog-offline', true);
  await useControl('#save-defaults');
  await page.locator('#queue-defaults [role=alert]').first().waitFor();
  assert.equal(await readFile(preferences, 'utf8'), saved);
  assert.ok(await page.locator('#save-defaults').isDisabled());
  await setFlag('catalog-offline', false);
  await setFlag('no-auto', true);
  await page.reload();
  assert.deepEqual(await values(), ['alpha', 'persistent', 'auto']);
  assert.equal(await field('reviewer').evaluate((el) => el.validity.valid), false);
  await setFlag('no-auto', false);
  await page.reload();
  assert.deepEqual(await values(), ['alpha', 'persistent', 'auto']);
  console.log(
    'Settings passed. Saved and reloaded both reviewers. Refused stale, partial and unavailable defaults and offline save.',
  );
  await chooseFeature();
  await step('5.2');
}
async function checkTicketOverride() {
  await expectSavedQueue(12);
  await page.locator('#options-12').focus();
  await page.keyboard.press('Enter');
  const chosen = (name) => page.locator('#' + name + '-12');
  assert.equal(await chosen('model').inputValue(), 'alpha');
  await chosen('model').selectOption('beta');
  await chosen('effort').selectOption('medium');
  await chosen('reviewer').selectOption('user');
  assert.equal(await chosen('effort').locator('[value=persistent]').isDisabled(), true);
  assert.match(
    await page.locator('#story-12 [data-choice-label]').innerText(),
    /This ticket · Beta · Medium · Manual review/,
  );
  await chosen('reviewer').focus();
  const stamp = await page.evaluate(() => performance.timeOrigin);
  const before = await chosen('reviewer').elementHandle();
  const refreshed = page.waitForResponse(
    (resp) =>
      resp.url() === page.url().split('#')[0] && resp.request().headers()['x-studioflow-live'] === '1',
  );
  // Force a real SSE refresh by replacing the same test-only defaults file.
  const path = join(work, 'local', 'queue-defaults.json');
  const previous = await readFile(path, 'utf8');
  await replaceFixture(path, previous);
  await refreshed;
  await page.waitForFunction((previous) => !previous.isConnected, before);
  await page.waitForFunction(
    () => document.activeElement.id === 'reviewer-12' && document.querySelector('#model-12').value === 'beta',
  );
  assert.equal(await page.evaluate(() => performance.timeOrigin), stamp);
  assert.equal(await chosen('reviewer').inputValue(), 'user');
  assert.equal(await chosen('effort').inputValue(), 'medium');
  await page.setViewportSize({ width: 375, height: 810 });
  await noOverflow();
  await accessible('ticket override');
  await page.setViewportSize({ width: 1440, height: 960 });
  await useControl('#queue-12');
  await page.waitForURL(/\/projects\/pilot\/runs\/[a-f0-9-]{36}$/);
  assert.match(await page.locator('#run-settings').innerText(), /beta.*Medium.*Manual review/s);
  assert.equal(await readFile(path, 'utf8'), previous);
  console.log(
    'Feature queue passed. Direct from saved defaults and isolated override across a live refresh.',
  );
  host.stdin.write('runner-offline\n');
  await page.locator('[data-runner="Offline"]').waitFor();
  assert.match(await page.locator('#runner-hint').innerText(), /#12 is queued/);
  assert.equal(await page.locator('#runner-start').count(), 1);
  assert.equal(await page.locator('#thread-id, [data-handoff]').count(), 0);
  host.stdin.write('runner-allow-queue\n');
  await page.locator('[data-runner="Paused"]').waitFor();
  await checkFeatureWaits();
  await checkBuildToValidate();
  const run = new URL(page.url()).pathname;
  await page.getByRole('link', { name: 'Feature #10', exact: true }).click();
  await page.setViewportSize({ width: 390, height: 844 });
  const linked = page.getByRole('link', { name: 'Linked work (2)' });
  await linked.press('Enter');
  await page.waitForURL(origin + '/projects/pilot/features/10#linked-work');
  assert.equal(await page.locator('#linked-work').evaluate((s) => document.activeElement === s), true);
  await page.locator('.rail a[href$="/tickets#item-12"]').press('Enter');
  await page.waitForURL(origin + '/projects/pilot/tickets#item-12');
  const record = page.locator('#item-12');
  const proof = record.getByRole('link', { name: 'View run' });
  assert.equal(await proof.getAttribute('href'), run);
  assert.match(await page.locator('#item-11 .item-status').innerText(), /Build.*Active.*Paused/s);
  assert.equal(await record.locator('.item-status dd').last().innerText(), 'Verified · Validate');
  assert.equal(await page.locator('#item-17 a[href*="/runs/"]').count(), 0);
  await useControl('#sync-now');
  assert.match(await record.locator('.item-status dd').first().innerText(), /^Validate/);
  assert.equal(await proof.getAttribute('href'), run);
  await page.setViewportSize({ width: 1440, height: 960 });
  await screenshot('work-with-runs');
  await phone('work-with-runs');
  await accessible('work items with runs');
  await proof.press('Enter');
  await page.waitForURL(origin + run);
  await page.locator('[data-handoff]').waitFor();
  await page.getByRole('link', { name: 'Runs', exact: true }).click();
  await page.locator('.run-list').waitFor();
  await screenshot('runner-list');
  await phone('runner-list');
  await page.locator('.run-list a[href="' + run + '"]').click();
  await page.locator('[data-handoff]').waitFor();
  await page.getByRole('link', { name: 'Feature #10', exact: true }).click();
  assert.equal(await page.locator('#status-12').innerText(), 'Verified · Validate');
  await page.locator('#view-run-12').waitFor();
  await page.locator('#view-run-11').click();
  assert.match(await page.locator('#run-settings').innerText(), /alpha.*Persistent.*Auto-review/s);
  await projectSettings();
  await page.locator('#effort-default').selectOption('');
  await page.locator('#model-default').selectOption('');
  await page.locator('#reviewer-default').selectOption('');
  assert.equal(await page.locator('#model-default').evaluate((node) => node.validity.valid), false);
  await page.reload();
  assert.equal(await page.locator('#model-default').inputValue(), 'alpha');
  await chooseFeature();
  await page.locator('#view-run-12').click();
  assert.match(await page.locator('#run-settings').innerText(), /beta.*Medium.*Manual review/s);
  await page.getByRole('link', { name: 'Feature #10', exact: true }).click();
  await page.locator('#view-run-11').waitFor();
}
async function checkFeatureWaits() {
  const back = page.url();
  await page.goto(origin + '/projects/pilot/features/10');
  const snapshots = [];
  for (const story of [11, 12]) {
    const id = (await page.locator('#view-run-' + story).getAttribute('href')).split('/').at(-1);
    const path = join(work, 'local', 'runs', id.replaceAll('-', '') + '.json');
    const original = await readFile(path, 'utf8');
    snapshots.push({ path, original });
    const run = { ...JSON.parse(original), stage: 'Blocked', hold: 'None', message: null };
    run.codexReport = 'WaitingReview';
    if (story === 12) run.blocker = 'Access';
    await replaceFixture(path, JSON.stringify(run));
  }
  await setFlag('bugs', true);
  await useControl('#sync-now');
  assert.match(
    await page.locator('.current').innerText(),
    /1 needs attention.*1 ready to queue.*1 in review/s,
  );
  assert.equal(await page.locator('#status-11').innerText(), 'Waiting for PR review');
  assert.equal(await page.locator('#status-11.warning').count(), 0);
  assert.doesNotMatch(
    await page.locator('.linked:has(#evidence-11)').innerText(),
    /Validation not yet verified|Waiting for tests|Waiting for required PR builds/,
  );
  assert.equal(await page.locator('#status-12.warning').innerText(), 'Blocked');
  assert.equal(await page.locator('#queue-13').isEnabled(), true);
  await noOverflow();
  for (const { path, original } of snapshots) await replaceFixture(path, original);
  await setFlag('bugs', false);
  await useControl('#sync-now');
  await page.goto(back);
}

async function checkBuildToValidate() {
  // Today's queue delegates delivery to Codex and leaves Validate to people.
  // Exercise the existing recovery path separately with a pre-change fixture.
  const id = new URL(page.url()).pathname.split('/').at(-1).replaceAll('-', '');
  const recordPath = join(work, 'local', 'runs', id + '.json');
  const queued = JSON.parse(await readFile(recordPath, 'utf8'));
  assert.equal(queued.story, 12);
  assert.equal(queued.codexDelivery, true);
  assert.equal(queued.stage, 'Queued');
  assert.equal(queued.modelTurns, 0);
  await replaceFixture(
    recordPath,
    JSON.stringify({
      ...queued,
      codexDelivery: false,
      branch: 'studio-flow/12-' + id.slice(0, 10),
    }),
  );
  await page.reload();
  const stamp = await page.evaluate(() => performance.timeOrigin);
  async function advance(event, status) {
    host.stdin.write(event + '\n');
    await page.waitForFunction((text) => document.querySelector('#run-status')?.innerText === text, status);
    assert.equal(await page.locator('[data-handoff]').count(), event === 'verified' ? 1 : 0);
  }
  const proof = page.getByRole('region', { name: 'Demo / verification' });
  assert.equal(await page.locator('#run-status').innerText(), 'Queued');
  assert.match(await proof.innerText(), /Validation not yet verified/);
  await advance('prepare', 'Ready to publish');
  const thread = await page.locator('#thread-id').textContent();
  assert.match(thread, /^[a-f0-9-]{36}$/);
  await advance('publish', 'Waiting for checks and review');
  await advance('pending', 'Waiting for PR checks');
  await advance('failed', 'Review fix queued');
  assert.match(await proof.locator('[data-pr-check]').innerText(), /Failed/);
  assert.equal(await page.locator('#tested-revision').innerText(), 'b'.repeat(40));
  assert.match(await page.locator('.run-head').innerText(), /required PR build failed/);
  await screenshot('run-failed');
  await phone('run-failed');
  await advance('fix', 'Waiting for checks and review');
  assert.equal(await proof.locator('[data-demo]').count(), 0);
  await advance('stale', 'Waiting for current PR checks');
  assert.doesNotMatch(
    await page.locator('.run-head').innerText(),
    /required PR build failed|checks and review passed/i,
  );
  assert.match(await proof.locator('[data-pr-check]').innerText(), /Stale/);
  await advance('review', 'Waiting for review');
  assert.match(await proof.innerText(), /Human review\s+Waiting/);
  assert.doesNotMatch(await page.locator('.run-head').innerText(), /Checks and review passed/);
  await screenshot('run-review');
  await phone('run-review');
  await advance('missing-demo', 'Waiting for evidence');
  assert.equal(await proof.locator('[data-demo]').count(), 0);
  assert.match(await proof.locator('[data-missing-demo]').innerText(), /ccccccc.*PR description/);
  await proof.locator('[data-missing-demo] summary').press('Enter');
  assert.equal(
    await proof.locator('[data-missing-demo] code').innerText(),
    'Evidence ' + 'c'.repeat(40) + ' https://…',
  );
  assert.match(await proof.innerText(), /With approval.*one story comment.*Update it/s);
  await screenshot('run-needs-demo');
  await phone('run-needs-demo');
  await advance('verified', 'Verified · Validate');
  assert.equal(await proof.locator('[data-missing-demo]').count(), 0);
  assert.match(await proof.innerText(), /Fast tests · [1-9]\d* passed · ccccccc/);
  assert.equal(await proof.locator('#tested-revision').innerText(), 'c'.repeat(40));
  assert.equal(await proof.getByText('node --test', { exact: true }).count(), 1);
  assert.equal(
    await proof.getByRole('link', { name: '#95' }).getAttribute('href'),
    'https://dev.azure.com/example/proof/_build/results?buildId=95',
  );
  assert.equal(await page.locator('#thread-id').textContent(), thread);
  assert.match(await page.locator('[data-handoff]').innerText(), /Verified Validate · story revision 2/);
  assert.match(await page.locator('[data-pr-check]').innerText(), /Passed/);
  assert.equal(
    await proof.getByRole('link', { name: 'View demo for ccccccc' }).getAttribute('href'),
    'https://example.org/demo',
  );
  assert.equal(await page.evaluate(() => performance.timeOrigin), stamp);
  await noOverflow();
  assert.equal(
    await proof.getByRole('link', { name: 'Compare with story #12' }).getAttribute('href'),
    'https://dev.azure.com/example/proof/_workitems/edit/12',
  );
  assert.match(await page.locator('#run-pr').getAttribute('href'), /\/pullrequest\/\d+$/);
  assert.equal(await page.getByRole('tab', { name: 'Updates' }).getAttribute('aria-selected'), 'true');
  assert.equal(await page.locator('#run-commands').isVisible(), false);
  assert.match(await proof.innerText(), /Human review\s+Confirmed/);
  assert.match(await page.locator('.run-head').innerText(), /Checks and review passed.*PR is still open/);
  await screenshot('run-verified');
  await phone('run-verified');
  await page.getByRole('tab', { name: 'Updates' }).press('ArrowRight');
  assert.equal(await page.getByRole('tab', { name: 'Commands' }).getAttribute('aria-selected'), 'true');
  assert.equal(await page.locator('#run-reasoning').isVisible(), false);
  const record = JSON.parse(await readFile(recordPath, 'utf8'));
  const entries = Array.from({ length: 12 }, (_, index) => ({
    at: new Date(Date.now() + index).toISOString(),
    kind: 'Command',
    text: 'node --test',
    commandKey: 'command-' + index,
    commandStatus: 'completed: exit 0',
    commandOutput: 'test run ' + index,
  }));
  record.activity = record.activity.filter(
    (entry) => !['Command', 'Output', 'Command status'].includes(entry.kind),
  );
  record.activity.push(...entries);
  await replaceFixture(recordPath, JSON.stringify(record));
  await replaceFixture(join(work, 'local', 'runs', 'version'), 'run activity seeded');
  await page.locator('#command-command-11').waitFor();
  const visibleCommands = page.locator('#run-commands [data-page-entry]:visible');
  assert.equal(await visibleCommands.count(), 10);
  assert.equal(await page.getByRole('tab', { name: 'Commands' }).getAttribute('aria-selected'), 'true');
  await page.locator('#commands-older').click();
  assert.equal(await visibleCommands.count(), 2);
  await page.locator('#command-label-command-1').click();
  assert.match(await page.locator('#command-command-1 pre').last().innerText(), /test run 1/);
  record.activity[record.activity.length - entries.length] = {
    ...entries[0],
    text: 'Run tests · sensitive arguments and output withheld',
    commandOutput: null,
  };
  record.activity.push({ ...entries.at(-1), commandKey: 'command-12' });
  await replaceFixture(recordPath, JSON.stringify(record));
  await replaceFixture(join(work, 'local', 'runs', 'version'), 'run activity updated');
  await page.locator('#command-command-12').waitFor({ state: 'attached' });
  assert.equal(await visibleCommands.count(), 2);
  assert.equal(await page.locator('#command-command-1').getAttribute('open'), '');
  const hiddenCommand = page.locator('#command-command-0');
  assert.equal(await hiddenCommand.locator('summary code').innerText(), 'Run tests');
  await hiddenCommand.locator('summary').click();
  assert.match(await hiddenCommand.innerText(), /Arguments and output hidden/);
  assert.equal(await hiddenCommand.locator('pre').count(), 0);
  await page.getByRole('tab', { name: 'Commands' }).press('Home');
  await accessible('verified delivery');
  await page.setViewportSize({ width: 375, height: 810 });
  await noOverflow();
  await screenshot('run-verified-mobile');
  await page.setViewportSize({ width: 1440, height: 960 });
  await advance('missing-demo', 'Waiting for evidence');
  assert.doesNotMatch(await proof.innerText(), /Verified.*Validate/);
  await advance('verified', 'Verified · Validate');
}
async function checkWorkInCodex() {
  const button = page.getByRole('button', {
    name: 'Work in Codex on story #11',
  });
  const requests = async () =>
    (await readFile(join(work, 'bootstrap-requests'), 'utf8')).trim().split(/\r?\n/);
  const baseline = await requests();
  const before = git('status', '--porcelain');
  const saved = await button.evaluate((b) => ({
    action: b.formAction,
    form: Object.fromEntries(new FormData(b.form, b)),
  }));
  const post = (url, form = saved.form) =>
    page.request.post(url, {
      form,
      maxRedirects: 0,
      headers: { Origin: origin },
    });
  assert.equal(new URL(saved.action).searchParams.get('handler'), 'Work');
  assert.equal((await post(saved.action, {})).status(), 400);
  assert.equal((await post(saved.action.replace('/10?', '/8?'))).status(), 400);
  for (const change of [{ story: '12' }, { target: 'other' }, { revision: '2' }, { choice: 'wrong' }])
    assert.equal((await post(saved.action, { ...saved.form, ...change })).status(), 400);
  if (process.env.STUDIOFLOW_SMOKE_CAPTURE)
    await page.locator('[id="step-5.2"]').screenshot({
      path: join(process.env.STUDIOFLOW_SMOKE_CAPTURE, 'manual-codex.png'),
      animations: 'disabled',
    });
  await setFlag('moved', true);
  await useControl('#work-11');
  assert.match(await page.locator('#notice').innerText(), /Refinement/);
  await setFlag('moved', false);
  assert.deepEqual(await requests(), baseline);
  // A failed explicit queue attempt invalidates the one-minute display cache.
  await setFlag('catalog-offline', true);
  await useControl('#queue-11');
  await page.locator('#retry-options-11').waitFor();
  host.stdin.write('runner-offline\n');
  await page.locator('[data-runner="Offline"]').waitFor();
  assert.equal(await page.locator('.machine strong').first().innerText(), 'Runner offline');
  await button.evaluate((b) => {
    for (const name of ['path', 'prompt', 'threadId', 'command']) {
      const input = document.createElement('input');
      input.name = name;
      input.value = 'untrusted-example';
      b.form.append(input);
    }
  });
  await button.press('Enter');
  await page.getByRole('heading', { name: 'Work on story #11 in Codex' }).waitFor();
  await checkLocalFolder('#story-draft', 'draft');
  assert.deepEqual(await requests(), baseline);
  const prompt = await page.locator('#draft-prompt').innerText();
  assert.equal(
    prompt,
    "$deliver-ticket Interactive mode for Studio Flow project 'pilot', Feature #10, User Story #11, target 'app'.",
  );
  assert.doesNotMatch(prompt, /untrusted-example|#12|https:|dev\.azure|tenant|Filter|token|secret/i);
  await page.reload();
  assert.deepEqual(await requests(), baseline);
  assert.equal(await page.locator('#story-draft').count(), 0);
  await setFlag('no-desktop', true);
  await page.setViewportSize({ width: 375, height: 810 });
  await useControl('#work-12');
  await page.getByRole('heading', { name: 'Work on story #12 in Codex' }).waitFor();
  await checkLocalFolder('#story-draft', 'draft');
  const manual = prompt.replace('Story #11', 'Story #12');
  assert.deepEqual(await requests(), baseline);
  await screenshot('story-codex-copy-mobile');
  await page.evaluate(() => {
    Object.defineProperty(navigator, 'clipboard', {
      value: { writeText: async (value) => (window.lastCopied = value) },
      configurable: true,
    });
  });
  for (const [field, expected] of [
    ['folder', resolve(root)],
    ['prompt', manual],
  ]) {
    assert.equal(await page.locator('#draft-' + field).innerText(), expected);
    await page
      .locator('#story-draft')
      .getByRole('button', { name: 'Copy ' + field })
      .click();
    assert.equal(await page.evaluate(() => window.lastCopied), expected);
  }
  await noOverflow();
  await accessible('manual story text');
  assert.deepEqual(await requests(), baseline);
  await page.evaluate(() => (window.lastCopied = null));
  await openDraft('#story-draft', manual);
  assert.equal(await page.evaluate(() => window.lastCopied), null);
  assert.deepEqual(await requests(), baseline);
  assert.equal(git('status', '--porcelain'), before);
  await assert.rejects(readFile(join(work, 'local', 'runs', 'version')), {
    code: 'ENOENT',
  });
  await page.setViewportSize({ width: 1440, height: 960 });
  await setFlag('no-desktop', false);
  await setFlag('catalog-offline', false);
  await page.goto(origin + '/projects/pilot/features/10');
  const recorded = await requests();
  return async (otherProject = false) => {
    const response = await post(otherProject ? saved.action.replace('/pilot/', '/tax-forms/') : saved.action);
    if (otherProject) assert.equal(response.status(), 400);
    else {
      assert.equal(response.status(), 302);
      assert.equal(response.headers().location, await page.locator('#view-run-11').getAttribute('href'));
      assert.equal(await page.locator('#work-11').count(), 0);
    }
    assert.deepEqual(await requests(), recorded);
  };
}
async function queueSubmission(id) {
  return page.locator('#queue-' + id).evaluate((button) => ({
    url: button.hasAttribute('formaction') ? button.formAction : button.form.action,
    form: Object.fromEntries(new FormData(button.form, button)),
  }));
}

async function expectQueueRefusal(saved, changes, destination) {
  const response = await page.request.post(saved.url, {
    form: { ...saved.form, ...changes },
    maxRedirects: 0,
    headers: { Origin: origin },
  });
  assert.deepEqual([response.status(), response.headers().location], [302, destination]);
}

async function expectSavedQueue(id) {
  const queue = page.locator('#queue-' + id);
  await queue.waitFor();
  const form = queue.locator('xpath=ancestor::form');
  assert.equal(
    await form.locator('[data-choice-label]').innerText(),
    'User defaults · Alpha · Persistent · Auto-review',
  );
  assert.equal(await form.locator('select[name=model]').isVisible(), false);
  assert.equal(await form.locator('input[name=choiceSource]').inputValue(), 'defaults');
  assert.ok(await queue.isEnabled());
}

async function checkReworkSelection() {
  assert.equal((await queueSubmission(11)).form.revision, '1');
  await setFlag('rework', true);
  await useControl('#queue-11');
  await page.waitForURL(origin + '/projects/pilot/features/10#notice');
  assert.match(await page.locator('#notice').innerText(), /story changed/i);
  await useControl('#sync-now');
  assert.equal(await page.locator('#queue-11').innerText(), 'Queue for rework');
  assert.equal((await queueSubmission(11)).form.revision, '2');
  await setFlag('rework', false);
  await useControl('#sync-now');
}

async function checkQueue() {
  await checkReworkSelection();
  await setFlag('unavailable', true);
  await useControl('#sync-now');
  await page.getByText('Stale data').waitFor();
  assert.match(await page.locator('.current.blocked').innerText(), /Blocked/);
  await screenshot('feature-blocked');
  assert.equal(await page.locator('#feature-picker option').count(), 2);
  assert.equal(await page.locator('#queue-11').isDisabled(), true);
  await setFlag('unavailable', false);
  await setFlag('empty', true);
  await useControl('#sync-now');
  await page.locator('#empty-features').filter({ hasText: 'No Features' }).waitFor();
  assert.equal(await page.locator('.current, #feature-picker').count(), 0);
  await screenshot('features-empty');
  await accessible('empty board');
  await checkNewFeature('pilot');
  await setFlag('empty', false);
  await useControl('#sync-now');
  await step('5.2');
  // Keep the rendered button enabled, move the ticket on the adapter, then POST.
  await setFlag('moved', true);
  await useControl('#queue-11');
  assert.match(await page.locator('main > .note').textContent(), /Refinement/);
  assert.equal(await page.locator('#notice').isVisible(), true);
  assert.ok(page.url().includes('/features/10'));
  await setFlag('moved', false);
  await setFlag('catalog-offline', true);
  await useControl('#queue-11');
  assert.match(await page.locator('main > .note').textContent(), /Model list unavailable/);
  // The saved model and level are still shown but cannot be verified.
  assert.ok(await page.locator('#retry-options-11').isVisible());
  assert.ok(await page.locator('#queue-11').isDisabled());
  assert.ok(await page.locator('#work-11').isEnabled());
  await setFlag('catalog-offline', false);
  await page.locator('#retry-options-11').click();
  await page.waitForLoadState('domcontentloaded');
  await page.locator('#retry-options-11').waitFor({ state: 'detached' });
  await expectSavedQueue(11);
  await screenshot('feature-defaults');
  await phone('feature-defaults');
  await useControl('#queue-11');
  await page.waitForURL(/\/projects\/pilot\/runs\/[a-f0-9-]{36}$/);
  assert.equal(await page.locator('#run-status').innerText(), 'Queued');
  assert.match(await page.locator('#run-settings').innerText(), /alpha.*Persistent.*Auto-review/s);
  assert.equal(await page.locator('.machine strong').innerText(), 'Runner paused');
  await useControl('#stop');
  await page.reload();
  assert.equal(await page.locator('#run-status').innerText(), 'Stopped');
  await setFlag('unavailable', true);
  await useControl('#resume');
  assert.equal(await page.locator('#run-status').innerText(), 'Stopped');
  await setFlag('unavailable', false);
  await useControl('#resume');
  assert.equal(await page.locator('#run-status').innerText(), 'Queued');
  await useControl('#pause');
  assert.equal(await page.locator('#run-status').innerText(), 'Paused');
  assert.equal(await page.locator('#activity-status[data-active="false"]').innerText(), 'Paused');
  await page.setViewportSize({ width: 375, height: 810 });
  await noOverflow();
  await accessible('runs');
  await page.getByRole('link', { name: 'Feature #10', exact: true }).click();
  await page.locator('#view-run-11').waitFor();
  assert.equal(await page.locator('#status-11').innerText(), 'Paused');
  assert.equal(await page.locator('#view-run-11').getAttribute('aria-describedby'), 'status-11');
  assert.equal(await page.locator('.rail #evidence-11').count(), 1);
  await noOverflow();
  await accessible('feature with a paused run');
}
async function checkPrFollowUp(runPath, run) {
  const folder = join(work, 'local', 'worktrees', run.id.replaceAll('-', ''));
  assert.equal(resolve(run.worktree), resolve(folder));
  await mkdir(folder, { recursive: true });
  const pr = run.remote + '/pullrequest/63';
  const receipt = {
    run: run.id,
    story: run.story,
    repo: run.remote,
    dispatch: '88888888-8888-8888-8888-888888888888',
    result: 'waiting',
    pr,
  };
  await replaceFixture(join(folder, 'delivery-receipt.json'), JSON.stringify(receipt));
  const waiting = {
    ...run,
    thread: '77777777-7777-7777-7777-777777777777',
    stage: 'Blocked',
    hold: 'None',
    message: null,
    codexReport: 'WaitingReview',
  };
  const state = async (snapshot) => {
    await replaceFixture(runPath, JSON.stringify(snapshot));
    await page.reload();
    return {
      status: await page.locator('#run-status').innerText(),
      action: await page.locator('#resume').innerText(),
      link: await page.locator('#run-pr').evaluateAll((links) => links[0]?.href),
      primary: await page
        .locator('.run-head .primary:visible')
        .evaluateAll((items) => items.map((item) => item.id)),
    };
  };

  assert.deepEqual(await state(waiting), {
    status: 'Waiting for PR review',
    action: 'Have Studio Flow check PR feedback',
    link: pr,
    primary: ['run-pr'],
  });
  assert.ok(await page.locator('#takeover-details summary').isVisible());
  const pending = {
    ...waiting,
    stage: 'Driving',
    hold: 'TakenOver',
    dispatch: receipt.dispatch,
    interruption: 'Pending',
    codexReport: null,
  };
  await replaceFixture(runPath, JSON.stringify(pending));
  await page.reload();
  assert.equal(await page.locator('#run-status').innerText(), 'Stopping runner turn');
  assert.equal(await page.locator('#open-codex, #return-to-runner, #release-ticket').count(), 0);
  const unopened = await state({ ...waiting, codexReport: 'WaitingPublish' });
  assert.equal(unopened.link, undefined);
  assert.equal(unopened.action, 'Resume ticket');
  assert.deepEqual(unopened.primary, ['resume']);
  for (const [blocker, message, codexReport] of [
    ['Access', 'A required permission was denied.', 'Blocked'],
    ['Environment', 'Reconnect the local Codex service.', 'WaitingReview'],
  ]) {
    assert.deepEqual(await state({ ...waiting, blocker, message, codexReport }), {
      status: 'Blocked',
      action: 'Resume ticket',
      link: pr,
      primary: ['resume'],
    });
    assert.equal(await page.locator('#run-message').innerText(), message);
    await noOverflow();
  }
  await accessible('blocked run with open PR');
  const abandoned = 'A required PR was abandoned. Restore it or cancel this ticket to release the queue.';
  const interrupted = await state({ ...waiting, pollError: abandoned });
  assert.equal(interrupted.status, 'Check PR status');
  assert.equal(interrupted.link, pr);
  assert.equal(await page.locator('#run-message').innerText(), abandoned);
  await replaceFixture(
    join(folder, 'delivery-receipt.json'),
    JSON.stringify({ ...receipt, result: 'ready' }),
  );
  assert.deepEqual(await state({ ...waiting, codexReport: 'Ready' }), {
    status: 'Waiting for merge',
    action: 'Have Studio Flow check PR feedback',
    link: pr,
    primary: ['run-pr'],
  });
  await page.locator('#release-ticket summary').click();
  await page.getByRole('button', { name: 'Cancel ticket and release queue' }).click();
  await page.locator('#run-status', { hasText: 'Cancelled' }).waitFor();
  assert.equal(await page.locator('#resume').count(), 0);
  assert.equal(await page.locator('#release-ticket').count(), 0);
  assert.match(await page.locator('#run-message').innerText(), /board are unchanged/);
  assert.equal(JSON.parse(await readFile(runPath, 'utf8')).stage, 'Closed');
  const runUrl = page.url();
  await replaceFixture(
    runPath,
    JSON.stringify({
      ...waiting,
      stage: 'Closed',
      linked: true,
      pr: { repository: 'app', number: 63, title: 'Filter', status: 'completed', url: pr },
    }),
  );
  await page.goto(origin + '/projects/pilot/features/10#story-11');
  await page.locator('#queue-11').waitFor();
  assert.equal(await page.locator('#queue-11').innerText(), 'Queue for rework');
  assert.match(await page.locator('#story-11').innerText(), /Merged/);
  await page.goto(runUrl);
  console.log(
    'Ready waited for merge. Explicit cancellation released the slot without completing the ticket.',
  );
  console.log('PR link stayed visible for a review wait, permission denial and environment failure.');
}
async function checkReviewerHold() {
  // Only the disposable BrowserHost directory. No Codex server or native
  // conversation is started as part of the browser check.
  await page.locator('#view-run-11').click();
  const id = new URL(page.url()).pathname.split('/').at(-1);
  assert.match(id, /^[a-f0-9-]{36}$/);
  const path = join(work, 'local', 'runs', id.replaceAll('-', '') + '.json');
  const run = JSON.parse(await readFile(path, 'utf8'));
  assert.equal(run.id, id);
  assert.equal(run.story, 11);
  assert.equal(run.hold, 'Paused');
  await checkPrFollowUp(path, run);
  const thread = '77777777-7777-7777-7777-777777777777';
  Object.assign(run, {
    thread,
    stage: 'Blocked',
    hold: 'None',
    originalReviewer: 'User',
    review: {
      thread,
      dispatch: '88888888-8888-8888-8888-888888888888',
      prior: 'User',
      restored: false,
    },
    message: 'Original reviewer not confirmed.',
  });
  await replaceFixture(path, JSON.stringify(run));
  await page.reload();
  assert.equal(await page.locator('#open-codex').count(), 0);
  assert.equal(await page.locator('#thread-id').isVisible(), false);
  await page.locator('#run-technical summary').click();
  assert.equal(await page.locator('#copy-thread').isDisabled(), true);
  assert.equal(await page.locator('#resume').count(), 0);
  assert.equal(await page.locator('#thread-id').innerText(), thread);
  assert.match(await page.locator('#run-message').innerText(), /could not verify/);
  assert.equal(await page.locator('#take-over').count(), 0);
  assert.equal(await page.locator('.run-head .primary:visible').getAttribute('id'), 'check-reviewer');
  await noOverflow();
  await accessible('reviewer verification');
  await useControl('#check-reviewer');
  const waiting = JSON.parse(await readFile(path, 'utf8'));
  assert.equal(waiting.checkReviewer, true);
  assert.equal(waiting.stage, 'Blocked');
  assert.equal(waiting.modelTurns, 0);
  assert.equal(await page.locator('#check-reviewer').isDisabled(), true);
  waiting.review.restored = true;
  waiting.checkReviewer = false;
  waiting.hold = 'TakenOver';
  waiting.message = 'Original reviewer verified. Manual hold remains active.';
  await replaceFixture(path, JSON.stringify(waiting));
  await page.reload();
  assert.equal(await page.locator('#run-status').innerText(), 'Manual control in Codex');
  await page.locator('#run-technical summary').click();
  assert.equal(await page.locator('#check-reviewer').count(), 0);
  assert.equal(await page.locator('#open-codex').isEnabled(), true);
  assert.equal(await page.locator('#copy-thread').isEnabled(), true);
  assert.equal(await page.locator('#resume').count(), 0);
  assert.equal(await page.locator('#continue-in-studio').isEnabled(), true);
  assert.equal(await page.locator('.run-head .primary:visible').getAttribute('id'), 'continue-in-studio');
  assert.equal(await page.locator('#thread-id').innerText(), thread);
  await noOverflow();
}
async function checkHandoffStatus() {
  await page.setViewportSize({ width: 1440, height: 960 });
  await setFlag('finished', true);
  await page.goto(origin + '/projects/pilot/features');
  assert.equal(
    new URL(await page.locator('#sync-now').evaluate((b) => b.form.action)).searchParams.get('handler'),
    'Sync',
  );
  await useControl('#sync-now');
  assert.equal(page.url(), origin + '/projects/pilot/features');
  await page.locator('#feature-list a[href$="/features/22"]').click();
  await step('5.4');
  assert.match(await page.locator('.current.complete').innerText(), /Complete.*handoff verified/);
  await screenshot('feature-complete');
  await accessible('completed handoff');
  await setFlag('mismatch', true);
  await useControl('#sync-now');
  assert.match(await page.locator('.current.blocked').innerText(), /Blocked.*current PR/);
  assert.equal(await page.locator('.current.complete').count(), 0);
  await screenshot('feature-mismatch');
  assert.equal(await page.locator('[id="step-5.4"] summary .verified').count(), 0);
}

async function checkAbout() {
  const nav = page.getByRole('navigation', { name: 'Studio Flow' });
  await nav.getByRole('button', { name: 'More', exact: true }).press('Enter');
  assert.equal(
    await nav.getByRole('link', { name: 'Inspiration', exact: true }).getAttribute('href'),
    '/inspiration',
  );
  const practices = nav.getByRole('link', {
    name: 'How it works',
    exact: true,
  });
  await practices.press('Enter');
  await page.getByRole('heading', { name: 'How Studio Flow works' }).waitFor();
  assert.deepEqual((await page.getByRole('heading', { level: 2 }).allInnerTexts()).slice(0, 3), [
    '1. Set up a project',
    '2. Plan a Feature',
    '3. Deliver a ticket',
  ]);
  await page.getByText(/next ticket waits until all required PRs merge or you cancel/).waitFor();
  await page.getByText(/leave work item completion off/i).waitFor();
  assert.equal(await page.getByRole('heading', { name: 'Skill or instruction?' }).count(), 0);
  assert.equal(await page.getByRole('link', { name: 'skill', exact: true }).count(), 0);
  await accessible('how it works');
  await screenshot('how-it-works');
  await page.setViewportSize({ width: 320, height: 790 });
  await noOverflow();
  await screenshot('how-it-works-mobile');
  await practices.focus();
  await page.keyboard.press('Tab');
  const about = nav.getByRole('link', { name: 'About', exact: true });
  assert.ok(await about.evaluate((el) => el === document.activeElement));
  await page.keyboard.press('Enter');
  await page.setViewportSize({ width: 1440, height: 960 });
  assert.equal(await page.locator('#sources').count(), 0);
  await page.getByRole('heading', { name: 'About Studio Flow' }).waitFor();
  assert.equal(await page.getByRole('link', { name: 'Set up a project' }).getAttribute('href'), '/setup');
  await screenshot('about');
  await accessible('about');
  await page.setViewportSize({ width: 375, height: 810 });
  await noOverflow();
  await screenshot('about-mobile');
  await page.setViewportSize({ width: 1440, height: 960 });
  await nav.getByRole('link', { name: 'Inspiration', exact: true }).click();
  await page.getByRole('heading', { name: 'Inspiration' }).waitFor();
  const markdown = await readFile(join(root, 'docs/about-sources.md'), 'utf8');
  const sources = [...markdown.matchAll(/^- \[[^\]]+\]\((https:\/\/[^)]+)\)/gm)].map(
    (m) => new URL(m[1]).href,
  );
  assert.ok(sources.length >= 23);
  const principles = [
    'Progressive disclosure',
    'Brevity',
    'Just enough context',
    'Make it hard to do the wrong thing',
    'Prefer deterministic checks.',
  ];
  assert.deepEqual(await page.locator('#sources strong').allTextContents(), principles);
  // Each practice stays readable while its sources are collapsed.
  const sections = page.locator('#sources > section');
  const headings = [...markdown.matchAll(/^## (.+)$/gm)].map((match) => match[1].trim());
  assert.deepEqual(await sections.locator('h2').allInnerTexts(), headings);
  for (const section of await sections.all()) {
    const practice = section.locator('p').first();
    assert.ok((await practice.isVisible()) && (await practice.innerText()).trim().length > 0);
    assert.equal(await section.locator('details a:visible').count(), 0);
  }
  assert.equal(await page.locator('#sources details[open]').count(), 0);
  const showLinks = page.locator('#sources summary').first();
  await showLinks.press('Enter');
  assert.equal(await page.locator('#sources details[open] a').count(), 2);
  await showLinks.press('Enter');
  await page.evaluate(() => window.scrollTo(0, 0));
  await screenshot('inspiration');
  await page.setViewportSize({ width: 375, height: 810 });
  await noOverflow();
  await screenshot('inspiration-mobile');
  await showLinks.press('Enter');
  await accessible('source disclosure');
  await page.setViewportSize({ width: 1440, height: 960 });
  assert.deepEqual(
    // Markdig may escape this unreserved URI character in the AI Hero link.
    await page.locator('#sources a').evaluateAll((links) => links.map((a) => a.href.replaceAll('%7E', '~'))),
    sources,
  );
  await noOverflow();
  await accessible('inspiration');
}

try {
  for (let retry = 0; retry < 100; retry++) {
    if (host.exitCode !== null) throw new Error('Smoke host exited before the browser could connect.');
    const response = await fetch(origin).catch(() => null);
    if (response?.ok) break;
    await delay(150);
  }
  const local = await fetch(origin);
  assert.equal(local.status, 200);
  assert.match(local.headers.get('content-security-policy'), /frame-ancestors 'none'/);
  assert.match(local.headers.get('cache-control'), /no-store/);
  assert.equal((await fetch(origin, { headers: { Origin: 'https://example.invalid' } })).status, 403);
  assert.equal(
    (
      await fetch(origin + '/register', {
        method: 'POST',
        headers: { Origin: 'https://example.invalid' },
      })
    ).status,
    403,
  );
  assert.equal((await fetch(origin + '/register', { method: 'POST' })).status, 400);
  // The Git fixture is local. Its tracking ref is never used as live proof.
  git('init', '-b', 'main');
  git('config', 'core.autocrlf', 'false');
  git('remote', 'add', 'origin', remote);
  await writeFile(
    join(home, 'library.test.mjs'),
    "import test from 'node:test'; import assert from 'node:assert/strict'; test('match title', () => assert.equal('BOOK'.toLowerCase(), 'book'));",
  );
  git('add', 'studioflow', 'library.test.mjs');
  git('commit', '-m', 'Seed two browser states');
  git('update-ref', 'refs/remotes/origin/main', 'HEAD');
  const channel = process.env.STUDIOFLOW_BROWSER || (process.platform === 'win32' ? 'msedge' : '');
  browser = await chromium.launch({ channel: channel || undefined, chromiumSandbox: true });
  const context = await browser.newContext({
    viewport: { width: 1440, height: 960 },
    reducedMotion: 'reduce',
  });
  await context.addInitScript(() => {
    document.addEventListener(
      'click',
      (event) => {
        const link = event.target.closest('a[href^="codex:"]');
        if (!link) return;
        event.preventDefault();
        if (event.isTrusted) window.draftClick = link.href;
      },
      true,
    );
  });
  page = await context.newPage();
  page.setDefaultTimeout(12500);
  page.on('pageerror', (err) => issues.push(err.message));
  page.on('response', (response) => {
    if (response.status() >= 400)
      issues.push(
        [
          response.status(),
          response.request().method(),
          response.request().resourceType(),
          response.url(),
        ].join(' '),
      );
  });
  await context.route('**/*', (route) => {
    const url = new URL(route.request().url());
    if (url.origin === origin && url.pathname !== '/never') return route.continue();
    issues.push('Unexpected navigation ' + url.origin + url.pathname);
    return route.abort();
  });
  if (process.argv.includes('--extended')) {
    // Retain the deeper fixture walkthrough for targeted troubleshooting.
    await checkBootstrap();
    await register();
    await checkManualWorkItems();
    await enableRunner();
    await checkProjectHome();
    await checkRunner();
    host.stdin.write('runner-allow-queue\n');
    await page.locator('[data-runner="Paused"]').waitFor();
    await checkRegistrationUpdate();
    await checkFeature();
    await checkDefaultChoices();
    const checkPreviousDraft = await checkWorkInCodex();
    host.stdin.write('runner-allow-queue\n');
    await page.locator('[data-runner="Paused"]').waitFor();
    await checkQueue();
    await checkPreviousDraft();
    await checkTicketOverride();
    await checkReviewerHold();
    host.stdin.write('runner-offline\n');
    await page.locator('[data-runner="Offline"]').waitFor();
    await projectSettings();
    await useControl('#toggle-runner-option');
    await checkAbout();
    await setFlag('unavailable', true);
    await register('tax-forms');
    await page.getByRole('link', { name: 'Browse Features' }).click();
    await page.locator('#empty-features').filter({ hasText: 'Can’t load' }).waitFor();
    await page.setViewportSize({ width: 375, height: 810 });
    await noOverflow();
    await checkNewFeature('tax-forms');
    await checkPreviousDraft(true);
    await setFlag('unavailable', false);
    await page.goto(origin + '/setup');
    await page.getByRole('button', { name: 'Register on this computer' }).click();
    await page.waitForURL(origin + '/projects/guided/setup');
    await checkIncomplete();
    await page.getByRole('link', { name: 'Features', exact: true }).click();
    await page.locator('#feature-list a[href$="/features/10"]').click();
    await page.getByRole('link', { name: 'Open Feature in Azure DevOps' }).waitFor();
    assert.doesNotMatch(await page.locator('main').innerText(), /Invalid checkpoint/);
    assert.equal(git('-C', join(work, 'guided'), 'status', '--porcelain'), '');
    await finishGuidedSetup();
    await page.goto(origin + '/setup');
    await page.getByRole('button', { name: 'Prepare setup for Codex' }).waitFor();
    await checkTeamSetup();
    await checkStandaloneQueue();
    await checkHandoffStatus();
    console.log(
      'Codex draft contract passed. Protected selection, Local link, copy fallback, offline runner, refresh, existing run and cross-project refusal.',
    );
    console.log(
      'New Feature passed. Project-only intake, keyboard, clipboard fallback, empty and offline boards.',
    );
  } else {
    await checkBootstrap();
    await register();
    await checkManualWorkItems();
    await page.goto(origin + '/projects/pilot/features/8');
    await checkContinueFeature();
    await chooseFeature();
    await step('5.2');
    await accessible('feature');
    await page.setViewportSize({ width: 375, height: 810 });
    await noOverflow();
    await page.locator('[id="open-PRD.md"]').focus();
    await page.keyboard.press('Enter');
    const preview = page.locator('[id="doc-PRD.md"] article');
    await preview.waitFor();
    assert.equal(await preview.locator('script, [href^="javascript:"]').count(), 0);
    const navigation = await page.evaluate(() => performance.timeOrigin);
    await replaceFixture(join(documents, 'PRD.md'), '# Editing a book\n\nLive preview from Git.');
    await preview.getByText('Live preview from Git.').waitFor();
    assert.equal(await page.evaluate(() => performance.timeOrigin), navigation);
    assert.equal(await page.evaluate(() => document.activeElement.id), 'summary-PRD.md');
  }
  assert.deepEqual(issues, []);
  console.log('Browser checks passed.');
} catch (error) {
  if (page && !page.isClosed()) {
    console.error(
      'Browser failed at ' + page.url(),
      await page
        .locator('main')
        .innerText({ timeout: 2000 })
        .catch(() => ''),
    );
    console.error(issues);
  }
  throw error;
} finally {
  await browser?.close();
  if (host.exitCode === null) host.kill();
  await closed;
  const actual = await realpath(work);
  if (dirname(actual) === tempRoot && basename(actual).startsWith('studio-flow-smoke-'))
    await rm(actual, {
      recursive: true,
      force: true,
      maxRetries: 3,
      retryDelay: 200,
    });
}
