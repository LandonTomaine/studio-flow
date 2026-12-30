import { parseArgs } from 'node:util';
import { findTitles } from './catalogue.mjs';

const titles = [
  { title: 'Ocean Atlas', copies: 1 },
  { title: 'Ocean Stories', copies: 0 },
  { title: 'Map Room', copies: 2 },
];

const { values } = parseArgs({
  options: { find: { type: 'string' }, available: { type: 'boolean' } },
});

for (const title of findTitles(titles, { query: values.find, availableOnly: values.available })) {
  console.log(`${title.title} (${title.copies})`);
}
