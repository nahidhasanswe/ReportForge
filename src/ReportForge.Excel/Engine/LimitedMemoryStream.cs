namespace AspNet.Core.ReportForge.Excel;

/// <summary>
/// A memory stream that refuses to grow past the largest workbook allowed, so that a report that turns out larger than
/// expected stops while it is written, not after it has used the memory.
/// </summary>
internal sealed class LimitedMemoryStream(long maximum) : MemoryStream
{
    public bool LimitReached { get; private set; }

    private void Check(long end)
    {
        if (end <= maximum) return;
        LimitReached = true;
        throw new ReportLimitExceededException("MaxOutputBytes", end, maximum);
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        Check(Position + count);
        base.Write(buffer, offset, count);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        Check(Position + buffer.Length);
        base.Write(buffer);
    }

    public override void WriteByte(byte value)
    {
        Check(Position + 1);
        base.WriteByte(value);
    }

    public override void SetLength(long value)
    {
        Check(value);
        base.SetLength(value);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        Write(buffer, offset, count);
        return Task.CompletedTask;
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }
}
