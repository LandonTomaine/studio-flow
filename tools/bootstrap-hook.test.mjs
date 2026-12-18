import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

const tool = fileURLToPath(new URL('./bootstrap-hook.mjs', import.meta.url));
const example = new URL('../docs/working/examples/bootstrap/project-map.example.json', import.meta.url);
const target = JSON.parse(readFileSync(example, 'utf8')).targets.find((entry) => entry.name === 'app');
const remote = target.remote;

function checkout(t) {
  const cwd = mkdtempSync(join(tmpdir(), 'studio-flow-hook-'));
  t.after(() => rmSync(cwd, { recursive: true, force: true }));
  const options = {
    cwd,
    encoding: 'utf8',
    windowsHide: true,
    env: { ...process.env, GIT_CONFIG_NOSYSTEM: '1', GIT_CONFIG_GLOBAL: join(cwd, 'empty-config') },
  };
  // Run the child as a fresh test process. Node suppresses nested --test
  // discovery when its parent's worker context is inherited.
  delete options.env.NODE_TEST_CONTEXT;
  const git = (...args) => execFileSync('git', args, options);
  git('init', '--quiet');
  git('remote', 'add', 'origin', remote);
  const invoke = (...args) => spawnSync(process.execPath, [tool, 'map.json', 'app', ...args], options);
  const write = (file, contents) => writeFileSync(join(cwd, file), contents);
  const hook = join(cwd, '.git/hooks/pre-push');
  write('map.json', JSON.stringify({ targets: [target] }));
  write('package.json', JSON.stringify({ scripts: { litmus: target.validate } }));
  write('azure-pipelines.yml', 'trigger: none');
  write('proof.test.mjs', "import test from 'node:test'; test('behavior', () => {});");
  git('add', 'package.json', 'azure-pipelines.yml', 'proof.test.mjs');
  return { invoke, git, write, hook, options };
}

test('discovery changes nothing and approved local hook runs the example command for pass and failure', (t) => {
  const { invoke, git, write, hook, options } = checkout(t);
  const before = git('config', '--local', '--list');
  const inspect = invoke();
  assert.equal(inspect.status, 0, inspect.stderr);
  assert.match(inspect.stdout, /azure-pipelines.yml/);
  assert.match(inspect.stdout, /litmus/);
  assert.equal(existsSync(hook), false);
  const result = invoke('--install', 'node --test');
  assert.equal(result.status, 0, result.stderr);
  assert.match(readFileSync(hook, 'utf8'), /^node --test <\/dev\/null >&2 && exit 0$/m);
  assert.equal(git('config', '--local', '--list'), before);
  write(
    'proof.test.mjs',
    "import test from 'node:test'; test('behavior', () => { throw Error('intentional'); });",
  );
  const failure = spawnSync('git', ['hook', 'run', 'pre-push'], options);
  assert.notEqual(failure.status, 0, failure.stdout + failure.stderr);
  assert.match(failure.stdout + failure.stderr, /intentional/);
  assert.notEqual(invoke('--install', 'node --test').status, 0);
  assert.match(readFileSync(hook, 'utf8'), /^node --test <\/dev\/null >&2 && exit 0$/m);
});

test('refuses an existing hooks path and a mismatched checkout without edits', (t) => {
  const { invoke, git, hook } = checkout(t);
  git('config', '--local', 'core.hooksPath', 'already-wired');
  assert.notEqual(invoke('--install', 'node --test').status, 0);
  assert.equal(git('config', '--local', '--get', 'core.hooksPath').trim(), 'already-wired');
  git('remote', 'set-url', 'origin', remote + '-other');
  assert.match(invoke('--install', 'node --test').stderr, /exact origin/);
  assert.equal(existsSync(hook), false);
});

test('rejects a subdirectory and a separate Git directory even with the expected origin', (t) => {
  const { invoke, git, hook, options } = checkout(t);
  const root = options.cwd;
  options.cwd = join(root, 'child');
  mkdirSync(options.cwd);
  assert.match(invoke().stderr, /checkout root/);
  options.cwd = root;
  const separate = join(root, 'separate.git');
  git('init', '--quiet', '--separate-git-dir', separate);
  assert.match(invoke('--install', 'node --test').stderr, /main checkout/);
  assert.equal(existsSync(join(separate, 'hooks/pre-push')), false);
  assert.equal(existsSync(hook), false);
});

test('a printed stand-in is not a fast test command', (t) => {
  const { invoke, write, hook } = checkout(t);
  const target = { name: 'app', remote, validate: 'echo Studio Flow tests: 7' };
  write('map.json', JSON.stringify({ targets: [target] }));
  assert.notEqual(invoke('--install', target.validate).status, 0);
  assert.equal(existsSync(hook), false);
});

test('failed and empty installation proofs leave no new hook', (t) => {
  const { invoke, write, hook } = checkout(t);
  write('proof.test.mjs', "throw Error('intentional');");
  assert.notEqual(invoke('--install', 'node --test').status, 0);
  assert.equal(existsSync(hook), false);
  write('proof.test.mjs', "import test from 'node:test'; test.skip('skipped',()=>{});");
  assert.notEqual(invoke('--install', 'node --test').status, 0);
  assert.equal(existsSync(hook), false);
});

test('pre-push catches an actionable failure on a real local push and only prints the fix', (t) => {
  const { invoke, git, write, hook, options } = checkout(t);
  mkdirSync(join(options.cwd, 'src/web'), { recursive: true });
  write('src/web/adapter.js', 'import { stock } from "../core.js";');
  const good = 'export const stock = 1;\n';
  write('src/core.js', good);
  write(
    'proof.test.mjs',
    `import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
const source = readFileSync('src/core.js', 'utf8');
test('dependency direction', () => assert.equal(source.includes('./web/'), false,
  'ARCH01 src/core.js: Core must not import Web. Move the adapter into Web. See src/web/adapter.js.'));
test('no trailing spaces', () => assert.doesNotMatch(source,/ +$/m,'STYLE01 src/core.js: remove trailing spaces.'));
`,
  );
  write(
    'trim.mjs',
    "import fs from 'node:fs'; const file='src/core.js';fs.writeFileSync(file, fs.readFileSync(file,'utf8').replace(/ +$/gm,''));",
  );
  const bare = join(options.cwd, '.git', 'local-proof.git');
  git('init', '--bare', '--quiet', bare);
  const commit = () => {
    git('add', 'proof.test.mjs', 'src', 'trim.mjs');
    git(
      '-c',
      'user.name=Fixture',
      '-c',
      'user.email=test@example.invalid',
      'commit',
      '--quiet',
      '-m',
      'Example',
    );
  };
  const push = () => spawnSync('git', ['push', bare, 'HEAD:refs/heads/main'], options);
  const remoteHead = () => git('--git-dir=' + bare, 'rev-parse', 'refs/heads/main').trim();
  const install = invoke('--install', 'node --test', 'node trim.mjs');
  assert.equal(install.status, 0, install.stderr);
  assert.equal(existsSync(hook), true);
  commit();
  assert.equal(push().status, 0);
  const baseline = remoteHead();
  const bad = "import { view } from './web/adapter.js';  \n";
  write('src/core.js', bad);
  commit();
  const failed = push();
  assert.notEqual(failed.status, 0);
  assert.match(failed.stderr, /ARCH01 src\/core\.js: Core must not import Web\. Move the adapter into Web\./);
  assert.match(failed.stderr, /STYLE01 src\/core\.js/);
  assert.match(failed.stderr, /Suggested fix: node trim.mjs.+Run node --test and retry git push/);
  assert.equal(readFileSync(join(options.cwd, 'src/core.js'), 'utf8'), bad);
  assert.equal(remoteHead(), baseline);
  assert.equal(git('rev-parse', 'HEAD^').trim(), baseline);
  write('src/core.js', good);
  commit();
  assert.equal(push().status, 0);
  assert.equal(remoteHead(), git('rev-parse', 'HEAD').trim());
});

test('keep old hooks, reject changed commands and never infer a new installation', (t) => {
  const { invoke, write, hook, options } = checkout(t);
  assert.notEqual(invoke('--install', 'npm test').status, 0);
  assert.notEqual(invoke('--install').status, 0);
  assert.notEqual(invoke('--install', 'node --test', 'echo injected && true').status, 0);
  const original = '#!/bin/sh\nexit 0\n';
  write('.git/hooks/pre-commit', original);
  assert.match(invoke().stdout, /pre-commit/);
  assert.notEqual(invoke('--install', 'node --test').status, 0);
  assert.equal(readFileSync(join(options.cwd, '.git/hooks/pre-commit'), 'utf8'), original);
  assert.equal(existsSync(hook), false);
});
