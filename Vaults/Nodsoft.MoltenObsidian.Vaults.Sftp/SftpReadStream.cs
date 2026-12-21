using Tmds.Ssh;

namespace Nodsoft.MoltenObsidian.Vaults.Sftp;

// SftpFile advertises CanWrite even for read-only handles. Expose only read operations
// and keep the shared connection alive for the lifetime of this handle.
internal sealed class SftpReadStream(SftpFile file, string path, Action release) : Stream
{
	private Action? _release = release;

	public override bool CanRead => _release is not null;
	public override bool CanSeek => CanRead && file.CanSeek;
	public override bool CanWrite => false;
	public override long Length => file.Length;
	public override long Position { get => file.Position; set => file.Position = value; }
	public override long Seek(long offset, SeekOrigin origin) => file.Seek(offset, origin);

	public override int Read(byte[] buffer, int offset, int count) =>
		ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

	public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
		ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

	public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
	{
		try
		{
			return await file.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception error) when (error is SshException or IOException)
		{
			throw new IOException($"Could not read SFTP vault file '{path}'.");
		}
	}

	public override void Flush() { }
	public override void SetLength(long value) => throw new NotSupportedException();
	public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

	protected override void Dispose(bool disposing)
	{
		if (disposing && Interlocked.Exchange(ref _release, null) is { } releaseHandle)
		{
			try { file.Dispose(); }
			finally { releaseHandle(); }
		}
		base.Dispose(disposing);
	}
}
