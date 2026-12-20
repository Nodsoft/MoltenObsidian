using System.Net.Sockets;
using System.Security.Authentication;
using Nodsoft.MoltenObsidian.Manifest;
using Tmds.Ssh;

namespace Nodsoft.MoltenObsidian.Vaults.Sftp;

/// <summary>Shares a single multiplexed SFTP client across streams and directory operations.</summary>
internal sealed partial class SftpConnection : IDisposable
{
	private readonly SftpClient _client;
	private readonly string _root;
	private readonly Lock _gate = new();
	private int _activeOperations;
	private bool _disposed;
	private volatile HostTrust _hostTrust;

	private enum HostTrust { Unknown, Trusted, Rejected }

	public string RootName { get; }

	public SftpConnection(SftpVaultOptions options)
	{
		string root = options.RootPath.TrimEnd('/');
		RootName = root.Length == 0 ? "Vault" : root[(root.LastIndexOf('/') + 1)..];
		_root = root + "/";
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
		Acquire();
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
			var attributes = await InspectAsync(path, cancellationToken).ConfigureAwait(false)
				?? throw new FileNotFoundException();
			if (attributes.FileType != UnixFileType.RegularFile)
				throw new UnauthorizedAccessException();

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
				FileNotFoundException or DirectoryNotFoundException or SftpException { Error: SftpError.NoSuchFile } =>
					new FileNotFoundException($"SFTP vault file '{path}' was not found.", path),
				UnauthorizedAccessException or SftpException { Error: SftpError.PermissionDenied } =>
					new UnauthorizedAccessException($"Access to SFTP vault file '{path}' was denied."),
				_ => new IOException($"Could not open SFTP vault file '{path}'.")
			};
		}
	}

	// LSTAT only checks the final segment. Validate each parent, including the configured root.
	public async ValueTask<FileEntryAttributes?> InspectAsync(string path, CancellationToken cancellationToken = default)
	{
		string remotePath = path.Length == 0 && _root != "/" ? _root[..^1] : _root + path;
		for (int slash = remotePath.IndexOf('/', 1); slash >= 0; slash = remotePath.IndexOf('/', slash + 1))
		{
			var parent = await StatAsync(remotePath[..slash], cancellationToken).ConfigureAwait(false);
			if (parent is null) throw new DirectoryNotFoundException("The SFTP parent directory does not exist.");
			if (parent.FileType != UnixFileType.Directory)
				throw new UnauthorizedAccessException("Expected an SFTP directory.");
		}
		return await StatAsync(remotePath, cancellationToken).ConfigureAwait(false);
	}

	private async ValueTask<FileEntryAttributes?> StatAsync(string remotePath, CancellationToken ct)
	{
		var attributes = await _client.GetAttributesAsync(remotePath, followLinks: false, filter: [], ct)
			.ConfigureAwait(false);
		if (attributes is not null && attributes.FileType is not (UnixFileType.Directory or UnixFileType.RegularFile))
			throw new UnauthorizedAccessException("SFTP links and special files are not allowed.");
		return attributes;
	}

	private void Acquire()
	{
		lock (_gate)
		{
			ObjectDisposedException.ThrowIf(_disposed, typeof(SftpRemoteVault));
			_activeOperations++;
		}
	}

	private void Release()
	{
		lock (_gate)
		{
			if (--_activeOperations != 0 || !_disposed) return;
		}
		_client.Dispose();
	}

	public void Dispose()
	{
		lock (_gate)
		{
			if (_disposed) return;
			_disposed = true;
			if (_activeOperations != 0) return;
		}
		_client.Dispose();
	}
}
