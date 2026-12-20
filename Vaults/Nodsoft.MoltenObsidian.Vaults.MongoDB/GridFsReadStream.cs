using MongoDB.Driver.GridFS;

namespace Nodsoft.MoltenObsidian.Vaults.MongoDB;

// GridFS defers fetching chunks until Read. A revision can disappear after a successful
// open, so attach the vault path here as well as when opening the file.
internal sealed class GridFsReadStream(Stream source, string path) : Stream
{
	public override bool CanRead => source.CanRead;
	public override bool CanSeek => source.CanSeek;
	public override bool CanWrite => false;
	public override long Length => source.Length;
	public override long Position { get => source.Position; set => source.Position = value; }
	public override long Seek(long offset, SeekOrigin origin) => source.Seek(offset, origin);
	public override void Flush() => source.Flush();
	public override void SetLength(long value) => throw new NotSupportedException();
	public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

	public override int Read(byte[] buffer, int offset, int count)
	{
		try
		{
			return source.Read(buffer, offset, count);
		}
		catch (GridFSChunkException ex)
		{
			throw new IOException($"Could not read the selected GridFS revision of '{path}'.", ex);
		}
	}

	public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
	{
		try
		{
			return await source.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
		}
		catch (GridFSChunkException ex)
		{
			throw new IOException($"Could not read the selected GridFS revision of '{path}'.", ex);
		}
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) source.Dispose();
		base.Dispose(disposing);
	}
}
