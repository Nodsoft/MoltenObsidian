using System.Security.Cryptography;
using Nodsoft.MoltenObsidian.Manifest;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.Ftp.Data;
using Nodsoft.MoltenObsidian.Vaults.Http.Data;

namespace Nodsoft.MoltenObsidian.Tool.Services;

/// <summary>Checks remote files as the archive writer consumes them, without another download.</summary>
internal sealed class VerifiedVault(IVault vault, RemoteVaultManifest manifest, CancellationToken ct = default) : IVault
{
	public string Name => vault.Name;
	public IVaultFolder Root => vault.Root;
	public IReadOnlyDictionary<string, IVaultFolder> Folders => vault.Folders;
	public IReadOnlyDictionary<string, IVaultNote> Notes => vault.Notes;
	public event IVault.VaultUpdateEventHandler VaultUpdate
	{
		add => vault.VaultUpdate += value;
		remove => vault.VaultUpdate -= value;
	}

	public IReadOnlyDictionary<string, IVaultFile> Files { get; } = manifest.Files.ToDictionary(
		f => f.Path, f => (IVaultFile)new VerifiedFile(vault.Files[f.Path], f, ct), StringComparer.Ordinal);

	private sealed class VerifiedFile(IVaultFile file, ManifestFile expected, CancellationToken ct) : IVaultFile
	{
		public string Name => file.Name;
		public string Path => file.Path;
		public string ContentType => file.ContentType;
		public IVaultFolder? Parent => file.Parent;
		public IVault Vault => file.Vault;

		public async ValueTask<Stream> OpenReadAsync()
		{
			Stream input = file switch
			{
				HttpRemoteFile http => await http.OpenReadAsync(ct),
				FtpRemoteFile ftp => await ftp.OpenReadAsync(ct),
				_ => await file.OpenReadAsync()
			};
			return expected is { Size: null, Hash: null } ? input : new VerifyingStream(input, expected);
		}
	}

	// Always read to EOF, even if the server advertises a different length.
	private sealed class VerifyingStream(Stream input, ManifestFile expected) : Stream
	{
		private readonly IncrementalHash? _hash = expected.Hash is null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		private long _size;
		private bool _verified;

		private int Check(ReadOnlySpan<byte> buffer, int read)
		{
			if (buffer.IsEmpty || _verified) return read;
			_size += read;
			if (_size > expected.Size || (read == 0 && expected.Size.HasValue && expected.Size != _size))
				throw new InvalidDataException($"Size mismatch for '{expected.Path}'. Regenerate the vault manifest.");

			if (read > 0)
				_hash?.AppendData(buffer[..read]);
			else
			{
				if (_hash is not null && Convert.ToBase64String(_hash.GetHashAndReset()) != expected.Hash)
					throw new InvalidDataException($"SHA-256 mismatch for '{expected.Path}'. Regenerate the vault manifest.");
				_verified = true;
			}
			return read;
		}

		public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		{
			int read = await input.ReadAsync(buffer, cancellationToken);
			return Check(buffer.Span, read);
		}

		public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
			ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

		public override int Read(byte[] buffer, int offset, int count) =>
			Check(buffer.AsSpan(offset, count), input.Read(buffer, offset, count));

		public override async ValueTask DisposeAsync()
		{
			_hash?.Dispose();
			await input.DisposeAsync();
			GC.SuppressFinalize(this);
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				_hash?.Dispose();
				input.Dispose();
			}
			base.Dispose(disposing);
		}

		public override bool CanRead => input.CanRead;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => throw new NotSupportedException();
		public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
		public override void Flush() { }
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
		public override void SetLength(long value) => throw new NotSupportedException();
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}
}
