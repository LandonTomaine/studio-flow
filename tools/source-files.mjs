import { execFileSync } from 'node:child_process';
import { existsSync, lstatSync, readdirSync } from 'node:fs';
import { join } from 'node:path';

// Check tracked and new files in Git. An extracted source ZIP has no index,
// so walk it directly, leaving generated build and dependency trees alone.
export function sourceFiles(root = process.cwd()) {
  const gitFiles = (...args) =>
    execFileSync('git', ['ls-files', '-z', ...args], { cwd: root, encoding: 'utf8', windowsHide: true })
      .split('\0')
      .filter(Boolean);

  function walk(prefix = '') {
    const generated = new Set(['bin', 'obj', 'node_modules', '.vs', '.idea', 'TestResults']);
    return readdirSync(join(root, prefix), { withFileTypes: true }).flatMap((entry) => {
      const name = prefix + entry.name;
      if (!entry.isDirectory()) return [name];
      if (generated.has(entry.name) || name === '.local' || name === '.artifacts') return [];
      return walk(name + '/');
    });
  }

  let paths;
  if (existsSync(join(root, '.git'))) {
    const missing = new Set(gitFiles('--deleted'));
    paths = gitFiles('--cached', '--others', '--exclude-standard').filter((name) => !missing.has(name));
  } else {
    paths = walk();
  }
  for (const name of paths) {
    if (!lstatSync(join(root, name)).isFile())
      throw new Error(
        '[SFSEC002] ' + name + ' must be a regular file. Remove links from the source snapshot.',
      );
  }
  return paths.sort();
}
