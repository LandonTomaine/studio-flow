import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { sourceFiles } from './source-files.mjs';
import { existsSync, readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const protectedFile =
  /(?:^|\/)(?:\.editorconfig|\.gitignore|\.gitattributes|\.npmrc|\.prettierignore|\.eslintignore|\.stylelintignore|\.prettierrc.*|\.eslintrc.*|\.stylelintrc.*|(?:eslint|stylelint|prettier)\.config\..*|Directory\.Build\.(?:props|targets)|global\.json|.*\.(?:globalconfig|ruleset|runsettings))$/i;
const source =
  /(?:^|\/)package\.json$|\.(?:[cm]?[jt]sx?|css|cshtml|cs|vb|fs|[cfv]sproj|vbproj|props|targets|runsettings|slnx)$/i;
const csharp = [
  /#\s*pragma\s+warning\s+disable\b/i,
  /\b(?:Unconditional)?SuppressMessage(?:Attribute)?\s*\(/i,
  /\[\s*(?:System\.Diagnostics\.CodeAnalysis\.)?ExcludeFromCodeCoverage\b/i,
];
const project = [
  /<(?:NoWarn|WarningsNotAsErrors|CodeAnalysisRuleSet|ExcludeFromCodeCoverage)\b/i,
  /<(?:TreatWarningsAsErrors|RunAnalyzers(?:DuringBuild)?|EnableNETAnalyzers|NuGetAudit)\b[^>]*>\s*(?:false|0)/i,
  /<(?:Compile|Analyzer)\s+[^>]*\b(?:Remove|Exclude)\s*=/i,
  /<(?:AnalysisLevel|WarningLevel|AnalysisMode|Nullable|IsTestProject)\b[^>]*>\s*(?:none|minimum|disable|false)\b/i,
  /<(?:DefaultItemExcludes|CodeAnalysisTreatWarningsAsErrors|TestCaseFilter)\b/i,
  /(?:#|--|\/)(?:nowarn|warnaserror-|no-warn|no-analyzers)\b/i,
];
const options = [
  /--(?:quiet|ignore-(?:path|pattern)|no-warn(?:ings)?|no-analyzers)\b|--max-warnings(?:=|\s+)(?!0\b)-?\d+/i,
  /(?:-|\/)(?:warnaserror-|nowarn:|warn:\d+|p:(?:NoWarn|WarningsNotAsErrors|RunAnalyzers|TreatWarningsAsErrors|WarningLevel|AnalysisLevel)=)/i,
  /"(?:eslintConfig|eslintIgnore|stylelint|prettier)"\s*:\s*[[{]/i,
];
const web = [
  /(?:\/\/|\/\*)\s*(?:eslint-disable|stylelint-disable|prettier-ignore|@ts-(?:ignore|nocheck)|istanbul ignore|c8 ignore)\b/i,
  /(?:\/\/|\/\*)\s*eslint\s+[^\n]*\b(?:off|warn|0|1)\b/i,
];

// Ignore examples inside complete string literals. Keep the comment itself
// intact so quoted rule settings such as "off" remain visible.
function comments(line) {
  const tokens = /'(?:\\.|[^'\\])*'|"(?:\\.|[^"\\])*"|\x60(?:\\.|[^\x60\\])*\x60|(\/\/|\/\*)/g;
  for (const token of line.matchAll(tokens)) {
    if (token[1]) return line.slice(token.index);
  }
  return '';
}

function problem(id, file, line, construct, fix) {
  return (
    '[' +
    id +
    '] ' +
    file +
    ':' +
    line +
    ' · ' +
    construct +
    ' · ' +
    fix +
    ' Obtain approval for the exact rule, scope and reason before an exception. See docs/quality.md.'
  );
}

const packageFile = /(?:^|\/)package\.json$/i;
const projectFile = /\.(?:[cf]sproj|vbproj|props|targets)$/i;

function lintScope(file, before, after) {
  const scripts = (json) => (json ? (JSON.parse(json.replace(/^\uFEFF/, '')).scripts ?? {}) : {});
  const previous = scripts(before);
  const current = scripts(after);
  const clean = (value) => value.replace(/\s+--max-warnings(?:=|\s+)0\b/g, '').trim();
  const issues = [];
  for (const [name, command] of Object.entries(previous)) {
    if (!/^lint(?:$|:)/.test(name)) continue;
    const next = current[name] ?? '';
    // Permit adding strict warning limits without changing any command, glob or root.
    if (next === command || (clean(next) === command && clean(next) !== next)) continue;
    const line = Math.max(1, after.split('\n').findIndex((text) => text.includes(JSON.stringify(name))) + 1);
    issues.push(
      problem(
        'SFQ002',
        file,
        line,
        'Protected scripts.' + name + ' scope changed',
        'Restore the reviewed lint commands, roots, globs and chained checks.',
      ),
    );
  }
  return issues;
}

// Match across lines, but report only a changed Skip or numeric override. The
// surrounding attribute/tag may be unchanged and absent from a zero-context diff.
function multiline(file, additions, current, before) {
  const cs = /\.cs$/i.test(file);
  if (!cs && !projectFile.test(file)) return [];
  const content = current ?? additions.map((line) => line.text).join('\n');
  const pattern = cs
    ? /^[ \t]*\[\s*(?:global::)?(?:Xunit\.)?(Fact|Theory)(?:Attribute)?\s*\([^\]]*?\bSkip\s*=/gim
    : /<(WarningLevel|AnalysisLevel)\b[^>]*>\s*(\d+(?:\.\d+)?)(?:-[\w-]+)?(?=\s*<\/)/gi;
  const changed = new Set(additions.map((line) => line.number));
  const issues = [];
  for (const match of content.matchAll(pattern)) {
    const end = content.slice(0, match.index + match[0].trimEnd().length).split('\n').length;
    const number = current === undefined ? additions[end - 1].number : end;
    if (!changed.has(number)) continue;
    if (!cs) {
      const old = [...before.matchAll(pattern)].filter((item) => item[1] === match[1]);
      if (old.length === 1 && Number(match[2]) > Number(old[0][2])) continue;
    }
    issues.push(
      problem(
        'SFQ001',
        file,
        number,
        cs ? match[1] + ' Skip' : match[1] + ' ' + match[2],
        cs
          ? 'Fix the failing test and run it without Skip.'
          : 'Keep the inherited diagnostic level or restore the reviewed value.',
      ),
    );
  }
  return issues;
}

export function inspect(file, additions, changed = true, current, before = '') {
  if (!changed) return [];
  if (protectedFile.test(file))
    return [
      problem(
        'SFQ002',
        file,
        additions[0]?.number ?? 1,
        'Protected quality configuration changed',
        'Preserve the agreed analyzer, format and ignore scope. Review the specific diff.',
      ),
    ];
  if (!source.test(file)) return [];
  const muted = /\.(?:cs|vb|fs)$/i.test(file)
    ? csharp
    : /\.(?:[cm]?[jt]sx?|css|cshtml)$/i.test(file)
      ? web
      : project;
  const checks = /(?:^|\/)package\.json$|^tools\/validate\.mjs$/i.test(file) ? [...muted, ...options] : muted;
  const issues = multiline(file, additions, current, before);
  if (packageFile.test(file) && before) issues.push(...lintScope(file, before, current ?? ''));
  for (const { number, text } of additions) {
    const comment = muted === web ? comments(text) : '';
    const match = checks.map((pattern) => pattern.exec(web.includes(pattern) ? comment : text)).find(Boolean);
    if (match)
      issues.push(
        problem(
          'SFQ001',
          file,
          number,
          match[0].trim(),
          'Fix the underlying diagnostic and retain its check.',
        ),
      );
  }
  return issues;
}

// The reviewed comparison predates strict warning limits. Check the current
// root command even if it was reverted byte-for-byte to that earlier version.
function warningLimits(cwd) {
  const path = resolve(cwd, 'package.json');
  if (!existsSync(path)) return [];
  const text = readFileSync(path, 'utf8');
  const commands = (JSON.parse(text.replace(/^\uFEFF/, '')).scripts?.lint ?? '')
    .split('&&')
    .map((s) => s.trim());
  const line = Math.max(1, text.split('\n').findIndex((s) => s.includes('"lint"')) + 1);
  return ['eslint', 'stylelint']
    .filter(
      (tool) =>
        !commands.some(
          (command) => command.startsWith(tool + ' ') && /\s--max-warnings(?:=|\s+)0(?:\s|$)/.test(command),
        ),
    )
    .map((tool) =>
      problem(
        'SFQ002',
        'package.json',
        line,
        tool + ' must reject warnings',
        'Restore --max-warnings 0 on the ' + tool + ' command and fix the reported warnings.',
      ),
    );
}

// The source distribution has no private Git history. Compare protected bytes
// against the reviewed snapshot and scan *every* source line for suppressions.
// The manifest is static. Never generate it from the working tree at validation time.
const protectedHashes = new Map([
  ['.editorconfig', '22bc82faf791df9fbcd00dc9be967fc5128a75a3179570f20fdb0b3335990f05'],
  ['.gitattributes', 'd60f352d0db1404c70afb4bb8b2ca3fd1c610572aa40720e8a0b7baa7885418c'],
  ['.gitignore', '5bc35c739641e2ee050a4e4d0626990bc6fc56bec668852f431789821ec43c23'],
  ['Directory.Build.props', '66108581f5d01b9ada03d9f1dba162371d48c9ce507c4443b833df2f9be250ac'],
  ['eslint.config.js', '542cc2f98395d11cd5f4c4c9a8e1bec367238a06b6e5744abfe7a8933d533721'],
  ['global.json', '69d9658aa917dc1cdd909d0f192fdc3eb410c501c8ed1d28052db05e7ccd06e4'],
  ['stylelint.config.js', '1dc5c3583b621f408e9bea24f2d1b6dd8d214e0fc1345a072520773bee24e846'],
]);
const lintBaseline = JSON.stringify({
  scripts: {
    lint: 'eslint --max-warnings 0 src/StudioFlow.Web/wwwroot tools && stylelint --max-warnings 0 "src/StudioFlow.Web/wwwroot/**/*.css" && node tools/design-checks.mjs',
  },
});

function auditSnapshot(cwd) {
  const files = new Set(sourceFiles(cwd));
  const issues = warningLimits(cwd);
  for (const file of new Set([...files, ...protectedHashes.keys(), 'package.json'])) {
    if (!protectedFile.test(file) && !source.test(file)) continue;
    const bytes = files.has(file) ? readFileSync(resolve(cwd, file)) : Buffer.alloc(0);
    if (protectedFile.test(file)) {
      const actual = createHash('sha256').update(bytes).digest('hex');
      issues.push(...inspect(file, [], protectedHashes.get(file) !== actual));
      continue;
    }
    const current = bytes.toString('utf8');
    const lines = current.split(/\r?\n/).map((text, i) => ({ text, number: i + 1 }));
    issues.push(...inspect(file, lines, true, current, file === 'package.json' ? lintBaseline : ''));
  }
  return issues;
}

export function audit(base, cwd = process.cwd()) {
  if (base === undefined) return auditSnapshot(cwd);
  const git = (...args) =>
    execFileSync('git', args, { cwd, encoding: 'utf8', windowsHide: true, maxBuffer: 8_000_000 });
  if (!/^[a-f0-9]{7,40}$/i.test(base))
    throw new Error('Supply a reviewed commit SHA, not a branch or option.');
  git('rev-parse', '--verify', base + '^{commit}');
  const tracked = git('diff', '--name-only', '--no-renames', '-z', base, '--').split('\0').filter(Boolean);
  const untracked = git('ls-files', '--others', '--exclude-standard', '-z').split('\0').filter(Boolean);
  const issues = warningLimits(cwd);
  for (const file of [...tracked, ...untracked]) {
    if (!protectedFile.test(file) && !source.test(file)) continue;
    const added = [];
    let before = '';
    if (untracked.includes(file)) {
      const lines = readFileSync(resolve(cwd, file), 'utf8').split(/\r?\n/);
      lines.forEach((text, i) => added.push({ number: i + 1, text }));
    } else {
      const diff = git(
        'diff',
        '--no-ext-diff',
        '--no-textconv',
        '--no-renames',
        '--no-color',
        '-U0',
        base,
        '--',
        file,
      );
      if ((packageFile.test(file) || projectFile.test(file)) && !diff.includes('\nnew file mode '))
        before = git('show', base + ':' + file);
      let number = 0;
      for (const line of diff.split('\n')) {
        const hunk = /^@@ -\d+(?:,\d+)? \+(\d+)/.exec(line);
        if (hunk) number = Number(hunk[1]);
        else if (number && line.startsWith('+')) added.push({ number: number++, text: line.slice(1) });
      }
    }
    const path = resolve(cwd, file);
    const context = /\.cs$/i.test(file) || packageFile.test(file) || projectFile.test(file);
    const current = context && existsSync(path) ? readFileSync(path, 'utf8') : undefined;
    issues.push(...inspect(file, added, true, current, before));
  }
  return issues;
}

if (resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const issues = audit(process.argv[2]);
  if (issues.length) throw new Error(issues.join('\n'));
  console.log('Quality scope and new suppression check passed.');
}
