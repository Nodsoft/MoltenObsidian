using JetBrains.Annotations;
using MongoDB.Driver;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.MongoDB;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers MongoDB GridFS vaults in the dependency injection container.</summary>
[PublicAPI]
public static class GridFsVaultDependencyInjectionExtensions
{
	/// <summary>Registers one GridFS vault as both <see cref="IVault"/> and <see cref="IWritableVault"/>.</summary>
	/// <param name="services">The collection to register the vault in.</param>
	/// <param name="databaseProvider">Provides an application-owned database for the lifetime of the vault.</param>
	/// <param name="bucketName">The GridFS bucket to browse.</param>
	/// <param name="pathPrefix">An optional slash-separated folder path within the bucket.</param>
	public static IServiceCollection AddMoltenObsidianGridFsVault(this IServiceCollection services,
		Func<IServiceProvider, IMongoDatabase> databaseProvider, string bucketName, string? pathPrefix = null)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(databaseProvider);
		// Each registration gets a unique key so both aliases resolve its own singleton.
		var source = new GridFsSource(bucketName, pathPrefix);
		GridFsVault Resolve(IServiceProvider sp) => sp.GetRequiredKeyedService<GridFsVault>(source);

		return services
			.AddKeyedSingleton<GridFsVault>(source, (sp, _) => GridFsVault.Open(databaseProvider(sp), source))
			.AddSingleton<IWritableVault>(Resolve)
			.AddSingleton<IVault>(Resolve);
	}
}
