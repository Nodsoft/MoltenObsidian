using JetBrains.Annotations;
using MongoDB.Driver;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.MongoDB;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers MongoDB GridFS vaults in the dependency injection container.</summary>
[PublicAPI]
public static class GridFsVaultDependencyInjectionExtensions
{
	/// <summary>Registers a read-only singleton vault, loading metadata on first resolution.</summary>
	/// <param name="services">The collection to register the vault in.</param>
	/// <param name="databaseProvider">Provides an application-owned database for the lifetime of the vault.</param>
	/// <param name="bucketName">The GridFS bucket to browse.</param>
	/// <param name="pathPrefix">An optional slash-separated folder path within the bucket.</param>
	public static IServiceCollection AddMoltenObsidianGridFsVault(this IServiceCollection services,
		Func<IServiceProvider, IMongoDatabase> databaseProvider, string bucketName, string? pathPrefix = null)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(databaseProvider);
		var source = new GridFsSource(bucketName, pathPrefix);
		return services.AddSingleton<IVault>(sp => GridFsVault.Open(databaseProvider(sp), source));
	}
}
