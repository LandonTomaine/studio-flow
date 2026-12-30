import { readFile, readdir } from 'node:fs/promises';
import { join, relative, resolve, sep } from 'node:path';
import { Linter } from 'eslint';
import stylelint from 'stylelint';

const web = 'src/StudioFlow.Web';
const assets = resolve(web, 'wwwroot');
const issues = [];
for (const root of [join(web, 'Pages'), assets]) {
  for (const name of await readdir(root, { recursive: true })) {
    if (!/\.(css|cshtml|js)$/.test(name)) continue;
    const file = join(root, name);
    const contents = await readFile(file, 'utf8');
    function report(id, match, rule, fix, example) {
      if (!match) return;
      const line = match.line ?? contents.slice(0, match.index).split('\n').length;
      const construct = (match.text ?? match[0]).replace(/\s+/g, ' ').slice(0, 80);
      issues.push(
        '[' +
          id +
          '] ' +
          relative('.', file) +
          ':' +
          line +
          ' · ' +
          construct +
          ' · ' +
          rule +
          '. ' +
          fix +
          '. See ' +
          example +
          '.',
      );
    }
    if (name.endsWith('.css') && name !== 'tokens.css') {
      const { results } = await stylelint.lint({
        code: contents,
        config: {
          rules: {
            'color-named': 'never',
            'color-no-hex': true,
            'function-disallowed-list': [/^(?:rgba?|hsla?|oklch)$/i],
          },
        },
      });
      report(
        'SFUI001',
        results[0].warnings[0],
        'Use color tokens',
        'Move the color into a named variable and reference it with var()',
        'src/StudioFlow.Web/wwwroot/tokens.css',
      );
    }
    if (name.endsWith('.cshtml')) {
      // Keep offsets into the original file so a real violation still points at its line.
      const markup = contents.replace(/@\*[\s\S]*?\*@|<!--[\s\S]*?-->/g, (text) => ' '.repeat(text.length));
      const inline =
        /<[a-z][^>]*\s(?:style|on\w+)\s*=|<style\b|<script\b(?![^>]*\ssrc\s*=)|<script\b[^>]*>\s*(?!<\/script\s*>)\S/i;
      report(
        'SFUI002',
        inline.exec(markup),
        'Keep Razor free of inline behavior and styles',
        'Move handlers to an ES module and styling to a class',
        'src/StudioFlow.Web/Pages/Shared/_Layout.cshtml',
      );
    }
    if (name.endsWith('.js')) {
      const linter = new Linter();
      linter.verify(contents, {});
      const comments = linter.getSourceCode()?.getAllComments() ?? [];
      for (const match of contents.matchAll(/(?:from\s+|import\s*\(?\s*)["']([^"']+)["']/g)) {
        if (comments.some(({ start, end }) => start <= match.index && match.index < end)) continue;
        const route = relative(assets, resolve(file, '..', match[1]));
        if (!match[1].startsWith('.') || route === '..' || route.startsWith('..' + sep))
          report(
            'SFUI003',
            match,
            'Browser imports stay under wwwroot',
            'Use a relative path to a local module',
            'src/StudioFlow.Web/wwwroot/app.js',
          );
      }
    }
  }
}
if (issues.length) throw new Error(issues.join('\n'));
console.log('Razor, token and module boundaries passed.');
