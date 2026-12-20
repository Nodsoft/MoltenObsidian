using System.Net.Sockets;
using System.Security.Authentication;
using Nodsoft.MoltenObsidian.Manifest;
using Tmds.Ssh;

namespace Nodsoft.MoltenObsidian.Vaults.Sftp;

/// <summary>Shares a single multiplexed SFTP client across independent read handles.</summary>
internal sealed class SftpConnection : IDisposable
{
	private readonly SftpClient _client;
	private readonly string _root;
	private readonly Lock _gate = new();
	private int _activeReads;
	private bool _disposed;
	private volatile HostTrust _hostTrust;

	private enum HostTrust { Unknown, Trusted, Rejected }

	public SftpConnection(SftpVaultOptions options)
	{
		_root = options.RootPath.TrimEnd('/') + "/";
		string pin = options.HostKeyFingerprint;
		Credential credential = options.PrivateKeyPath is string path
			? new PrivateKeyCredential(path, options.PrivateKeyPassphrase)
			: new PasswordCredential(options.Password!);
		_client = new SftpClient(new SshClientSettings
		{
			HostName = options.Host,
			Port = options.Port,
			UserName = options.Username,
			Credentials = [credential],
			NonInteractive = true,
			AutoReconnect = true,
			// A known_hosts match would skip the callback. Require the supplied pin on every connection.
			UserKnownHostsFilePaths = [],
			GlobalKnownHostsFilePaths = [],
			HostAuthentication = (context, _) =>
			{
				bool trusted = "SHA256:" + context.ConnectionInfo.ServerKey.Key.SHA256FingerPrint == pin;
				_hostTrust = trusted ? HostTrust.Trusted : HostTrust.Rejected;
				return ValueTask.FromResult(trusted);
			}
		});
	}

	public async Task ConnectAsync(CancellationToken cancellationToken)
	{
		try
		{
			await _client.ConnectAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (SshException error)
		{
			throw ConnectionError(error);
		}
	}

	// Do not propagate server messages or key loader exceptions, even as inner exceptions.
	private Exception ConnectionError(SshException error) => error.GetBaseException() switch
	{
		SocketException or TimeoutException or EndOfStreamException or SshConnectionClosedException =>
			new IOException("The SFTP connection failed."),
		_ when _hostTrust == HostTrust.Rejected => new AuthenticationException("SFTP host key verification failed."),
		_ when _hostTrust == HostTrust.Trusted && error is SshConnectionException =>
			new UnauthorizedAccessException("SFTP authentication failed. Check the username and credentials."),
		_ => new IOException("Could not establish the SFTP connection.")
	};

	public ValueTask<Stream> OpenReadAsync(string path) => OpenReadAsync(path, CancellationToken.None);

	public async ValueTask<Stream> OpenReadAsync(string path, CancellationToken cancellationToken)
	{
		lock (_gate)
		{
			ObjectDisposedException.ThrowIf(_disposed, typeof(SftpRemoteVault));
			_activeReads++;
		}

		try
		{
			SftpFile file = await OpenFileAsync(path, cancellationToken).ConfigureAwait(false);
			return new SftpReadStream(file, path, Release);
		}
		catch
		{
			Release();
			throw;
		}
	}

	private async ValueTask<SftpFile> OpenFileAsync(string path, CancellationToken cancellationToken)
	{
		string remotePath = _root + path;
		try
		{
			// LSTAT only checks the final segment. Walk from the server root, including
			// the configured directory and the manifest, before opening any content.
			for (int slash = remotePath.IndexOf('/', 1); slash >= 0; slash = remotePath.IndexOf('/', slash + 1))
				await CheckTypeAsync(remotePath[..slash], UnixFileType.Directory, cancellationToken).ConfigureAwait(false);
			await CheckTypeAsync(remotePath, UnixFileType.RegularFile, cancellationToken).ConfigureAwait(false);

			return await _client.OpenFileAsync(remotePath, FileAccess.Read, new FileOpenOptions { CacheLength = true, Seekable = true },
				cancellationToken).ConfigureAwait(false) ?? throw new FileNotFoundException();
		}
		catch (SshException error)
		{
			throw ConnectionError(error);
		}
		catch (Exception error) when (error is IOException or UnauthorizedAccessException)
		{
			if (path == RemoteVaultManifest.ManifestFileName)
				throw new InvalidDataException("Could not open the SFTP vault manifest.");
			throw error switch
			{
				FileNotFoundException or SftpException { Error: SftpError.NoSuchFile } =>
					new FileNotFoundException($"SFTP vault file '{path}' was not found.", path),
				UnauthorizedAccessException or SftpException { Error: SftpError.PermissionDenied } =>
					new UnauthorizedAccessException($"Access to SFTP vault file '{path}' was denied."),
				_ => new IOException($"Could not open SFTP vault file '{path}'.")
			};
		}
	}

	private async ValueTask CheckTypeAsync(string path, UnixFileType expected, CancellationToken cancellationToken)
	{
		var attributes = await _client.GetAttributesAsync(path, followLinks: false, filter: [], cancellationToken)
			.ConfigureAwait(false) ?? throw new FileNotFoundException();
		if (attributes.FileType != expected)
			throw new UnauthorizedAccessException();
	}

	private void Release()
	{
		lock (_gate)
		{
			if (--_activeReads != 0 || !_disposed) return;
		}
		_client.Dispose();
	}

	public void Dispose()
	{
		lock (_gate)
		{
			if (_disposed) return;
			_disposed = true;
			if (_activeReads != 0) return;
		}
		_client.Dispose();
	}
}
