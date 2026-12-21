using System.Runtime.Versioning;
using System.Security.Authentication;
using Nodsoft.MoltenObsidian.Manifest;

namespace Nodsoft.MoltenObsidian.Vaults.Sftp;

/// <summary>A read-only snapshot of a remote vault's manifest with on-demand SFTP file access.</summary>
/// <remarks>Each vault reuses its SSH connection. Open a new vault to refresh the tree.</remarks>
[UnsupportedOSPlatform("browser")]
public partial class SftpRemoteVault : IDisposable
{
	private SftpConnection? _connection;

	/// <summary>Connects to the pinned server and reads the manifest without downloading any vault files.</summary>
	/// <exception cref="ArgumentException">The configuration is invalid.</exception>
	/// <exception cref="AuthenticationException">The server host key is untrusted.</exception>
	/// <exception cref="UnauthorizedAccessException">SSH authentication failed.</exception>
	/// <exception cref="InvalidDataException">The vault manifest is missing, inaccessible or invalid.</exception>
	/// <exception cref="IOException">The SSH connection could not be established.</exception>
	public static Task<SftpRemoteVault> OpenAsync(SftpVaultOptions options, CancellationToken cancellationToken = default)
		=> OpenCoreAsync(options, static async (connection, ct) =>
		{
			await using Stream stream = await connection.OpenReadAsync(RemoteVaultManifest.ManifestFileName, ct)
				.ConfigureAwait(false);
			return await FromManifestAsync(stream, connection.OpenReadAsync, ct).ConfigureAwait(false);
		}, cancellationToken);

	private protected static async Task<TVault> OpenCoreAsync<TVault>(SftpVaultOptions options,
		Func<SftpConnection, CancellationToken, Task<TVault>> initialize, CancellationToken cancellationToken)
		where TVault : SftpRemoteVault
	{
		ArgumentNullException.ThrowIfNull(options);
		options.Validate();
		cancellationToken.ThrowIfCancellationRequested();
		SftpConnection connection = new(options);
		try
		{
			await connection.ConnectAsync(cancellationToken).ConfigureAwait(false);
			TVault vault = await initialize(connection, cancellationToken).ConfigureAwait(false);
			vault._connection = connection;
			return vault;
		}
		catch
		{
			connection.Dispose();
			throw;
		}
	}

	/// <summary>Stops new operations and closes the shared connection after active operations and streams finish.</summary>
	public void Dispose() => _connection?.Dispose();
}
