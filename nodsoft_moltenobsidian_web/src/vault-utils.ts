import { VaultManifestClient } from 'moltenobsidian-ssg-client/manifest-client';
import type { VaultManifest } from 'moltenobsidian-ssg-client/vault-manifest';
import manifest from '../public/vault/moltenobsidian.manifest.json';

export const manifestClient = VaultManifestClient.fromManifest(manifest as VaultManifest);

type Note = { name: string; href: string; order: number };
export type Folder = { name: string; href?: string; order: number; children: (Folder | Note)[] };

function sortChildren(folder: Folder) {
  folder.children.sort((a, b) =>
    b.order - a.order ||
    Number('children' in b) - Number('children' in a) ||
    a.name.localeCompare(b.name)
  );
  for (const child of folder.children) {
    if ('children' in child) sortChildren(child);
  }
}

function buildVaultTree(): Folder {
  const root: Folder = { name: '', order: 0, children: [] };

  for (const [path, file] of manifestClient.routingTable) {
    // Index aliases remain routable, but only the folder has a link in the menu.
    if (path !== VaultManifestClient.canonicalPath(path)) continue;

    const folders = file.path.split('/');
    const name = folders.pop()!.replace(/\.md$/, '');
    const order = Number(file.order ?? 0);
    const href = path ? '/' + path.split('/').map(encodeURIComponent).join('/') + '/' : '/';

    let parent = root;
    for (const folder of folders) {
      let child = parent.children.find((item): item is Folder => 'children' in item && item.name === folder);
      if (!child) {
        child = { name: folder, order, children: [] };
        parent.children.push(child);
      }
      child.order = Math.max(child.order, order);
      parent = child;
    }

    if (parent !== root && path === folders.join('/')) {
      parent.href = href;
    } else {
      parent.children.push({ name, href, order });
    }
  }

  sortChildren(root);
  return root;
}

export const vaultTree = buildVaultTree();
