using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace Nodsoft.MoltenObsidian.Tool.Tests;

/// <summary>One passive FTP session, with an optional TLS upgrade and a separate data socket per file.</summary>
internal sealed class LoopbackFtpServer : IAsyncDisposable
{
	private const string Folder = "/batch/My Vault";
	private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
	private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(30));
	private readonly Task _session;
	private readonly bool _expectRejection;
	private readonly Dictionary<string, byte[]> _files = new()
	{
		["Docs/My note.md"] = "# Original\r\n"u8.ToArray(),
		["image.bin"] = [0, 255, 128, 13, 10]
	};

	public Uri ManifestUri { get; }
	public X509Certificate2? Certificate { get; }
	public bool AttemptedTls { get; private set; }
	public bool AttemptedLogin { get; private set; }
	public int EncryptedTransfers { get; private set; }
	public List<string> Transfers { get; } = [];

	public LoopbackFtpServer(bool tls = false, string? failAfterData = null, bool expectRejection = false)
	{
		_files["index.json"] = JsonSerializer.SerializeToUtf8Bytes(new
		{
			name = "My Vault",
			files = _files.Select(pair => new { path = pair.Key, size = pair.Value.Length })
		});
		if (tls)
		{
			using RSA key = RSA.Create(2048);
			CertificateRequest request = new("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			SubjectAlternativeNameBuilder names = new();
			names.AddIpAddress(IPAddress.Loopback);
			request.CertificateExtensions.Add(names.Build());
			using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
			// Schannel cannot use an ephemeral private key for server authentication.
			Certificate = OperatingSystem.IsWindows()
				? X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.DefaultKeySet)
				: new X509Certificate2(cert);
		}
		_listener.Start();
		ManifestUri = new($"{(tls ? "ftps" : "ftp")}://test%40vault:pass%3Aword@{_listener.LocalEndpoint}/batch/My%20Vault/index.json");
		_expectRejection = expectRejection;
		_session = ServeAsync(failAfterData, _stop.Token);
	}

	private async Task ServeAsync(string? failAfterData, CancellationToken ct)
	{
		using TcpClient connection = await _listener.AcceptTcpClientAsync(ct);
		using TcpListener passive = new(IPAddress.Loopback, 0);
		passive.Start();
		int port = ((IPEndPoint)passive.LocalEndpoint).Port;
		Stream control = connection.GetStream();
		await using SslStream? secure = Certificate is null ? null : new(control);
		StreamReader commands = new(control);
		string folder = "/";
		bool encryptData = false;
		ValueTask Reply(string line) => control.WriteAsync(Encoding.UTF8.GetBytes(line + "\r\n"), ct);

		await Reply("220 Test FTP");
		while (await commands.ReadLineAsync(ct) is { } line)
		{
			string[] parts = line.Split(' ', 2);
			string argument = parts.Length == 2 ? parts[1] : "";
			string path = argument.StartsWith('/') ? argument : folder.TrimEnd('/') + "/" + argument;
			byte[]? bytes = path.StartsWith(Folder + "/", StringComparison.Ordinal)
				? _files.GetValueOrDefault(path[(Folder.Length + 1)..]) : null;
			switch (parts[0])
			{
				case "AUTH" when argument == "TLS" && secure is not null:
					AttemptedTls = true;
					await Reply("234 Begin TLS");
					await secure.AuthenticateAsServerAsync(new() { ServerCertificate = Certificate }, ct);
					control = secure;
					commands = new(control);
					break;
				case "USER":
					AttemptedLogin = true;
					await Reply(argument == "test@vault" && (secure is null || secure.IsAuthenticated) ? "331 Password" : "530 Invalid login");
					break;
				case "PASS": await Reply(argument == "pass:word" ? "230 Logged in" : "530 Invalid password"); break;
				case "PBSZ": case "TYPE": case "OPTS": case "NOOP": await Reply("200 OK"); break;
				case "PROT" when argument == "P": encryptData = true; await Reply("200 Private"); break;
				case "FEAT": await Reply("211-Features\r\n UTF8\r\n SIZE\r\n EPSV\r\n211 End"); break;
				case "SYST": await Reply("215 UNIX Type: L8"); break;
				case "PWD": await Reply($"257 \"{folder}\""); break;
				case "CWD" when path == Folder: folder = path; await Reply("250 Changed"); break;
				case "SIZE" when bytes is not null: await Reply($"213 {bytes.Length}"); break;
				case "EPSV": await Reply($"229 Entering Extended Passive Mode (|||{port}|)"); break;
				case "PASV": await Reply($"227 Entering Passive Mode (127,0,0,1,{port / 256},{port % 256})"); break;
				case "RETR" when bytes is not null:
					string file = path[(Folder.Length + 1)..];
					Transfers.Add(file);
					await Reply("150 Opening data connection");
					using (TcpClient data = await passive.AcceptTcpClientAsync(ct))
					{
						if (encryptData)
						{
							await using SslStream encrypted = new(data.GetStream());
							await encrypted.AuthenticateAsServerAsync(new() { ServerCertificate = Certificate }, ct);
							await encrypted.WriteAsync(bytes, ct);
							EncryptedTransfers++;
						}
						else await data.GetStream().WriteAsync(bytes, ct);
					}
					await Reply(file == failAfterData ? "426 Transfer aborted" : "226 Transfer complete");
					break;
				case "QUIT": await Reply("221 Goodbye"); return;
				default: await Reply("550 Not available"); break;
			}
		}
	}

	public async ValueTask DisposeAsync()
	{
		await _stop.CancelAsync();
		try { await _session; }
		catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
		// The TLS rejection can arrive during the handshake or on the first encrypted read.
		catch (Exception e) when (_expectRejection && AttemptedTls && !AttemptedLogin && e is AuthenticationException or IOException) { }
		finally
		{
			_listener.Dispose();
			Certificate?.Dispose();
			_stop.Dispose();
		}
	}
}
