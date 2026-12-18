import { test } from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, realpathSync, rmSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { testAssemblies, testCount } from './test-receipts.mjs';

test('the SDK supplies every Release test assembly, even with a nonstandard name or imported test flag', (t) => {
  const dir = realpathSync.native(mkdtempSync(join(tmpdir(), 'studio-flow-discovery-')));
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  const write = (file, content) => writeFileSync(join(dir, file), content);
  write(
    'Test.props',
    '<Project><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup></Project>',
  );
  const names = ['App.Tests', 'Later', 'Host.Tests'];
  for (const name of names) {
    const imported = name === 'Host.Tests' ? '' : '<Import Project="Test.props" />';
    write(
      name + '.csproj',
      '<Project>' +
        imported +
        '<PropertyGroup><TargetPath>$(MSBuildProjectDirectory)/$(Configuration)/' +
        name +
        '.dll</TargetPath></PropertyGroup></Project>',
    );
  }
  write(
    'Probe.slnx',
    '<Solution>' + names.map((name) => '<Project Path="' + name + '.csproj" />').join('') + '</Solution>',
  );
  const paths = testAssemblies('Probe.slnx', dir);
  assert.deepEqual(
    paths.map((path) => join(path)).sort(),
    ['App.Tests', 'Later'].map((name) => join(dir, 'Release', name + '.dll')),
  );
});

test('fresh results require a distinct positive receipt for every expected assembly', (t) => {
  const dir = mkdtempSync(join(tmpdir(), 'studio-flow-results-'));
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  const app = join(dir, 'App.dll');
  const later = join(dir, 'Later.dll');
  const count = () => testCount(dir, [app, later]);
  const add = (file, assembly, passed, failed) =>
    writeFileSync(
      join(dir, file),
      '<TestMethod codeBase="' +
        assembly +
        '" /><ResultSummary outcome="Completed"><Counters passed="' +
        passed +
        '" failed="' +
        failed +
        '" /></ResultSummary>',
    );
  assert.throws(count, /SFTEST002/);
  add('first.trx', app, 3, 0);
  assert.throws(count, /Missing TRX receipt.*later.dll/i);
  add('second.trx', app, 2, 0);
  assert.throws(count, /distinct solution test assembly/);
  add('second.trx', join(dir, 'outside', 'Later.dll'), 2, 0);
  assert.throws(count, /distinct solution test assembly/);
  add('second.trx', later, 0, 0);
  assert.throws(count, /second.trx/);
  add('second.trx', later, 1, 1);
  assert.throws(count, /second.trx/);
  add('second.trx', later, 2, 0);
  assert.equal(count(), 5);
});
