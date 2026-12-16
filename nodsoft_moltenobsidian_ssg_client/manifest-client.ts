import type { VaultFile, VaultManifest } from './vault-manifest'
import YAML from 'yaml'

/**
 * Represents a client for resolving a MoltenObsidian vault's assets from its manifest.
 * @class
 * @public
 */
export class VaultManifestClient {
  protected _routingTable: Map<string, VaultFile> | undefined;
  
  public static fromManifest(manifest: VaultManifest) {
    return new VaultManifestClient(manifest);
  }

  public static async fromPath(path: string | URL) {
    // Fetch the manifest from the URL
    const response = await fetch(path);
    if (!response.ok) {
      throw new Error(`Failed to fetch manifest from ${path.toString()}: ${response.statusText}`);
    }

    const manifest = await response.json() as VaultManifest;
    return VaultManifestClient.fromManifest(manifest);
  }

  protected constructor(
    public readonly Manifest: VaultManifest
  ) { }
  
  public get routingTable() {
    if (!this._routingTable) {
      this._routingTable = this.buildRoutingTable();
    }
    
    return this._routingTable;
  }
  
  private buildRoutingTable() {
    const routingTable = new Map<string, VaultFile>();
    
    for (const file of this.Manifest.files) {
      // If markdown, add to routing table
      if (!file.path.endsWith('.md')) {
        continue;
      }
      
      if ((file.moltenobsidian?.publish ?? file.publish) == false || file.obsidian?.publish === false) {
        continue;
      }

      const path = file.path.slice(0, -3);
      const canonical = VaultManifestClient.canonicalPath(path);
      routingTable.set(canonical, file);

      // Generated wikilinks can refer to an index note by its explicit name.
      if (canonical !== path && !/^index$/i.test(path)) {
        routingTable.set(path, file);
      }
    }
    
    return routingTable;
  }

  static canonicalPath(path: string) {
    return path.replace(/(^|\/)(index|readme)$/i, '');
  }
  
  getSsgPath(file: { path: string }) {
    let path = file.path;
    if (path.startsWith('/')) {
      path = path.substring(1);
    }

    return path.replace(/\.md$/, '.html');
  }

  public static getFrontMatter(file: string | AllowSharedBufferSource) {
    if (typeof file !== 'string') {
      file = new TextDecoder().decode(file);
    }
    
    return YAML.parse(file);
  }
  
  public getFrontMatterFilePath(path: string) {
    return path.replace(/\.md$|\.html$/, '.yaml');
  }
}
