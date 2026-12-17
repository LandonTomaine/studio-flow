import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { mkdtempSync, rmSync } from 'node:fs';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { testAssemblies, testCount } from './test-receipts.mjs';

const cwd = fileURLToPath(new URL('../', import.meta.url));
if (Number(process.versions.node.split('.')[0]) < 24) throw new Error('Use Node 24 or higher.');

function run(...args) {
  execute(process.env, ...args);
}

function execute(env, executable, ...args) {
  console.log('\n> ' + [executable, ...args].join(' '));
  const result = spawnSync(executable, args, { cwd, env, windowsHide: true, stdio: 'inherit' });
  if (result.error) throw result.error;
  if (result.status !== 0) throw new Error('Command failed. Fix the reported cause. See docs/quality.md.');
}

function npm(...args) {
  if (process.env.npm_execpath) run(process.execPath, process.env.npm_execpath, ...args);
  else if (process.platform === 'win32') run('cmd.exe', '/d', '/c', 'npm.cmd', ...args);
  else run('npm', ...args);
}

// Restore performs a transitive NuGet audit with warnings treated as errors.
const solution = 'StudioFlow.slnx';
const example = 'docs/working/examples/bootstrap/book-desk-lending/test/BookDesk.Tests';
for (const project of [solution, example])
  run('dotnet', 'restore', project, '--locked-mode', '--force', '-warnaserror');
npm('ci', '--ignore-scripts', '--no-fund', '--no-audit');
npm('audit', '--audit-level=moderate');
run('dotnet', 'format', solution, '--no-restore', '--verify-no-changes');
npm('run', 'quality:check');
npm('run', 'format:check');
npm('run', 'lint');
run('dotnet', 'build', solution, '--no-restore', '--configuration', 'Release', '-warnaserror');
run(process.execPath, '--test', 'tools/*.test.mjs');
const assemblies = testAssemblies(solution, cwd);
const results = mkdtempSync(join(tmpdir(), 'studio-flow-tests-'));
try {
  execute(
    { ...process.env, STUDIOFLOW_TEST_ASSEMBLIES: JSON.stringify(assemblies) },
    'dotnet',
    'test',
    solution,
    '--configuration',
    'Release',
    '--no-build',
    '--logger',
    'trx',
    '--results-directory',
    results,
    '--',
    'RunConfiguration.TreatNoTestsAsError=true',
  );
  console.log('Studio Flow tests: ' + testCount(results, assemblies));
} finally {
  rmSync(results, { recursive: true, force: true });
}
run(
  'dotnet',
  'test',
  example,
  '--configuration',
  'Release',
  '--no-restore',
  '--',
  'RunConfiguration.TreatNoTestsAsError=true',
);
npm('run', 'smoke');
console.log('\nStudio Flow validation passed.');
