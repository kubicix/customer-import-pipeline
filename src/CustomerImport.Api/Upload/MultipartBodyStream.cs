namespace CustomerImport.Api.Upload;

/// <summary>
/// The file part's body, read-only. It passes every read to MultipartReader's stream and changes only the failure: a
/// body that is cut off or malformed surfaces as InvalidUploadException (a 400) instead of a raw IOException. Only
/// reads of the request are guarded here; whatever the caller does with the bytes (storing them) is not.
/// </summary>
internal sealed class MultipartBodyStream(Stream inner) : Stream
{
    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        try
        {
            return inner.Read(buffer, offset, count);
        }
        catch (Exception ex) when (MultipartFileReader.IsMalformedBody(ex))
        {
            throw MultipartFileReader.MalformedBody(ex);
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        try
        {
            return await inner.ReadAsync(buffer, cancellationToken);
        }
        catch (Exception ex) when (MultipartFileReader.IsMalformedBody(ex))
        {
            throw MultipartFileReader.MalformedBody(ex);
        }
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
