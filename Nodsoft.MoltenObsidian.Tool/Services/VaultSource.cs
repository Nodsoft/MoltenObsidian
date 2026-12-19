using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using FluentFTP;
using Nodsoft.MoltenObsidian.Manifest;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.Ftp;
using Nodsoft.MoltenObsidian.Vaults.Http;

namespace Nodsoft.MoltenObsidian.Tool.Services;

/// <summary>Owns the file watcher or connection used by a command until it finishes reading the vault.</summary>
internal sealed class VaultSource(IVault vault, IDisposable owner, RemoteVaultManifest? manifest = null) : IAsyncDisposable
{
	private static readonly JsonSerializerOptions ManifestOptions = CreateManifestOptions();

	public IVault Vault { get; } = vault;
	public RemoteVaultManifest? Manifest { get; } = manifest;

	public ValueTask DisposeAsync()
	{
		if (owner is IAsyncDisposable asyncOwner) return asyncOwner.DisposeAsync();
		owner.Dispose();
		return ValueTask.CompletedTask;
	}

	public static Task<VaultSource> OpenRemoteAsync(Uri uri, bool excludeObsidian, CancellationToken ct)
	{
		if (uri.AbsolutePath.EndsWith('/')) uri = new(uri, RemoteVaultManifest.ManifestFileName);

		return uri.Scheme switch
		{
			"http" or "https" => OpenHttpAsync(uri, excludeObsidian, ct),
			"ftp" or "ftps" => OpenFtpAsync(uri, CreateFtpClient(uri), excludeObsidian, ct),
			_ => throw new ArgumentException("Unsupported vault URL scheme.", nameof(uri))
		};
	}

	private static async Task<VaultSource> OpenHttpAsync(Uri uri, bool excludeObsidian, CancellationToken ct)
	{
		// The vault needs the final manifest directory as its base address. Share connections
		// and cookies while keeping the vault client unused until that address is known.
		ManifestHttpHandler handler = new();
		HttpClient client = new(handler);
		try
		{
			using HttpClient loader = new(handler, disposeHandler: false);
			var manifest = PrepareManifest(await loader.GetFromJsonAsync<RemoteVaultManifest>(uri, ManifestOptions, ct), excludeObsidian);
			client.BaseAddress = new(handler.ManifestUri ?? uri, ".");
			return new(HttpRemoteVault.FromManifest(manifest, client), client, manifest);
		}
		catch
		{
			client.Dispose();
			throw;
		}
	}

	// Capture the first response's final URI while retaining GetFromJsonAsync's streaming,
	// timeout and response-size checks. Later file redirects must not change the vault root.
	private sealed class ManifestHttpHandler : HttpClientHandler
	{
		public Uri? ManifestUri { get; private set; }

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
		{
			var response = await base.SendAsync(request, ct);
			ManifestUri ??= response.RequestMessage?.RequestUri;
			return response;
		}
	}

	internal static AsyncFtpClient CreateFtpClient(Uri uri)
	{
		int port = uri.Port == -1 ? 21 : uri.Port;
		string[] credentials = uri.UserInfo.Split(':', 2);
		AsyncFtpClient client = uri.UserInfo.Length == 0
			? new(uri.IdnHost, port)
			: new(uri.IdnHost, Decode(credentials[0]), credentials.Length == 2 ? Decode(credentials[1]) : "", port);
		if (uri.Scheme == "ftps")
		{
			// Auto permits a plaintext fallback when AUTH TLS fails.
			client.Config.EncryptionMode = port == 990 ? FtpEncryptionMode.Implicit : FtpEncryptionMode.Explicit;
			client.Config.DataConnectionEncryption = true;
		}
		return client;
	}

	internal static async Task<VaultSource> OpenFtpAsync(Uri uri, AsyncFtpClient client, bool excludeObsidian, CancellationToken ct)
	{
		try
		{
			string path = Decode(uri.AbsolutePath);
			int slash = path.LastIndexOf('/');
			await client.Connect(ct);
			await client.SetWorkingDirectory(slash == 0 ? "/" : path[..slash], ct);
			byte[] bytes = await client.DownloadBytes(path[(slash + 1)..], ct)
				?? throw new InvalidDataException("Failed to download the vault manifest.");
			var manifest = PrepareManifest(JsonSerializer.Deserialize<RemoteVaultManifest>(bytes, ManifestOptions), excludeObsidian);
			return new(FtpRemoteVault.FromManifest(manifest, client), client, manifest);
		}
		catch
		{
			await client.DisposeAsync();
			throw;
		}
	}

	private static string Decode(string component)
	{
		string value = Uri.UnescapeDataString(component);
		if (value.Any(char.IsControl)) throw new ArgumentException("Invalid control character in FTP URL.");
		return value;
	}

	private static JsonSerializerOptions CreateManifestOptions()
	{
		// An unrelated JSON object must not silently become an empty vault.
		var resolver = new DefaultJsonTypeInfoResolver();
		resolver.Modifiers.Add(info =>
		{
			if (info.Type == typeof(RemoteVaultManifest))
				info.Properties.Single(property => property.Name == "files").IsRequired = true;
		});
		return new(JsonSerializerDefaults.Web) { TypeInfoResolver = resolver };
	}

	private static RemoteVaultManifest PrepareManifest(RemoteVaultManifest? manifest, bool excludeObsidian)
	{
		if (manifest?.Files is null) throw new InvalidDataException("Missing vault manifest or file list.");
		List<ManifestFile> selected = [];
		foreach (var file in manifest.Files)
		{
			if (string.IsNullOrEmpty(file.Path) || file.Path.Contains('\\') || file.Path.Any(char.IsControl))
				throw new InvalidDataException("Unsafe file path in vault manifest.");
			string[] parts = file.Path.Split('/');
			// Reject drive designators on every platform. Other colons can be ordinary POSIX filenames.
			if (parts.Any(part => part is "" or "." or ".." ||
			                      (part.Length >= 2 && char.IsAsciiLetter(part[0]) && part[1] == ':')))
				throw new InvalidDataException("Unsafe file path in vault manifest.");
			if (excludeObsidian && parts.Contains(".obsidian", StringComparer.OrdinalIgnoreCase)) continue;
			selected.Add(file);
		}
		return new() { Name = manifest.Name, Files = selected, PageTrees = manifest.PageTrees };
	}
}
