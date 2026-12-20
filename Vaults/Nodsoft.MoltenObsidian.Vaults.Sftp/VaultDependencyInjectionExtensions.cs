using System.Runtime.Versioning;
using JetBrains.Annotations;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.Sftp;

// ReSharper disable once CheckNamespace
namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers a server-side SFTP vault.</summary>
[PublicAPI]
[UnsupportedOSPlatform("browser")]
public static class VaultDependencyInjectionExtensions
{
	/// <summary>Registers a singleton <see cref="IVault"/> that loads the manifest on first resolution.</summary>
	public static IServiceCollection AddMoltenObsidianSftpVault(this IServiceCollection services, Action<SftpVaultOptions> configure)
		=> Register<IVault>(services, configure, async options => await SftpRemoteVault.OpenAsync(options));

	/// <summary>Registers a directory-scanning SFTP vault shared by <see cref="IWritableVault"/> and <see cref="IVault"/>.</summary>
	public static IServiceCollection AddMoltenObsidianWritableSftpVault(this IServiceCollection services, Action<SftpVaultOptions> configure)
		=> Register<IWritableVault>(services, configure, async options => await WritableSftpRemoteVault.OpenAsync(options))
			.AddSingleton<IVault>(provider => provider.GetRequiredService<IWritableVault>());

	private static IServiceCollection Register<TVault>(IServiceCollection services, Action<SftpVaultOptions> configure,
		Func<SftpVaultOptions, Task<TVault>> open) where TVault : class, IVault
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(configure);
		return services.AddSingleton<TVault>(_ =>
		{
			SftpVaultOptions options = new();
			configure(options);
			// DI factories are synchronous. Keep SSH continuations off the caller's synchronization context.
			return Task.Run(() => open(options)).GetAwaiter().GetResult();
		});
	}
}
