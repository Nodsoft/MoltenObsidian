using FluentFTP;

namespace Nodsoft.MoltenObsidian.Vaults.Ftp.Data;

/// <summary>
/// FluentFTP's typed Close methods also consume the final transfer reply on the control connection.
/// Disposing the raw Stream alone can leave a failed transfer unnoticed or its reply pending for the next file.
/// </summary>
internal sealed class FtpReadStream(FtpDataStream inner) : Stream
{
	private bool _closed;

	public override bool CanRead => !_closed && inner.CanRead;
	public override bool CanSeek => false;
	public override bool CanWrite => false;
	public override long Length => inner.Length;
	public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
	public override void Flush() { }
	public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
	public override void SetLength(long value) => throw new NotSupportedException();
	public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
	public override int Read(Span<byte> buffer) => inner.Read(buffer);
	public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
		=> inner.ReadAsync(buffer, offset, count, cancellationToken);
	public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		=> inner.ReadAsync(buffer, cancellationToken);

	protected override void Dispose(bool disposing)
	{
		if (disposing && !_closed)
		{
			_closed = true;
			inner.Close();
		}
		base.Dispose(disposing);
	}

	public override async ValueTask DisposeAsync()
	{
		if (!_closed)
		{
			_closed = true;
			await inner.CloseAsync();
		}
		await base.DisposeAsync();
	}
}
