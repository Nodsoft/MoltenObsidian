/**
 * Represents a manifest for a MoltenObsidian vault.
 * @interface
 */
export interface VaultManifest {
  /**
   * The name of the vault.
   * @type {string}
   */
  name: string;

  /**
   * List of files in the vault.
   * @type {VaultFile[]}
   */
  files: VaultFile[];

  /** Optional Markdown outlines, keyed by the note's vault-relative path. */
  pageTrees?: Record<string, PageTree>;
}

export interface PageTree {
  /** Top-level headings in document order, empty for notes without headings. */
  roots: PageHeading[];
}

export interface PageHeading {
  level: number;
  /** Plain text. */
  title: string;
  /** Inline Markdown. */
  displayTitle: string;
  /** HTML element ID without the leading #. */
  id?: string;
  children: PageHeading[];
}

/**
 * Represents a file in a MoltenObsidian vault manifest
 * @interface
 */
export type VaultFile = {
  /**
   * The path of the file.
   * @type {string}
   * @example "README.md"
   * @example "super/secret/file.md"
   */
  path: string;

  /**
   * The size of the file in bytes.
   * @type {number}
   */
  size: number;

  /**
   * The hash of the file.
   * @type {string}
   */
  hash: string | null;

  /**
   * The content type of the file, as a MIME type.
   * @type {string}
   * @example "text/markdown"
   */
  contentType: string | null;

  /**
   * Additional metadata about the file.
   */
  [key: string]: any;
}

export type VaultFileMetadata = { 
  [key: string extends VaultFile ? never : string]: any;
}
