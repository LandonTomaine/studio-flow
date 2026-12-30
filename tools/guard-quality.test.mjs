import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { copyFileSync, mkdtempSync, rmSync, unlinkSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { audit, inspect } from './guard-quality.mjs';

test('added suppressions identify file, line, construct and remediation', () => {
  for (const [file, text] of [
    ['a.cs', '#pragma warning disable CS8600'],
    ['b.cs', '[assembly: SuppressMessage("Style", "IDE0055")]'],
    ['p.csproj', '<NoWarn>CS8600</NoWarn>'],
    ['p.csproj', '<WarningsNotAsErrors>CS8600</WarningsNotAsErrors>'],
    ['p.csproj', '<TreatWarningsAsErrors>false</TreatWarningsAsErrors>'],
    ['a.js', '// eslint-disable-next-line no-eval'],
    ['a.css', '/* stylelint-disable */'],
    ['a.js', '// prettier-ignore'],
    ['a.js', 'x=1/*eslint-disable*/'],
    ['p.csproj', '<AnalysisLevel>none</AnalysisLevel>'],
    ['p.csproj', '<Compile Remove="Folder/*.cs"/>'],
    ['tools/validate.mjs', "run('dotnet', 'build', '-p:NoWarn=CS0117')"],
    ['package.json', '"lint":"eslint --max-warnings 20"'],
    ['package.json', '"lint":"eslint --ignore-pattern foo.js"'],
    ['a.js', '/* eslint no-eval: "off" */'],
  ]) {
    const [issue] = inspect(file, [{ number: 42, text }]);
    assert.ok(issue?.includes('[SFQ001] ' + file + ':42'), text);
    assert.match(issue, /Fix the underlying diagnostic.*docs\/quality.md/);
  }
  assert.deepEqual(inspect('guard.mjs', [{ number: 2, text: 'const match = /SuppressMessage(/;' }]), []);
  assert.deepEqual(
    inspect('guard.test.mjs', [{ number: 3, text: "const sample = '/* eslint no-eval: off */';" }]),
    [],
  );
  assert.deepEqual(
    inspect('examples.mjs', [{ number: 5, text: "const sample = 'x=1/*eslint-disable*/';" }]),
    [],
  );
  assert.deepEqual(inspect('Example.cs', [{ number: 1, text: 'return value;' }]), []);
});

test('changed levels and multiline skips identify the new line and give a specific fix', () => {
  for (const attribute of ['Fact', 'Xunit.TheoryAttribute']) {
    const content = '[ ' + attribute + '(\n  DisplayName = "example",\n  Skip = "slow")]\n';
    const [issue] = inspect('Case.cs', [{ number: 3, text: '  Skip = "slow")]' }], true, content);
    assert.match(issue, /SFQ001.*Case.cs:3.*Skip.*Fix the failing test.*docs\/quality.md/);
    assert.deepEqual(
      inspect('Case.cs', [{ number: 2, text: '  DisplayName = "example",' }], true, content),
      [],
    );
  }
  assert.deepEqual(inspect('Case.cs', [{ number: 4, text: 'var Skip = true;' }]), []);
  for (const [field, level] of [
    ['WarningLevel', '1'],
    ['AnalysisLevel', '5.0'],
    ['AnalysisLevel', '8.0-recommended'],
  ]) {
    const content = '<' + field + '>\n' + level + '\n</' + field + '>';
    const [issue] = inspect('Small.csproj', [{ number: 2, text: level }], true, content);
    assert.match(issue, /SFQ001.*Small.csproj:2.*level.*docs\/quality.md/);
  }
});

test('Git comparison ignores existing exceptions but catches downgrades and untracked code', (t) => {
  const cwd = mkdtempSync(join(tmpdir(), 'studio-flow-quality-'));
  t.after(() => rmSync(cwd, { recursive: true, force: true }));
  const git = (...args) =>
    execFileSync(
      'git',
      [
        '-c',
        'user.name=Studio Flow test',
        '-c',
        'user.email=test@example.invalid',
        '-c',
        'commit.gpgSign=false',
        ...args,
      ],
      {
        cwd,
        windowsHide: true,
        encoding: 'utf8',
        env: { ...process.env, GIT_CONFIG_NOSYSTEM: '1', GIT_CONFIG_GLOBAL: join(cwd, 'no-global') },
      },
    );
  const write = (name, body) => writeFileSync(join(cwd, name), body);
  git('init', '-q');
  const old = '#pragma warning disable CS1234\n';
  write('Example.cs', old);
  const project = (n) => '<WarningLevel>' + n + '</WarningLevel>\n<AnalysisLevel>latest</AnalysisLevel>\n';
  const lint = (command) => write('package.json', JSON.stringify({ scripts: { lint: command } }));
  write('App.csproj', project(4));
  write('Cases.cs', '[Fact(\n  DisplayName = "original")]\n');
  lint('eslint src tools && stylelint src/**/*.css');
  write('.editorconfig', 'dotnet_diagnostic.CA1000.severity = error\n');
  write('eslint.config.js', "export default [{ ignores:['legacy.js'] }];\n");
  git('add', '.');
  git('commit', '-qm', 'Approved baseline');
  const base = git('rev-parse', 'HEAD').trim();
  // Even a clean comparison tree is unsafe if both flags predate the approved rule.
  assert.equal(audit(base, cwd).filter((issue) => issue.includes('must reject warnings')).length, 2);
  for (const removed of ['eslint', 'stylelint']) {
    const strict = 'eslint --max-warnings 0 src tools && stylelint --max-warnings 0 src/**/*.css';
    lint(strict.replace(removed + ' --max-warnings 0', removed));
    const issues = audit(base, cwd);
    assert.equal(issues.length, 1);
    assert.ok(issues[0].includes(removed + ' must reject warnings'));
    assert.match(issues[0], /SFQ002.*package\.json.*Restore --max-warnings 0.*docs\/quality.md/);
  }
  write('Example.cs', old + 'class Added {}\n');
  write('App.csproj', project(4) + '<Other>1</Other>\n');
  lint('eslint --max-warnings 0 src tools && stylelint --max-warnings 0 src/**/*.css');
  assert.deepEqual(audit(base, cwd), []);
  write('App.csproj', project(5));
  assert.deepEqual(audit(base, cwd), []);
  write('App.csproj', project(1).replace('latest', '5.0'));
  write('Cases.cs', '[Fact(\n  Skip = "hidden",\n  DisplayName = "original")]\n');
  lint('eslint src/one.js && stylelint src/**/*.css');
  write('.editorconfig', 'dotnet_diagnostic.CA1000.severity = silent\n');
  write('eslint.config.js', "export default [{ ignores:['legacy.js', 'new.js'] }];\n");
  write('New.cs', old);
  git('add', '.editorconfig');
  const findings = audit(base, cwd).join('\n');
  assert.match(findings, /SFQ002.*\.editorconfig/);
  assert.match(findings, /SFQ002.*eslint\.config\.js/);
  assert.match(findings, /SFQ001.*New\.cs/);
  assert.match(findings, /SFQ001.*Cases\.cs:2.*Fact Skip/);
  assert.match(findings, /SFQ001.*App\.csproj.*WarningLevel 1/);
  assert.match(findings, /SFQ001.*App\.csproj.*AnalysisLevel 5\.0/);
  assert.match(findings, /SFQ002.*package\.json.*scripts\.lint.*Restore.*globs/);
  assert.doesNotMatch(findings, /Example\.cs/);
  write('package.json', '{"scripts":{}}');
  assert.match(audit(base, cwd).join('\n'), /SFQ002.*package\.json.*scripts\.lint/);
});

test('Quality_ShouldRejectWeakerChecks_WhenValidatingAHistoryFreeSnapshot', (t) => {
  const cwd = mkdtempSync(join(tmpdir(), 'studio-flow-snapshot-'));
  t.after(() => rmSync(cwd, { recursive: true, force: true }));
  for (const name of [
    '.editorconfig',
    '.gitattributes',
    '.gitignore',
    'Directory.Build.props',
    'eslint.config.js',
    'global.json',
    'stylelint.config.js',
    'package.json',
  ])
    copyFileSync(name, join(cwd, name));
  const check = () => audit(undefined, cwd).join('\n');
  const attributes = join(cwd, '.gitattributes');
  assert.equal(check(), '');
  for (const value of ['* text=auto eol=crlf\n', '* text=auto eol=lf\n*.cs -text\n', '']) {
    writeFileSync(attributes, value);
    assert.match(check(), /SFQ002.*\.gitattributes.*Review the specific diff/);
  }
  unlinkSync(attributes);
  assert.match(check(), /SFQ002.*\.gitattributes/);
  writeFileSync(attributes, '* text=auto eol=lf\n');
  assert.equal(check(), '');

  writeFileSync(join(cwd, '.eslintignore'), 'src/\n');
  writeFileSync(join(cwd, 'New.cs'), '#pragma warning disable CS1234\n');
  writeFileSync(
    join(cwd, 'package.json'),
    JSON.stringify({ scripts: { lint: 'eslint --max-warnings 0 src' } }),
  );
  const findings = check();
  assert.match(findings, /SFQ002.*\.eslintignore/);
  assert.match(findings, /SFQ001.*New\.cs:1/);
  assert.match(findings, /SFQ002.*scripts\.lint.*Restore the reviewed/);
  assert.match(findings, /SFQ002.*stylelint must reject warnings/);
});
