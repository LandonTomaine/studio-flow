import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { readFileSync, readdirSync, statSync } from 'node:fs';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

const example = new URL('../docs/working/examples/bootstrap/', import.meta.url);
const desk = new URL('book-desk/', example);

function read(relative, root = example) {
  return readFileSync(new URL(relative, root), 'utf8');
}

function docsUnder(prefix = '') {
  return readdirSync(new URL(prefix, example), { withFileTypes: true }).flatMap((entry) => {
    const path = prefix + entry.name;
    if (entry.isFile() && entry.name.endsWith('.md')) return [path];
    if (entry.isDirectory() && !['bin', 'obj', 'TestResults'].includes(entry.name)) {
      return docsUnder(path + '/');
    }
    return [];
  });
}

test('Example_ShouldResolveEveryRepoLink_WhenFollowingTheGuides', () => {
  const files = docsUnder();
  assert.ok(files.includes('book-desk-lending/docs/architecture/decisions/001-loan-history.md'));
  for (const file of files) {
    for (const [, link] of read(file).matchAll(/\]\(([^)]+)\)/g)) {
      const url = new URL(link, new URL(file, example));
      assert.ok(url.href.startsWith(example.href), `${file}: ${link} leaves the example`);
      assert.ok(statSync(url).isFile(), `${file}: ${link} doesn't resolve to a file`);
    }
  }
});

test('Example_ShouldRunDocumentedChecks_WhenFollowingTheReadmeAndMap', () => {
  const map = JSON.parse(read('project-map.example.json'));
  const [target] = map.targets;
  assert.equal(map.schema, 1);
  assert.equal(map.homeRemote, target.remote);
  assert.equal(map.trunk, target.branch);
  assert.equal(new URL(target.remote).pathname.split('/')[1], 'example');
  assert.equal(target.validate, 'node --test');
  assert.equal(target.delivery.full, target.validate);
  assert.ok(statSync(new URL(target.workflow, desk)).isFile());
  const env = { ...process.env };
  delete env.NODE_TEST_CONTEXT;
  const opts = { cwd: fileURLToPath(desk), encoding: 'utf8', timeout: 10000, env };
  assert.equal(
    execFileSync(process.execPath, ['src/desk.mjs', '--available', '--find', 'ocean'], opts).trim(),
    'Ocean Atlas (1)',
  );
  assert.match(execFileSync(process.execPath, ['--test', '--test-reporter=tap'], opts), /^# pass [1-9]\d*$/m);
});

test('Example_ShouldPointToRealCommands_WhenUsingTheLendingMap', () => {
  const map = JSON.parse(read('project-map-lending.example.json'));
  const [target] = map.targets;
  const lending = new URL('book-desk-lending/', example);
  const readme = read('README.md', lending);
  assert.ok(readme.includes(target.validate));
  assert.ok(readme.includes(target.delivery.full));
  assert.ok(statSync(new URL(target.workflow, lending)).isFile());
  assert.equal(new URL(map.homeRemote).pathname.split('/')[1], 'example');
});

test('Example_ShouldKeepTeamConventionsOutOfTheTicketWorkflow_WhenFollowingTheExample', () => {
  const workflow = read('studioflow/workflow.md', desk);
  const gitGuide = read('docs/development/branching-and-commits.md', desk);
  assert.match(workflow, /\.\.\/docs\/development\/branching-and-commits\.md/);
  assert.match(gitGuide, /#ticketnumber - short description/);
  assert.doesNotMatch(workflow, /#ticketnumber/);
});

test('Bootstrap_ShouldUseUnmodifiedUpstreamGrillMe_WhenLoadingTheInterview', () => {
  const working = new URL('../docs/working/', import.meta.url);
  const guide = read('setup-actions.md', working);
  const vendor = new URL('vendor/', working);
  // mattpocock/skills at dc4eb4d7e5e8c7a6720fb10d7823984ad11b49bf.
  const hashes = {
    'grill-me.md': 'caaf8b8de1684f96e26b28f3c29189db5c89cce4b73e1c93d86164f66ef88637',
    'grilling.md': 'f0596f6b01bf15857a2f237f1243cb70e38663d6bf44f13955c83fb0263ca5bb',
    'matt-pocock-skills-LICENSE.txt': '0e7ac423bf2c6e223b7c5b156f8cf72da49d748e56a1641402c31f22ad07dbb5',
  };
  for (const [file, hash] of Object.entries(hashes)) {
    assert.equal(
      createHash('sha256')
        .update(readFileSync(new URL(file, vendor)))
        .digest('hex'),
      hash,
      file,
    );
  }
  assert.ok(guide.includes('(vendor/grill-me.md)'));
  assert.ok(guide.includes('(vendor/grilling.md)'));
  assert.match(
    read('setup-context.md', new URL('../docs/working/', import.meta.url)),
    /\(setup-actions\.md#how-to-grill\)/,
  );
});

test('Bootstrap_ShouldCheckAgentDiscovery_WhenTheReadmeAlreadyWorks', () => {
  const step = read('setup-context.md', new URL('../docs/working/', import.meta.url));
  assert.match(step, /fresh agent finds the docs[\s\S]+AGENTS\.md[\s\S]+no changes/i);
  assert.match(step, /A yes to an interview answer or a file list is not approval/);
  for (const repo of ['book-desk', 'book-desk-lending']) {
    const root = new URL(repo + '/', example);
    assert.match(read('AGENTS.md', root), /\(docs\/README\.md\)/);
    assert.match(read('docs/README.md', root), /product\//);
    assert.match(read('docs/README.md', root), /development\//);
  }
});

test('Bootstrap_ShouldKeepAnIncompleteDocsInterviewAtStepTwo', () => {
  const step = read('setup-context.md', new URL('../docs/working/', import.meta.url));
  assert.match(
    step,
    /open the \[Lending index\]\(examples\/bootstrap\/book-desk-lending\/docs\/README\.md\)/,
  );
  assert.deepEqual(
    [...step.matchAll(/^\| \*\*([^*]+)\*\*/gm)].map(([, name]) => name),
    ['Run and onboard', 'Product and shared language', 'Architecture', 'Development', 'Testing'],
  );
  assert.match(step, /A row with a material unanswered question stays open/);
  assert.match(
    step,
    /When all rows are settled, draft the actual Markdown[\s\S]+wait for explicit approval of the actual drafts[\s\S]+context-drafts\/KEY\.md/,
  );
  assert.match(step, /a prior proposal is background, not approval/);
});

test('Bootstrap_ShouldCheckDocRoutesAndSeparateBaselineFromTicketEvidence', () => {
  const guide = read('setup-actions.md', new URL('../docs/working/', import.meta.url));
  const context = read('setup-context.md', new URL('../docs/working/', import.meta.url));
  assert.match(context, /Don.t add .*backlog docs/);
  assert.match(context, /file links and heading anchors/);
  assert.match(context, /start the app from what.s needed to sign in/);
  assert.match(guide, /without a ticket, changed-file scope, or delivery receipt/);
  assert.match(guide, /passed, failed, or did not run/);
});
