import assert from 'node:assert/strict';
import { test } from 'node:test';
import { findTitles } from '../src/catalogue.mjs';

const atlas = { title: 'Ocean Atlas', copies: 1 };
const stories = { title: 'Ocean Stories', copies: 0 };
const map = { title: 'Map Room', copies: 2 };
const titles = [atlas, stories, map];

test('Search_ShouldMatchIgnoringCase_WhenQueryHasExtraSpaces', () => {
  assert.deepEqual(findTitles(titles, { query: '  OCEAN ' }), [atlas, stories]);
});

test('Search_ShouldOmitUnavailableTitles_WhenAvailabilityFilterIsOn', () => {
  assert.deepEqual(findTitles(titles, { availableOnly: true }), [atlas, map]);
});

test('Search_ShouldReturnNoTitles_WhenQueryHasNoMatch', () => {
  assert.deepEqual(findTitles(titles, { query: 'mountains', availableOnly: true }), []);
});
