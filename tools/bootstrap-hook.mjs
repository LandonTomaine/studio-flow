import { execFileSync, spawnSync } from 'node:child_process';
import {
  existsSync,
  lstatSync,
  mkdirSync,
  readFileSync,
  realpathSync,
  unlinkSync,
  writeFileSync,
} from 'node:fs';
import { join } from 'node:path';

const [mapFile, name, action, expected, fix, ...extra] = process.argv.slice(2);
if (!mapFile || !name || (action && (action !== '--install' || !expected)) || extra.length)
  throw new Error(
    'From the code target run node <studio-flow>/tools/bootstrap-hook.mjs <map.json> <target> [--install "approved fast command" ["fix command to display"]]',
  );
const git = (...args) => execFileSync('git', args, { encoding: 'utf8', windowsHide: true }).trim();
// Git expands Windows short names even when the process inherited an abbreviated cwd.
const root = realpathSync.native(git('rev-parse', '--show-toplevel'));
if (realpathSync.native('.') !== root) throw new Error('Start in the selected Git checkout root.');
const targets = JSON.parse(readFileSync(mapFile, 'utf8')).targets.filter((t) => t.name === name);
if (targets.length !== 1 || targets[0].remote !== git('remote', 'get-url', 'origin'))
  throw new Error('The selected code target must match this exact origin.');
const command = targets[0].validate;
const listed = git('ls-files')
  .split('\n')
  .filter((path) =>
    /(^|\/)(package.json|global.json|.*\.slnx?|.*\.csproj|.*\.ya?ml|\.editorconfig|.*(?:lint|prettier).*|.*(?:test|check|validate)\.[\w]+)$/i.test(
      path,
    ),
  );
const scripts = existsSync('package.json')
  ? Object.keys(JSON.parse(readFileSync('package.json', 'utf8')).scripts ?? {})
  : [];
const configured = spawnSync('git', ['config', '--get', 'core.hooksPath'], { windowsHide: true });
const hooks = configured.status !== 1;
const common = realpathSync.native(git('rev-parse', '--path-format=absolute', '--git-common-dir'));
const directory = join(common, 'hooks');
const hook = join(directory, 'pre-push');
const existing = ['pre-push', 'pre-commit'].filter((stage) => existsSync(join(directory, stage)));
const occupied = hooks || existing.length > 0;
console.log(
  JSON.stringify(
    {
      name,
      conventions: listed.slice(0, 40),
      scripts,
      fast: command,
      full: targets[0].delivery,
      existing,
      hook: occupied ? 'Preserve the existing Git hooks' : 'No local pre-push or pre-commit hook found',
    },
    null,
    2,
  ),
);
if (action !== '--install') process.exit(0);
if (command !== expected) throw new Error('The approved fast command changed. Review it again.');

if (
  occupied ||
  common !== join(root, '.git') ||
  (existsSync(directory) && lstatSync(directory).isSymbolicLink())
)
  throw new Error('Keep existing hook settings. Use the main checkout and review any integration manually.');
if (
  typeof command !== 'string' ||
  !/^(?:node (?:--test\b|[\w./-]+\.[cm]?js\b)|npm (?:test|run)\b|dotnet test\b|python3? -m pytest\b|pytest\b|pwsh -File\b)/.test(
    command,
  ) ||
  / (?:--fix|--write|--update-snapshots|--updateSnapshot)(?:[ =]|$)/.test(command) ||
  !/^[\w.\-/]+(?: [\w.\-/+:=,@]+)*$/.test(command) ||
  /^(?:echo|printf|true|type|cat|write-output|cmd|get-content)(?:\.exe)?(?: |$)/i.test(command) ||
  / (?:-e|-command|-encodedcommand|--eval|--print)(?: |$)/i.test(command) ||
  (!/^dotnet(?:\.exe)? /i.test(command) && / -c(?: |$)/i.test(command)) ||
  /(?:^| )[@/]|:\//.test(command) ||
  command.startsWith('/') ||
  command.includes('../') ||
  command.length > 512
)
  throw new Error('Choose one simple repo command without shell expressions before installing.');
if (fix && (!/^[\w./-]+(?: [\w./+:=,@-]+)*$/.test(fix) || fix.length > 256))
  throw new Error('Review one plain fix command to display. The hook never runs it.');
mkdirSync(directory, { recursive: true });
const tip = fix
  ? 'Suggested fix: ' + fix + '. Review the changes and commit them.'
  : 'Fix the reported failure.';
const contents = [
  '#!/bin/sh',
  '# Studio Flow. Feedback for this checkout only. Never apply fixes from a hook.',
  command + ' </dev/null >&2 && exit 0',
  "printf '%s\\n' '" + tip + ' Run ' + command + " and retry git push.' >&2",
  'exit 1',
  '',
].join('\n');
writeFileSync(hook, contents, { flag: 'wx', mode: 0o755 });
// Only the explicitly approved repo command runs. Never evaluate its output.
const proof = spawnSync('git', ['hook', 'run', 'pre-push'], {
  windowsHide: true,
  encoding: 'utf8',
  timeout: 60000,
});
const summary = proof.stdout + proof.stderr;
const positive =
  /^(?:[#ℹ]\s+pass\s+|Passed!\s*-\s*Failed:\s*0,\s*Passed:\s*|Studio Flow tests:\s*)[1-9]\d*\b|^[1-9]\d* passed\b/m.test(
    summary,
  );
const emptyOrFailed =
  /^(?:[#ℹ]\s+(?:(?:tests|pass)\s+0\b|fail\s+[1-9])|No test (?:is|matches)|Failed!|Studio Flow tests:\s*0\b)/im.test(
    summary,
  );
if (proof.status !== 0 || !positive || emptyOrFailed) {
  if (readFileSync(hook, 'utf8') === contents) unlinkSync(hook);
  throw new Error(
    'The fast hook needs a successful positive test count. Fix the configured tests and retry the approved installation.',
  );
}
console.log('Verified the local pre-push hook through Git.');
