import { execFileSync } from 'node:child_process';
import { readdirSync, readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';

function fail(detail) {
  throw new Error(
    '[SFTEST002] ' +
      detail +
      ' Check solution membership, IsTestProject and test discovery. See docs/quality.md.',
  );
}

function key(path) {
  const absolute = resolve(path);
  return process.platform === 'win32' ? absolute.toLowerCase() : absolute;
}

// Ask the SDK for evaluated project metadata, including imported properties.
// A project's name or location is not a reliable indicator that it runs tests.
export function testAssemblies(solution, cwd) {
  const dotnet = (...args) => execFileSync('dotnet', args, { cwd, windowsHide: true, encoding: 'utf8' });
  const projects = dotnet('sln', solution, 'list')
    .split(/\r?\n/)
    .filter((line) => /\.(?:cs|vb|fs)proj$/i.test(line));
  const assemblies = new Map();
  for (const project of projects) {
    const output = dotnet(
      'msbuild',
      project,
      '-nologo',
      '-p:Configuration=Release',
      '-getProperty:IsTestProject,TargetPath',
    );
    const { IsTestProject, TargetPath } = JSON.parse(output).Properties;
    if (IsTestProject.toLowerCase() !== 'true') continue;
    if (!TargetPath || assemblies.has(key(TargetPath)))
      fail(project + ' · Missing or duplicate Release test target.');
    assemblies.set(key(TargetPath), TargetPath);
  }
  if (!assemblies.size) fail(solution + ' · No test assemblies discovered.');
  return [...assemblies.values()];
}

// VSTest writes a TestMethod codeBase for every test definition. File names
// contain machine/time information and cannot establish which assembly ran.
export function testCount(path, assemblies) {
  const missing = new Set(assemblies.map(key));
  if (!missing.size) fail('No solution test assemblies expected.');
  let passed = 0;
  for (const name of readdirSync(path, { recursive: true }).filter((file) => file.endsWith('.trx'))) {
    const xml = readFileSync(join(path, name), 'utf8');
    const sources = new Set();
    for (const match of xml.matchAll(/<TestMethod\b[^>]*\bcodeBase="([^"]+)"/g)) {
      sources.add(key(match[1].replaceAll('&amp;', '&')));
    }
    if (sources.size !== 1 || !missing.delete(sources.values().next().value))
      fail(name + ' · Expected one distinct solution test assembly per TRX receipt.');
    const counters =
      /<ResultSummary\b[^>]*\boutcome="Completed"[^>]*>\s*<Counters\b([^>]+)\/>/.exec(xml)?.[1] ?? '';
    const count = Number(/\bpassed="(\d+)"/.exec(counters)?.[1]);
    if (!Number.isSafeInteger(count) || count <= 0 || !/\bfailed="0"/.test(counters))
      fail(name + ' · No verified passing tests.');
    passed += count;
  }
  if (missing.size) fail('Missing TRX receipt for ' + [...missing].join(', ') + '.');
  return passed;
}
