# Filesystem Vault Provider 
**NuGet Package : [`Nodsoft.MoltenObsidian.Vaults.FileSystem`](https://www.nuget.org/packages/Nodsoft.MoltenObsidian.Vaults.FileSystem)**

### Description
This provider supports the classic/vanilla way of loading an Obsidian vault, which is through the filesystem. By targeting a directory, you can serve a Molten Obsidian vault from it, independently of that vault being initialised through Obsidian first, or not.

### Example Usage
Declare a Filesystem vault in Dependency Injection: 
```csharp
using Microsoft.Extensions.DependencyInjection; 

public void ConfigureServices(IServiceCollection services) 
{ 
	// Declare a FileSystem vault from path:
	services.AddMoltenObsidianFileSystemVault(new DirectoryInfo("/path/to/vault"));
	
	// Alternatively you can declare from an IServiceProvider delegate, returning a path.
	services.AddMoltenObsidianFileSystemVault(s => s.GetRequiredService<IMyService>().GetVaultDirectory());
}
```

To open a vault directly, pass its directory to `FromDirectory`. The provider watches for filesystem changes until you dispose it.
```csharp
using Nodsoft.MoltenObsidian.Vaults.FileSystem;

using var vault = FileSystemVault.FromDirectory(new DirectoryInfo("/path/to/vault"));
```

For a one-time operation such as [[Library/Vault Archive Export|archive export]], you can disable the watcher. The provider indexes the paths when you open the vault and reads file contents on demand.

```csharp
using var vault = FileSystemVault.FromDirectory(
    new DirectoryInfo("/path/to/vault"),
    FileSystemVault.DefaultIgnoredFolders,
    FileSystemVault.DefaultIgnoredFiles,
    watchForChanges: false);
```

### Known Limitations (Potential future features?)
 - **No caching support on the provider itself.** This is both by design and by constraint, as we intend to keep the reference Vault implementations as unopinionated as possible, relying on the most minimal set of dependencies (exception noted for [MS-DI/MEDI](https://learn.microsoft.com/en-us/dotnet/core/extensions/dependency-injection), which is taken for granted as a standard for DI).

***If any of those features are considered a necessity in your use case, feel free to voice your need by [raising an issue](https://github.com/Nodsoft/MoltenObsidian/issues).***
