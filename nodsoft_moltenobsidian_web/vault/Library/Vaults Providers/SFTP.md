# SFTP Vault Provider

Use the SFTP provider in a server-side .NET app to read a vault over SSH. Opening the vault downloads one manifest. You can browse the entire tree without downloading a note or attachment.

```sh
dotnet package add Nodsoft.MoltenObsidian.Vaults.Sftp
```

## Publish the vault

Install the [[Tool/Index|CLI]] and generate a [[Tool/Vault Manifests|vault manifest]] in your local vault. Review the file list and any note frontmatter in the manifest before publishing.

```sh
moltenobsidian manifest generate ./Handbook
```

Upload the listed files with your publishing account. Keep their paths relative to the vault root and upload `moltenobsidian.manifest.json` last. For a handbook with two files, run `sftp publisher@docs.example.org` and enter these commands at the [SFTP prompt](https://man.openbsd.org/sftp.1). This example assumes the remote `Guides` directory already exists.

```text
lcd Handbook
cd /srv/handbook
put Guides/Start.md Guides/Start.md
put Guides/map.png Guides/map.png
put moltenobsidian.manifest.json
bye
```

Give the app a separate read-only SFTP account confined to the published vault. It needs no interactive shell. Set `RootPath` to the absolute path **as seen by that account**. If the server uses [ChrootDirectory](https://man.openbsd.org/sshd_config.5#ChrootDirectory) to make the handbook the account's root, use `/`.

The provider rejects symbolic links in the root, manifest and file paths. Enforce the account's access limits on the server too, since paths can change between the provider's checks and the server opening a file.

## Verify the server

Ask the server administrator for the host key fingerprint over a trusted channel. For example, an administrator can use [ssh-keygen](https://man.openbsd.org/ssh-keygen.1) on the server to display the fingerprint of its Ed25519 host key.

```sh
ssh-keygen -l -E sha256 -f /etc/ssh/ssh_host_ed25519_key.pub
```

Copy the `SHA256:…` field, including the prefix, into `Handbook:HostKeyFingerprint` in your app configuration. Use the host key the server presents to the app. The provider checks it before sending credentials. If the key changes, confirm the new fingerprint with the administrator before updating it.

## Register the vault

In an ASP.NET Core app, set `Handbook:PrivateKeyPath` to the local path of the reader's OpenSSH private key. Keep it outside the published vault. Supply `Handbook:PrivateKeyPassphrase` from a secret store if the key is encrypted.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Nodsoft.MoltenObsidian.Vaults.Sftp;

var builder = WebApplication.CreateBuilder(args);
var settings = builder.Configuration.GetSection("Handbook");

void ConfigureVault(SftpVaultOptions options)
{
    options.Host = "docs.example.org";
    options.Port = 22;
    options.Username = "docs-reader";
    options.RootPath = "/srv/handbook";
    options.HostKeyFingerprint = settings["HostKeyFingerprint"]
        ?? throw new InvalidOperationException("Missing SSH host fingerprint.");
    options.PrivateKeyPath = settings["PrivateKeyPath"];
    options.PrivateKeyPassphrase = settings["PrivateKeyPassphrase"];
}

builder.Services.AddMoltenObsidianSftpVault(ConfigureVault);
```

For password authentication, replace both private key assignments with `options.Password = settings["Password"];` and supply `Handbook:Password` from a secret store. Configure exactly one authentication method.

## Read a file

Inject `IVault` into your components. The DI container opens the vault on first use and disposes it on shutdown. The singleton reuses its SSH connection, and each call to `OpenReadAsync()` gets an independent file handle. Dispose each stream after reading.

```csharp
using Nodsoft.MoltenObsidian.Vault;

static async Task CopyMapAsync(IVault vault, Stream destination)
{
    await using var map = await vault.Files["Guides/map.png"].OpenReadAsync();
    await map.CopyToAsync(destination);
}
```

`Guides/Start.md` appears in both `Notes` and `Files`. The image appears only in `Files`. If a listed file disappears, opening it reports its vault-relative path. Unlisted files stay hidden.

## Refresh after publishing

Regenerate and upload the manifest after adding, moving or removing files. The tree stays fixed until you reopen the vault. Restart the app to recreate the DI singleton. If you manage the vault yourself, call `OpenAsync` again with the same settings and dispose the old instance when you're done with it.

```csharp
var options = new SftpVaultOptions();
ConfigureVault(options);
using var vault = await SftpRemoteVault.OpenAsync(options);
```

## Troubleshooting

A host key mismatch raises `AuthenticationException`. Rejected credentials raise `UnauthorizedAccessException`. A missing or invalid manifest raises `InvalidDataException`. Check the reader's root and permissions if it cannot load the manifest.
