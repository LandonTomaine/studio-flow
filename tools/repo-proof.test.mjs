import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import { sourceFiles } from './source-files.mjs';
import { lstatSync, mkdtempSync, readdirSync, readFileSync, rmdirSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, posix } from 'node:path';
import { test } from 'node:test';

const files = new Set(sourceFiles());
const read = (path) => readFileSync(path, 'utf8');

test('the setup skill links a worked delivery workflow with ordered exit gates', () => {
  const sample = 'docs/working/examples/bootstrap/book-desk/studioflow/workflow.md';
  const body = read(sample);
  const headings = Array.from(body.matchAll(/^\d+\. \*\*([^*]+)\.\*\*/gm), (match) => match[1]);
  assert.deepEqual(headings, [
    'Confirm the work',
    'Plan the change',
    'Build and demo',
    'Review your diff',
    'Open or update the PR',
    'Wait for checks or review',
    'Wait for merge',
  ]);
  assert.match(body, /\*\*Recover or block\.\*\*.*Stop on denial/);
  assert.match(body, /Checks, evidence and independent review match the current revision/);
  assert.match(body, /After merge and verification, a human decides when to move it to Validate/);
  assert.ok(read('.agents/skills/finish-setup/SKILL.md').includes(sample));
  assert.match(read('docs/working/setup-actions.md'), /Have Studio Flow check PR feedback/);
});

if (process.platform === 'win32') {
  test('the source launcher offers the pinned SDK and makes no download when declined', (t) => {
    const local = mkdtempSync(join(tmpdir(), 'Studio Flow source '));
    t.after(() => rmdirSync(local));
    const { SystemRoot, ComSpec } = process.env;
    const result = spawnSync(ComSpec, ['/d', '/s', '/c', '""Start Studio Flow.cmd" --background"'], {
      windowsHide: true,
      windowsVerbatimArguments: true,
      encoding: 'utf8',
      env: {
        SystemRoot,
        ComSpec,
        LOCALAPPDATA: local,
        PATH: join(SystemRoot, 'System32'),
        PROCESSOR_ARCHITECTURE: 'AMD64',
      },
      input: 'N',
      timeout: 5000,
    });
    assert.equal(result.status, 2, result.stderr);
    assert.ok(result.stdout.includes('SDK ' + JSON.parse(read('global.json')).sdk.version), result.stdout);
    assert.match(result.stdout, /Download and verify/);
    assert.match(result.stdout, /Then reopen Start Studio Flow\.cmd\./);
    assert.deepEqual(readdirSync(local), []);
  });
}

// High-confidence signatures only. Never send, validate remotely or print a suspected value.
function inspect(path, body) {
  const marker =
    /-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----|\b(?:gh[pousr]_[A-Za-z0-9]{36,}|github_pat_[\w]{60,}|sk-(?:proj-)?[\w-]{40,}|AKIA[A-Z0-9]{16})\b|https:\/\/[^/\s:@]+:[^/\s@]+@/;
  return body
    .split('\n')
    .flatMap((line, i) =>
      marker.test(line)
        ? [
            '[SFSEC001] ' +
              path +
              ':' +
              (i + 1) +
              ' · Possible credential. Remove it, use local sign-in and rotate any exposed key. See docs/quality.md.',
          ]
        : [],
    );
}

test('SFSEC001 reports the location and remedy without echoing the match', () => {
  const example = 'ghp_' + 'X'.repeat(36);
  const [problem] = inspect('example.env', 'first line\n' + example);
  assert.match(problem, /example.env:2 .*Remove it/);
  assert.equal(problem.includes(example), false);
  assert.equal(inspect('url', ['https://', 'fixture:EXAMPLE', '@example.com'].join('')).length, 1);
  assert.equal(inspect('key', ['-----BEGIN', 'PRIVATE KEY-----'].join(' ')).length, 1);
  assert.deepEqual(inspect('code', 'Read a local key from a credential store.'), []);
});

test('tracked text contains no recognized credential markers', () => {
  const issues = [];
  for (const path of files) {
    if (!lstatSync(path).isFile()) continue;
    const body = readFileSync(path);
    if (!body.includes(0)) issues.push(...inspect(path, body.toString('utf8')));
  }
  assert.deepEqual(issues, []);
});

function evidence(markdown) {
  const issues = [];
  for (const [, label, path] of markdown.matchAll(
    /\[([^\]\n]+)\]\(\.\.\/((?:tests\/[^)]+\.cs|tools\/browser\.mjs))\)/g,
  )) {
    const source = files.has(path) ? read(path) : '';
    for (const [, method] of label.matchAll(/`([A-Za-z]\w*)`/g)) {
      if (method.includes('_Should') || path.endsWith('.mjs')) {
        if (!new RegExp('\\b' + method + '\\s*\\(').test(source)) {
          issues.push(
            '[SFDOC001] docs/acceptance.md · ' +
              method +
              ' missing in ' +
              path +
              '. Link the current test and review its assertions.',
          );
        }
      }
    }
  }
  return issues;
}

test('acceptance links name real tests and report a renamed test', () => {
  const missing = evidence(
    '[`Old_ShouldFail_WhenRenamed`](../tests/StudioFlow.Tests/Architecture/TestNames.cs)',
  );
  assert.equal(missing.length, 1);
  assert.match(missing[0], /Old_ShouldFail_WhenRenamed.*Link the current test/);
  const acceptance = read('docs/acceptance.md');
  assert.deepEqual(evidence(acceptance), []);
  const records = acceptance.split('\n').filter((row) => /^\| (ADR|BDR) \d+/.test(row));
  const decisionPaths = [...files].filter((file) =>
    /^docs\/(architecture|product)\/decisions\/(adr|bdr)-\d+-.*\.md$/.test(file),
  );
  const coveredIds = records.map((row) => row.match(/^\| ((?:ADR|BDR) \d+)/)[1]).sort();
  const indexedIds = decisionPaths
    .map((file) =>
      file
        .match(/(adr|bdr)-(\d+)-/i)
        .slice(1)
        .join(' ')
        .toUpperCase(),
    )
    .sort();
  assert.deepEqual(coveredIds, indexedIds);
  for (const record of records) assert.match(record, /_Should\w+_When\w+`\]\(\.\.\/tests\//);
});

test('guidance links resolve to tracked files and local headings', () => {
  const issues = [];
  for (const file of files) {
    if (
      !file.endsWith('.md') ||
      !/^(?:README|AGENTS|CONTRIBUTING|SECURITY|THIRD_PARTY_NOTICES|tools\/README|docs\/|\.agents\/skills\/|plugins\/)/.test(
        file,
      )
    )
      continue;
    const text = read(file).replace(/```[^]*?```/g, '');
    for (const [, link] of text.matchAll(/\]\(([^)\s]+)\)/g)) {
      if (/^(?:https?|codex):/i.test(link)) continue;
      const [relative, anchor] = link.split('#');
      const path = relative ? posix.join(posix.dirname(file), relative) : file;
      const fileOrFolder =
        files.has(path) || [...files].some((key) => key.startsWith(path.replace(/\/$/, '') + '/'));
      if (
        !fileOrFolder ||
        (anchor &&
          !read(path)
            .split('\n')
            .some(
              (line) =>
                line.startsWith('#') &&
                line
                  .replace(/^#+\s+/, '')
                  .toLowerCase()
                  .trim()
                  .replace(/[^\p{L}\d _-]/gu, '')
                  .replaceAll(' ', '-') === anchor,
            ))
      ) {
        issues.push('[SFDOC002] ' + file + ' · Fix ' + link + ' to match the tracked file and heading.');
      }
    }
  }
  assert.deepEqual(issues, []);
});

// These identify public Azure APIs, never a customer directory, board or project.
// All fixed example IDs use a single repeated hex digit. Live-like tests use new GUIDs.
const publicIds = new Map([
  ['src/StudioFlow.Infrastructure/Azure/AzureCli.cs', '499b84ac-1321-427f-aa17-267ca6975798'],
  ['src/StudioFlow.Infrastructure/Azure/BuildPolicies.cs', '0609b952-1397-4640-95ec-e00a01b2c241'],
  ['tests/StudioFlow.Tests/Projects/BuildPoliciesTests.cs', '0609b952-1397-4640-95ec-e00a01b2c241'],
  ['src/StudioFlow.Infrastructure/Git/PublicationIdentity.cs', '2e9eb7ed-3c0a-47d4-87c1-0ffdd275fd87'],
]);

function privateReference(file, line) {
  if (/(?:[a-z]:[\\/]+Users[\\/]+|\/(?:home|Users)\/)[^\\/\s]+[\\/]/i.test(line)) return true;
  if (/dev\.azure\.com\/(?!example(?:\/|\b))[\w-]+|[\w-]+\.onmicrosoft\.com/i.test(line)) return true;
  if (
    /\b[\w.+-]+@(?!example\.(?:invalid|com|org|net)\b)[\w-]+(?:\.[\w-]+)+\b/i.test(line) &&
    !file.endsWith('.cshtml') &&
    !line.includes('git@ssh.dev.azure.com:')
  )
    return true;
  for (const [id] of line.matchAll(/[a-f\d]{8}(?:-[a-f\d]{4}){3}-[a-f\d]{12}/gi)) {
    if (publicIds.get(file) === id || new Set(id.replaceAll('-', '')).size === 1) continue;
    if (file === 'tools/repo-proof.test.mjs' && [...publicIds.values()].includes(id)) continue;
    return true;
  }
  return false;
}

test('SFSEC002 detects machine paths, private directories and non-example IDs without logging values', () => {
  for (const sample of [
    ['C:', 'Users', 'sample', 'repo'].join('\\'),
    ['https://dev.azure.com', 'sample-team', 'board'].join('/'),
    ['fixture', 'demo.invalid'].join('@'),
    ['12345678', '1234', '1234', '1234', '123456789012'].join('-'),
  ])
    assert.equal(privateReference('sample.md', sample), true);
  assert.equal(privateReference('example.md', 'https://dev.azure.com/example/proof'), false);
  for (const [path, value] of publicIds) {
    assert.equal(privateReference(path, value), false);
    assert.equal(privateReference('sample.md', value), true);
  }
});

test('SFSEC002 source is reviewed and contains no private profile, address or project references', () => {
  const screenshots = new Map(Object.entries(JSON.parse(read('tools/reviewed-screenshots.json'))));
  for (const [path, hash] of screenshots) {
    assert.match(path, /^docs\/screenshots\/[a-z0-9-]+\.png$/);
    assert.match(hash, /^[a-f0-9]{64}$/);
    assert.ok(files.has(path), '[SFSEC002] Missing reviewed screenshot: ' + path);
  }
  const issues = [];
  for (const file of files) {
    const data = readFileSync(file);
    if (screenshots.has(file)) {
      const hash = createHash('sha256').update(data).digest('hex');
      if (hash !== screenshots.get(file))
        issues.push('[SFSEC002] Review the screenshot contents and update its checked hash: ' + file);
      continue;
    }
    if (data.includes(0) || !Buffer.from(data.toString('utf8')).equals(data)) {
      issues.push('[SFSEC002] ' + file + ' must be UTF-8 text. Review any binary asset separately.');
      continue;
    }
    for (const [i, line] of data.toString('utf8').split('\n').entries())
      if (privateReference(file, line))
        issues.push(
          '[SFSEC002] ' + file + ':' + (i + 1) + ' Replace identifying data with a synthetic example.',
        );
  }
  assert.deepEqual(issues, []);
});
