export function findTitles(titles, { query = '', availableOnly = false } = {}) {
  const search = query.trim().toLowerCase();
  return titles.filter(
    ({ title, copies }) => title.toLowerCase().includes(search) && (!availableOnly || copies > 0),
  );
}
