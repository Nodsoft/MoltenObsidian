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
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(configure);
		return services.AddSingleton<IVault>(_ =>
		{
			SftpVaultOptions options = new();
			configure(options);
			// DI factories are synchronous. Keep SSH continuations off the caller's synchronization context.
			return Task.Run(() => SftpRemoteVault.OpenAsync(options)).GetAwaiter().GetResult();
		});
	}
}
