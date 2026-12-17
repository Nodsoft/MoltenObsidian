import { expect, test } from '@playwright/test';
import { getPageOutline } from '../src/page-tree.ts';

function heading(level, title, id, children = []) {
  return { level, title, displayTitle: title, id, children };
}

test('a blank root promotes its labeled child to the top of the outline', () => {
  const child = heading(2, 'Child', 'child');
  const tree = { roots: [heading(1, '', 'section', [child])] };
  expect(getPageOutline(tree)).toEqual({ roots: [child] });
});

test('blank sections preserve descendant order under the nearest labeled ancestor', () => {
  const first = heading(2, 'First', 'first');
  const promoted = heading(4, 'Promoted', 'promoted', [heading(5, 'Deep', 'deep')]);
  const last = heading(2, 'Last', 'last');
  const blank = heading(2, '  ', 'section', [heading(3, '', 'section-1', [promoted])]);
  const parent = heading(1, 'Parent', 'parent', [first, blank, last]);

  expect(getPageOutline({ roots: [parent] })).toEqual({
    roots: [{ ...parent, children: [first, promoted, last] }],
  });
  expect(parent.children).toEqual([first, blank, last]);
});

test('blank headings with generated IDs do not create an outline', () => {
  const blank = heading(1, '', 'section', [heading(2, ' \t ', 'section-1')]);
  expect(getPageOutline({ roots: [blank] })).toBeUndefined();
});
