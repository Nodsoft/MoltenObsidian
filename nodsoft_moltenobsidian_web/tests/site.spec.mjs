import { expect, test } from '@playwright/test';
import { readdirSync, readFileSync } from 'node:fs';

// Keep this independent of the generated manifest. A missing note must fail even
// if the build, sitemap and sidebar all omit it together.
const notes = {
  'Index.md': 'MoltenObsidian',
  'Getting Started.md': 'Getting Started',
  'Library/GitHub Wiki Import.md': 'Import a GitHub wiki',
  'Library/Markdown Conversion.md': 'Markdown Conversion',
  'Library/Vaults Providers/Index.md': 'Vault Providers',
  'Library/Vaults Providers/Filesystem.md': 'Filesystem Vault Provider',
  'Library/Vaults Providers/FTP.md': 'FTP / FTPS Vault Provider',
  'Library/Vaults Providers/HTTP.md': 'HTTP / HTTPS Vault Provider',
  'Library/Vaults Providers/InMemory.md': 'In-Memory Vault Provider',
  'Tool/Index.md': 'Molten Obsidian - CLI Tool',
  'Tool/Static Site Generation.md': 'Static Site Generation',
  'Tool/Vault Manifests.md': 'Vault Manifest management',
};

function route(file) {
  return '/' + file.replace(/(^|\/)Index\.md$/, '$1').replace(/\.md$/, '/');
}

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
      const wikilinks = readFileSync('vault/' + file, 'utf8').match(/\[\[.+?\]\]/g) ?? [];
      expect(links.length, file).toBeGreaterThanOrEqual(wikilinks.length);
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
  const header = await page.locator('#sidebar').boundingBox();
  expect((await heading.boundingBox()).y).toBeGreaterThanOrEqual(header.y + header.height);
});
