import type { PageHeading, PageTree } from 'moltenobsidian-ssg-client/vault-manifest';

function labeledHeadings(headings: PageHeading[]): PageHeading[] {
  return headings.flatMap(heading => {
    const children = labeledHeadings(heading.children);
    // Promote descendants of a blank heading to its position among its siblings.
    return heading.title.trim() ? [{ ...heading, children }] : children;
  });
}

export function getPageOutline(tree?: PageTree): PageTree | undefined {
  const roots = labeledHeadings(tree?.roots ?? []);
  return roots.length ? { roots } : undefined;
}
