import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const { files, pageTrees } = JSON.parse(readFileSync(process.argv[2], 'utf8'));
assert.ok(pageTrees, 'Missing pageTrees. Generate the manifest with --include-page-trees.');

const notes = files.map(file => file.path).filter(path => path.endsWith('.md'));
assert.deepEqual(Object.keys(pageTrees).sort(), notes.sort(), 'Expected one page tree per Markdown note and none for attachments.');
for (const path of notes) {
  assert.ok(Array.isArray(pageTrees[path]?.roots), `Missing roots array for ${path}`);
}

// Both the test vault and the documentation contain nested, linkable sections.
assert.ok(notes.some(path => pageTrees[path].roots.some(root =>
  root.children.some(child => child.id && child.title)
)), 'No nested section with a title and an anchor was generated.');
console.log(`Verified page trees for ${notes.length} Markdown notes.`);
