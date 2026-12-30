import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';

function check(t, files) {
  const cwd = mkdtempSync(join(tmpdir(), 'studio-design-'));
  t.after(() => rmSync(cwd, { recursive: true, force: true }));
  const web = join(cwd, 'src/StudioFlow.Web');
  for (const folder of ['Pages', 'wwwroot']) mkdirSync(join(web, folder), { recursive: true });
  for (const [file, text] of Object.entries(files)) writeFileSync(join(web, file), text);
  return spawnSync(process.execPath, [join(import.meta.dirname, 'design-checks.mjs')], {
    cwd,
    encoding: 'utf8',
    windowsHide: true,
  });
}

test('commented Razor, markup and module examples do not create violations', (t) => {
  const result = check(t, {
    'Pages/Example.cshtml': [
      '@* <script>alert(1)</script> *@',
      '<!-- <button onclick="example()"> -->',
      '<script type="module" src="/app.js">\n</script>',
    ].join('\n'),
    'wwwroot/app.js': '// import "example";\n/* export { a } from "elsewhere"; */\nimport "./local.js";',
  });
  assert.equal(result.status, 0, result.stderr);
});

test('real inline behavior and external imports after comments keep their original line', (t) => {
  const result = check(t, {
    'Pages/Inline.cshtml': '<!-- <style> -->\n<script>run()</script>',
    'Pages/Handler.cshtml': '@* example *@\n<button onclick="run()">',
    'Pages/Data.cshtml': '\n<script data-src="hint"></script>',
    'Pages/Mixed.cshtml': '\n<script src="/app.js">run()</script>',
    'wwwroot/app.js': '// import "./local.js";\nimport "../outside.js";',
  });
  assert.equal(result.status, 1);
  for (const file of ['Inline', 'Handler', 'Data', 'Mixed'])
    assert.match(result.stderr, new RegExp('\\[SFUI002\\].*' + file + '\\.cshtml:2 '));
  assert.match(result.stderr, /\[SFUI003\].*app\.js:2 /);
});

test('tokens, comments, selectors and inherited colors are allowed', (t) => {
  const result = check(t, {
    'wwwroot/tokens.css': ':root { --danger: red; --ink: #111; }',
    'wwwroot/card.css':
      '/* color: #fff; */\n#abc { color: var(--danger); border-color: currentcolor; background: transparent; }',
  });
  assert.equal(result.status, 0, result.stderr);
});

test('named colors, hex and color functions outside the token sheet identify the declaration', (t) => {
  const result = check(t, {
    'wwwroot/named.css': '.a {\n  color: red;\n}',
    'wwwroot/border.css': '.b {\n  border: 1px solid RebeccaPurple;\n}',
    'wwwroot/hex.css': '/* color: #fff; */\n.a { color: #123456; }',
    'wwwroot/function.css': '.a {\n  color: RGB(1 2 3);\n}',
  });
  assert.equal(result.status, 1);
  for (const file of ['named', 'border', 'hex', 'function'])
    assert.match(result.stderr, new RegExp('\\[SFUI001\\].*' + file + '\\.css:2 '));
});
