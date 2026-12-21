#if NET11_0_OR_GREATER
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using FxSsh;
using FxSsh.Algorithms;
using FxSsh.Services;
using FxSsh.Services.Sftp;
using Nodsoft.MoltenObsidian.Manifest;
using Nodsoft.MoltenObsidian.Vaults.Sftp;

namespace Nodsoft.MoltenObsidian.Tests.Vaults.Sftp;

/// <summary>Loopback SFTP server with a read-only virtual vault or an isolated, writable directory.</summary>
internal sealed class SftpServerFixture : ISftpFileSystem, IAsyncDisposable, IDisposable
{
	public const string Root = "/srv/handbook";
	public const string ManifestPath = Root + "/" + RemoteVaultManifest.ManifestFileName;
	public const string Note = "Guides/Start.md";
	public const string Image = "Guides/map.png";

	private readonly SshServer _server;
	private readonly DirectoryInfo? _storage;
	private readonly LocalFileSystem? _disk;
	private LocalFileSystem Disk => _disk ?? throw new NotSupportedException();
	private readonly string _password = Guid.NewGuid().ToString("N");
	private readonly string _fingerprint;
	private int _connections;
	private int _authenticationAttempts;

	public int Connections => Volatile.Read(ref _connections);
	public int AuthenticationAttempts => Volatile.Read(ref _authenticationAttempts);
	public TaskCompletionSource Disconnected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
	public byte[]? AuthorizedKey { get; set; }
	public string? Symlink { get; set; }
	public string? FailRead { get; set; }
	public string? FailNextRenameTo { get; set; }
	public string? FailRemoveDirectory { get; set; }
	public string? CaseInsensitiveDirectory { get; set; }
	public bool DenyWrites { get; set; }
	public bool OmitOwnership { get; set; }
	public PosixAccess Access { get; init; } = new();
	public string VaultDirectory => Path.GetFullPath(Path.Join(_storage!.FullName, Root));
	public ConcurrentQueue<string> Opens { get; } = new();
	public Dictionary<string, byte[]> Files { get; } = new()
	{
		[Root + "/" + Note] = "# Welcome"u8.ToArray(),
		[Root + "/" + Image] = [137, 80, 78, 71, 13, 10, 26, 10, 0, 255],
		[Root + "/private.md"] = "Unlisted"u8.ToArray()
	};

	public SftpServerFixture(bool writable = false)
	{
		if (writable)
		{
			_storage = Directory.CreateTempSubdirectory("molten-sftp-vault-");
			Directory.CreateDirectory(VaultDirectory);
			_disk = new LocalFileSystem(_storage.FullName);
		}
		else Publish(Note, Image);
		using EcdsaKey key = new("nistp256", "");
		_fingerprint = "SHA256:" + key.GetFingerprint().TrimEnd('=');
		// FxSsh doesn't expose its bound port. Retry if another listener claims it.
		for (int attempt = 0; ; attempt++)
		{
			using TcpListener probe = new(IPAddress.Loopback, 0);
			probe.Start();
			int port = ((IPEndPoint)probe.LocalEndpoint).Port;
			probe.Stop();
			_server = new(new StartingInfo(IPAddress.Loopback, port, "SSH-2.0-Test"));
			_server.AddHostKey(key.Name, key.ExportKey());
			_server.ConnectionAccepted += OnConnection;
			try
			{
				_server.Start();
				break;
			}
			catch (SocketException e) when (e.SocketErrorCode == SocketError.AddressAlreadyInUse && attempt < 3)
			{
				_server.Dispose();
			}
		}
	}

	public void Publish(params string[] paths) => Files[ManifestPath] = JsonSerializer.SerializeToUtf8Bytes(
		new RemoteVaultManifest { Name = "Handbook", Files = paths.Select(path => new ManifestFile { Path = path }).ToArray() },
		JsonSerializerOptions.Web);

	public SftpVaultOptions Options()
	{
		SftpVaultOptions options = new();
		Configure(options);
		return options;
	}

	public void Configure(SftpVaultOptions options)
	{
		options.Host = "127.0.0.1";
		options.Port = _server.StartingInfo.Port;
		options.Username = "docs-reader";
		options.Password = _password;
		options.HostKeyFingerprint = _fingerprint;
		options.RootPath = Root;
	}

	private void OnConnection(object? sender, Session session)
	{
		Interlocked.Increment(ref _connections);
		session.Disconnected += (_, _) => Disconnected.TrySetResult();
		session.ServiceRegistered += (_, service) =>
		{
			if (service is UserAuthService auth)
			{
				auth.UserAuth += (_, args) =>
				{
					Interlocked.Increment(ref _authenticationAttempts);
					args.Result = args.Username == "docs-reader" && (args.Password == _password ||
						AuthorizedKey is not null && AuthorizedKey.AsSpan().SequenceEqual(args.Key));
				};
			}
			else if (service is ConnectionService connection)
			{
				connection.SubsystemRequested += (_, args) =>
				{
					if (args.Name != "sftp") return;
					args.Agreed = true;
					new SftpService(this, readOnly: _disk is null || DenyWrites).Attach(args.Channel);
				};
			}
		};
	}

	public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

	public async ValueTask DisposeAsync()
	{
		try { await _server.DisposeAsync().ConfigureAwait(false); }
		finally { _storage?.Delete(recursive: true); }
	}

	public string RealPath(string path) => path == "." ? "/" : path;

	public SftpFileAttributes GetAttributes(string path, bool followLinks)
	{
		// Simulate case-insensitive lookup while READDIR preserves the actual spelling.
		if (CaseInsensitiveDirectory is { } directory && path.Equals(directory, StringComparison.OrdinalIgnoreCase))
			path = directory;
		// Only LSTAT can identify the link. Ordinary STAT and OPEN see its target.
		if (!followLinks && path == Symlink) return new() { Permissions = 0xA1FF };
		if (_disk is not null)
		{
			var attributes = _disk.GetAttributes(path, followLinks);
			Access.Apply(path, attributes);
			if (OmitOwnership) attributes.UserId = attributes.GroupId = null;
			return attributes;
		}
		if (path is "/" or "/srv" or Root or Root + "/Guides") return new() { Permissions = 0x41ED };
		return FileAttributes(FindFile(path));
	}

	private byte[] FindFile(string path) => Files.GetValueOrDefault(path) ?? throw new FileNotFoundException(path);
	private static SftpFileAttributes FileAttributes(byte[] bytes) => new() { Size = (ulong)bytes.Length, Permissions = 0x81A4 };

	public ISftpFileHandle OpenFile(string path, SftpOpenFlags flags, SftpFileAttributes attributes)
	{
		Opens.Enqueue(path);
		if (_disk is null) return new Handle(FindFile(path), path == FailRead);
		var handle = _disk.OpenFile(path, flags, attributes);
		if (flags.HasFlag(SftpOpenFlags.Create))
			Access.Files[path] = ((attributes?.Permissions ?? 0x1B6u) & 0x1C0u, 1000, 1000); // Apply umask 0077.
		return new PosixHandle(handle, path, Access);
	}

	// Simulate POSIX permissions across OPEN, FSTAT, FSETSTAT, LSTAT and RENAME on any host OS.
	internal sealed class PosixAccess
	{
		public ConcurrentDictionary<string, (uint Mode, uint Owner, uint Group)> Files { get; } = new();
		public bool IgnoreMode { get; init; }
		public bool IgnoreOwner { get; init; }
		public bool IgnoreGroup { get; init; }
		public int AttributeWrites { get; set; }
		public int Renames { get; set; }

		public void Apply(string path, SftpFileAttributes attributes)
		{
			// A disk-backed fixture on Windows has no POSIX IDs of its own.
			bool known = Files.TryGetValue(path, out var file);
			attributes.UserId = known ? file.Owner : 1000;
			attributes.GroupId = known ? file.Group : 1000;
			if (known) attributes.Permissions = 0x8000 | file.Mode;
		}
	}

	private sealed class PosixHandle(ISftpFileHandle handle, string path, PosixAccess access) : ISftpFileHandle
	{
		public int Read(long offset, Span<byte> buffer) => handle.Read(offset, buffer);
		public void Write(long offset, ReadOnlySpan<byte> data) => handle.Write(offset, data);
		public void Dispose() => handle.Dispose();

		public SftpFileAttributes GetAttributes()
		{
			var attributes = handle.GetAttributes();
			access.Apply(path, attributes);
			return attributes;
		}

		public void SetAttributes(SftpFileAttributes attributes)
		{
			access.AttributeWrites++;
			var file = access.Files[path];
			if (!access.IgnoreMode && attributes.Permissions is { } mode) file.Mode = mode & 0x1FF;
			if (!access.IgnoreOwner && attributes.UserId is { } owner) file.Owner = owner;
			if (!access.IgnoreGroup && attributes.GroupId is { } group) file.Group = group;
			access.Files[path] = file;
		}
	}

	private sealed class Handle(byte[] bytes, bool failRead) : ISftpFileHandle
	{
		public int Read(long offset, Span<byte> buffer)
		{
			if (failRead) throw new IOException("SFTP read failed.");
			if (offset >= bytes.Length) return 0;
			int count = Math.Min(buffer.Length, bytes.Length - (int)offset);
			bytes.AsSpan((int)offset, count).CopyTo(buffer);
			return count;
		}

		public SftpFileAttributes GetAttributes() => FileAttributes(bytes);
		public void Dispose() { }
		public void Write(long offset, ReadOnlySpan<byte> data) => throw new NotSupportedException();
		public void SetAttributes(SftpFileAttributes attributes) => throw new NotSupportedException();
	}

	public ISftpDirectoryHandle OpenDirectory(string path) =>
		new DirectoryHandle(Disk.OpenDirectory(path), path.TrimEnd('/'), Symlink, OmitOwnership);

	private sealed class DirectoryHandle(ISftpDirectoryHandle handle, string path, string? link, bool omitOwnership) : ISftpDirectoryHandle
	{
		public SftpFileEntry[] ReadEntries(int maxCount)
		{
			var entries = handle.ReadEntries(maxCount);
			foreach (var entry in entries)
			{
				// Supply OpenSSH-style READDIR metadata on platforms without POSIX ownership.
				entry.Attributes.UserId = omitOwnership ? null : 1000;
				entry.Attributes.GroupId = omitOwnership ? null : 1000;
				entry.Attributes.Size ??= 0;
				// Report the same simulated link as LSTAT without requiring Windows symlink privileges.
				if (path + "/" + entry.FileName == link) entry.Attributes.Permissions = 0xA1FF;
			}
			return entries;
		}

		public void Dispose() => handle.Dispose();
	}

	public void Rename(string oldPath, string newPath)
	{
		if (newPath == FailNextRenameTo)
		{
			FailNextRenameTo = null;
			throw new IOException("Cannot install " + newPath);
		}
		Disk.Rename(oldPath, newPath);
		Access.Renames++;
		if (Access.Files.TryRemove(oldPath, out var file)) Access.Files[newPath] = file;
	}

	public void SetAttributes(string path, SftpFileAttributes attributes) => Disk.SetAttributes(path, attributes);
	public void RemoveFile(string path)
	{
		Disk.RemoveFile(path);
		Access.Files.TryRemove(path, out _);
	}
	public void MakeDirectory(string path, SftpFileAttributes attributes) => Disk.MakeDirectory(path, attributes);
	public void RemoveDirectory(string path)
	{
		if (path == FailRemoveDirectory) throw new IOException("Cannot remove " + path);
		Disk.RemoveDirectory(path);
	}
}
#endif
