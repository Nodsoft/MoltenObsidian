import { expect, test } from '@playwright/test';
import { fromMarkdown } from 'mdast-util-from-markdown';
import { readdirSync, readFileSync } from 'node:fs';
import { visit } from 'unist-util-visit';

// Keep this independent of the generated manifest. A missing note must fail even
// if the build, sitemap and sidebar all omit it together.
const notes = {
  'Index.md': 'MoltenObsidian',
  'Getting Started.md': 'Getting Started',
  'Library/GitHub Wiki Import.md': 'Import a GitHub wiki',
  'Library/Markdown Conversion.md': 'Markdown Conversion',
  'Library/PageTree.md': 'PageTree',
  'Library/Vault Archive Export.md': 'Export a vault in .NET',
  'Library/Vaults Providers/Index.md': 'Vault Providers',
  'Library/Vaults Providers/Filesystem.md': 'Filesystem Vault Provider',
  'Library/Vaults Providers/FTP.md': 'FTP / FTPS Vault Provider',
  'Library/Vaults Providers/HTTP.md': 'HTTP / HTTPS Vault Provider',
  'Library/Vaults Providers/InMemory.md': 'In-Memory Vault Provider',
  'Library/Vaults Providers/MongoDB.md': 'MongoDB GridFS Vault Provider',
  'Tool/Index.md': 'Molten Obsidian - CLI Tool',
  'Tool/GitHub Wiki Import.md': 'Import a GitHub wiki from the CLI',
  'Tool/Static Site Generation.md': 'Static Site Generation',
  'Tool/Vault Archives.md': 'Export a vault from the CLI',
  'Tool/Vault Manifests.md': 'Vault Manifest management',
};

function route(file) {
  return '/' + file.replace(/(^|\/)Index\.md$/, '$1').replace(/\.md$/, '/');
}

function countWikilinks(markdown) {
  // Markdown keeps inline and block code separate from prose text nodes.
  let count = 0;
  visit(fromMarkdown(markdown), 'text', ({ value }) => {
    count += value.match(/\[\[.+?\]\]/g)?.length ?? 0;
  });
  return count;
}

test('wikilink counts exclude code examples and include unresolved prose links', () => {
  const markdown = [
    'See [[Tool/Index|CLI]] and `[[Example]]`.',
    '',
    '```md',
    '[[Another example]]',
    '```',
    '',
    '- [[Missing note]]',
  ].join('\n');
  expect(countWikilinks(markdown)).toBe(2);
});

test.beforeEach(async ({ page }) => {
  // The site must work without third-party fonts.
  await page.route(/^https:\/\/fonts\.(googleapis|gstatic)\.com\//, route => route.abort());
});

test('every documentation note has exactly one visible sidebar link', async ({ page }) => {
  const files = readdirSync('vault', { recursive: true })
    .filter(file => file.endsWith('.md')).map(file => file.replaceAll('\\', '/'));
  expect(files.sort()).toEqual(Object.keys(notes).sort());

  await page.goto('/');
  const links = page.locator('.vault-nav').getByRole('link');
  const urls = await links.evaluateAll(items => items.map(a => a.href));
  expect(urls.sort()).toEqual(files.map(file => new URL(route(file), page.url()).href).sort());
  for (const link of await links.all()) await expect(link).toBeVisible();
});

test('all articles and their local links resolve to content', async ({ page }) => {
  const targets = new Set();
  for (const [file, heading] of Object.entries(notes)) {
    await test.step(file, async () => {
      const response = await page.goto(route(file));
      expect(response.status()).toBe(200);
      const article = page.locator('main article');
      await expect(article.getByRole('heading').first()).toHaveText(heading);
      await expect(article.getByRole('heading').first()).toBeVisible();
      await expect(article.locator('p').first()).toBeVisible();
      await expect(page.locator('.vault-nav [aria-current="page"]')).toHaveAttribute('href', new URL(page.url()).pathname);
      const links = await article.locator('a[href]').evaluateAll(items =>
        items.filter(a => a.origin === location.origin).map(a => a.href));
      // The converter can silently drop an unresolved wikilink.
      const markdown = readFileSync('vault/' + file, 'utf8');
      expect(links.length, file).toBeGreaterThanOrEqual(countWikilinks(markdown));
      for (const url of links) targets.add(url);
    });
  }

  for (const url of targets) {
    const target = new URL(url);
    const id = decodeURIComponent(target.hash.slice(1));
    target.hash = '';
    const response = await page.goto(target.href);
    expect(response.status(), url).toBe(200);
    await expect(page.locator('article').getByRole('heading').first()).toBeVisible();
    if (id) expect(await page.evaluate(id => !!document.getElementById(id), id), url).toBe(true);
  }
});

test('each CLI guide has a parameter table that fits on mobile', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  for (const file of Object.keys(notes).filter(file => file.startsWith('Tool/'))) {
    await test.step(file, async () => {
      await page.goto(route(file));
      const table = page.locator('article h2#parameters + table');
      await expect(table.locator('th')).toHaveText(['Parameter', 'Description']);
      await expect(table.locator('tbody td:first-child')).toContainText(['--help']);
      expect(await table.evaluate(el => el.scrollWidth <= el.closest('article').clientWidth)).toBe(true);
    });
  }
});

for (const [layout, width] of [['desktop', 1280], ['mobile', 390]]) {
  test(`overflowing ${layout} navigation scrolls between the brand and footer`, async ({ page }) => {
    await page.setViewportSize({ width, height: 600 });
    await page.goto('/');
    if (layout === 'mobile') await page.getByRole('button', { name: 'Toggle navigation' }).click();

    const nav = page.locator('#vault-nav');
    const brand = page.locator('.navbar-brand');
    const footer = page.locator('#sidebar footer');
    await expect(footer).toBeInViewport({ ratio: 0.99 });
    const brandBox = await brand.boundingBox();
    const footerBox = await footer.boundingBox();

    await nav.hover();
    await page.mouse.wheel(0, await nav.evaluate(el => el.scrollHeight));
    await expect.poll(() => nav.evaluate(el => el.scrollTop)).toBeGreaterThan(0);
    await expect(nav.getByRole('link').last()).toBeInViewport({ ratio: 0.99 });
    expect(await brand.boundingBox()).toEqual(brandBox);
    expect(await footer.boundingBox()).toEqual(footerBox);
  });
}

test('sidebar folders toggle independently and keep their index links usable', async ({ page }) => {
  await page.goto('/');
  const nav = page.locator('#vault-nav');
  const library = nav.getByRole('button', { name: /Library/ });
  const providers = nav.getByRole('button', { name: /Vaults Providers/ });
  const index = nav.getByRole('link', { name: 'Vaults Providers' });
  const http = nav.getByRole('link', { name: 'HTTP' });
  const manifests = nav.getByRole('link', { name: 'Vault Manifests' });

  await providers.press('Enter');
  await expect(providers).toHaveAttribute('aria-expanded', 'false');
  await expect(http).toBeHidden();
  await expect(index).toBeVisible();
  await library.click();
  await expect(index).toBeHidden();
  await expect(manifests).toBeVisible();
  await library.click();
  await expect(providers).toHaveAttribute('aria-expanded', 'false');
  await providers.press('Space');
  await expect(providers).toHaveAttribute('aria-expanded', 'true');
  await expect(http).toBeVisible();

  await index.click();
  await expect(index).toHaveAttribute('aria-current', 'page');
  await nav.getByRole('button', { name: /Tool/ }).click();
  await expect(manifests).toBeHidden();
  await expect(http).toBeVisible();
  await expect(nav.getByRole('link', { name: 'Tool', exact: true })).toBeVisible();

  // Navigating through the article reopens only the branch containing the new page.
  await library.click();
  await page.locator('article').getByRole('link', { name: 'HTTP', exact: true }).click();
  await expect(http).toHaveAttribute('aria-current', 'page');
  await expect(http).toBeInViewport();
  await expect(library).toHaveAttribute('aria-expanded', 'true');
  await expect(manifests).toBeHidden();
});

test('desktop navigation works at the sidebar breakpoint and marks index aliases', async ({ page }) => {
  await page.setViewportSize({ width: 992, height: 768 });
  await page.goto('/Getting%20Started/');
  await page.getByRole('link', { name: 'A vault provider' }).click();
  const nav = page.locator('.vault-nav');
  await expect(nav.locator('[aria-current="page"]')).toHaveText('Vaults Providers');
  await nav.getByRole('link', { name: 'HTTP' }).click();
  await expect(page.getByRole('heading').first()).toHaveText('HTTP / HTTPS Vault Provider');
  await expect(nav.locator('[aria-current="page"]')).toHaveText('HTTP');
  await page.getByRole('link', { name: 'CLI Tool', exact: true }).click();
  await expect(nav.locator('[aria-current="page"]')).toHaveText('Tool');
  await page.locator('.navbar-brand a').click();
  await expect(page).toHaveURL('/');
});

test('mobile menu can reopen after client navigation', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto('/');
  const nav = page.locator('.vault-nav');
  const toggle = page.getByRole('button', { name: 'Toggle navigation' });
  for (const [title, file] of [['Getting Started', 'Getting Started.md'], ['Vault Manifests', 'Tool/Vault Manifests.md']]) {
    await expect(nav).toBeHidden();
    await toggle.click();
    await expect(toggle).toHaveAttribute('aria-expanded', 'true');
    await expect(nav).toBeVisible();
    await nav.getByRole('link', { name: title, exact: true }).click();
    await expect(page.getByRole('heading').first()).toHaveText(notes[file]);
  }
  await expect(nav).toBeHidden();
});

test('a missing page returns 404 and provides a working route home', async ({ page }) => {
  const response = await page.goto('/Library/missing-note/');
  expect(response.status()).toBe(404);
  await expect(page.locator('#current-loc')).toHaveText(page.url());
  await page.getByRole('link', { name: 'Home page' }).click();
  await expect(page).toHaveURL('/');
  await expect(page.getByRole('heading').first()).toHaveText(notes['Index.md']);
});

test('mobile fragment links land below the fixed menu', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto('/Tool/Static%20Site%20Generation/');
  await page.locator('article a[href$="#ignored-files-folders"]').click();
  await expect(page).toHaveURL(/#ignored-files-folders$/);
  const heading = page.locator('#ignored-files-folders');
  await expect(heading).toBeInViewport();
  await expect(page.locator('.page-tree [aria-current="location"]')).toHaveText('Ignored Files / Folders');
  const header = await page.locator('#sidebar').boundingBox();
  expect((await heading.boundingBox()).y).toBeGreaterThanOrEqual(header.y + header.height);
});

test('every page outline matches the served manifest and rendered headings', async ({ page, request }) => {
  const response = await request.get('/vault/moltenobsidian.manifest.json');
  await expect(response).toBeOK();
  const { pageTrees } = await response.json();
  expect(Object.keys(pageTrees ?? {}).sort()).toEqual(Object.keys(notes).sort());
  const expectedTree = (headings, pathname) => headings.flatMap(heading => {
    const children = expectedTree(heading.children, pathname);
    if (!heading.title.trim()) return children;
    return {
      title: heading.title,
      href: heading.id ? pathname + '#' + encodeURIComponent(heading.id) : null,
      children,
    };
  });

  for (const file of Object.keys(notes)) {
    await test.step(file, async () => {
      await page.goto(route(file));
      const nav = page.getByRole('navigation', { name: 'On this page', exact: true });
      const expected = expectedTree(pageTrees[file].roots, new URL(page.url()).pathname);
      const headingIds = await page.locator('article :is(h1, h2, h3, h4, h5, h6)[id]')
        .evaluateAll(headings => headings.filter(heading => heading.textContent.trim()).map(heading => heading.id));
      if (expected.length === 0) {
        expect(headingIds).toEqual([]);
        await expect(page.locator('.page-tree, .has-page-tree')).toHaveCount(0);
        await expect(nav).toHaveCount(0);
        return;
      }

      await expect(nav).toBeVisible();
      const tree = await nav.locator(':scope > ul').evaluate(list => {
        function walk(list) {
          return Array.from(list.children, item => {
            const label = item.firstElementChild;
            const children = item.querySelector(':scope > ul');
            return { title: label.textContent, href: label.getAttribute('href'), children: children ? walk(children) : [] };
          });
        }
        return walk(list);
      });
      expect(tree).toEqual(expected);

      const linkIds = await nav.getByRole('link').evaluateAll(links =>
        links.map(link => decodeURIComponent(new URL(link.href).hash.slice(1))));
      expect(linkIds).toEqual(headingIds);
    });
  }
});

test('the current section follows article scrolling without changing the URL', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 800 });
  await page.goto('/Tool/Vault%20Manifests/#usage');
  const main = page.locator('main');
  const current = page.locator('.page-tree [aria-current="location"]');
  await expect(current).toHaveText('Usage');

  const parameters = page.locator('article #parameters');
  await parameters.evaluate(heading => heading.scrollIntoView());
  await expect(current).toHaveText('Parameters');
  await main.evaluate(panel => panel.scrollBy(0, 200));
  await expect(parameters).not.toBeInViewport();
  await expect(current).toHaveText('Parameters');

  await main.evaluate(panel => panel.scrollTop = panel.scrollHeight);
  await expect(current).toHaveText('Ignored Files / Folders');
  await main.evaluate(panel => panel.scrollTop = 0);
  await expect(current).toHaveText('Vault Manifest management');
  await expect(page).toHaveURL(/#usage$/);
});

test('page outline stays available beside a scrolled desktop article', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto('/Tool/Static%20Site%20Generation/');
  const nav = page.getByRole('navigation', { name: 'On this page', exact: true });
  const outline = page.locator('.page-tree');
  const article = await page.locator('article').boundingBox();
  expect((await outline.boundingBox()).x).toBeGreaterThanOrEqual(article.x + article.width);
  const current = nav.locator('[aria-current="location"]');
  // The examples and their subsections share the bottom of the article.
  await page.locator('main').evaluate(panel => panel.scrollTop = panel.scrollHeight - panel.clientHeight - 60);
  await expect(current).toHaveText('Examples');
  await page.locator('main').evaluate(panel => panel.scrollTop = panel.scrollHeight);
  await expect(current).toHaveText('Remote vault');
  await nav.getByRole('link', { name: 'Local vault' }).click();
  await expect(current).toHaveText('Local vault');
  await nav.getByRole('link', { name: 'Remote vault', exact: true }).click();
  await expect(page).toHaveURL(/#remote-vault$/);
  await expect(page.locator('article #remote-vault')).toBeInViewport();
  await expect(current).toHaveText('Remote vault');
  await expect(nav.getByRole('link', { name: 'Usage', exact: true })).toBeInViewport();
  await page.screenshot({ path: 'test-results/page-tree-desktop.png' });

  // Both the canonical route and explicit index alias use the note's vault path.
  await page.locator('.vault-nav').getByRole('link', { name: 'Tool', exact: true }).click();
  await expect(nav.getByRole('link', { name: 'Installation', exact: true })).toBeVisible();
  await expect(current).toHaveText('Molten Obsidian - CLI Tool');
  await expect(nav.getByRole('link', { name: 'Remote vault', exact: true })).toHaveCount(0);
  const canonicalLinks = await nav.getByRole('link').allTextContents();
  await page.goto('/Tool/Index/');
  expect(await nav.getByRole('link').allTextContents()).toEqual(canonicalLinks);
});

test('mobile page outline collapses with the keyboard and jumps below the menu', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto('/Tool/Static%20Site%20Generation/');
  const nav = page.getByRole('navigation', { name: 'On this page', exact: true });
  const summary = page.locator('.page-tree summary');
  await expect(nav).toBeVisible();
  await summary.focus();
  await page.keyboard.press('Enter');
  await expect(nav).toBeHidden();
  await page.keyboard.press('Enter');
  await expect(nav).toBeVisible();
  await page.screenshot({ path: 'test-results/page-tree-mobile.png' });
  await nav.getByRole('link', { name: 'Parameters', exact: true }).click();
  await expect(page).toHaveURL(/#parameters$/);
  const heading = page.locator('article #parameters');
  await expect(heading).toBeInViewport();
  const header = await page.locator('#sidebar').boundingBox();
  expect((await heading.boundingBox()).y).toBeGreaterThanOrEqual(header.y + header.height);
  const outline = await page.locator('.page-tree').boundingBox();
  expect(outline.x).toBeGreaterThanOrEqual(0);
  expect(outline.x + outline.width).toBeLessThanOrEqual(390);
});
