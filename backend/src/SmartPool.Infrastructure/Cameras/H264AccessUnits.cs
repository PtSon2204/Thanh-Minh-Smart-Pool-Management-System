namespace SmartPool.Infrastructure.Cameras;

// FFmpeg phát Annex B theo AUD. Giữ tối đa một frame trong bộ nhớ và phát frame
// khi AUD kế tiếp xuất hiện, nhờ đó không tạo buffer HLS và chỉ trễ một frame.
internal static class H264AccessUnits
{
    private const int ReadBufferBytes = 16 * 1024;
    private const int MaximumAccessUnitBytes = 4 * 1024 * 1024;
    private const int MaximumNalUnitBytes = 4 * 1024 * 1024;
    private static readonly byte[] AnnexBStartCode = [0, 0, 0, 1];

    public static async Task ReadAsync(Stream stream, Action<byte[]> emit, CancellationToken cancellationToken)
    {
        var readBuffer = new byte[ReadBufferBytes];
        using var nalUnit = new MemoryStream();
        using var accessUnit = new MemoryStream();
        var consecutiveZeroBytes = 0;
        var containsVideoNal = false;

        void FlushNalUnit()
        {
            if (nalUnit.Length == 0) return;

            var nalType = nalUnit.GetBuffer()[0] & 31;
            if (nalType == 9 && containsVideoNal)
            {
                emit(accessUnit.ToArray());
                accessUnit.SetLength(0);
                containsVideoNal = false;
            }

            accessUnit.Write(AnnexBStartCode);
            accessUnit.Write(nalUnit.GetBuffer(), 0, (int)nalUnit.Length);
            if (accessUnit.Length > MaximumAccessUnitBytes)
            {
                throw new IOException("Video frame exceeds limit.");
            }

            containsVideoNal |= nalType is 1 or 5;
            nalUnit.SetLength(0);
        }

        int bytesRead;
        while ((bytesRead = await stream.ReadAsync(readBuffer, cancellationToken)) > 0)
        {
            for (var index = 0; index < bytesRead; index++)
            {
                var value = readBuffer[index];
                if (value == 0)
                {
                    consecutiveZeroBytes++;
                    if (consecutiveZeroBytes > MaximumNalUnitBytes)
                    {
                        throw new IOException("Video NAL exceeds limit.");
                    }

                    continue;
                }

                if (value == 1 && consecutiveZeroBytes >= 2)
                {
                    FlushNalUnit();
                    consecutiveZeroBytes = 0;
                    continue;
                }

                WritePendingZeroBytes(nalUnit, consecutiveZeroBytes);
                consecutiveZeroBytes = 0;
                nalUnit.WriteByte(value);
                if (nalUnit.Length > MaximumNalUnitBytes)
                {
                    throw new IOException("Video NAL exceeds limit.");
                }
            }
        }

        FlushNalUnit();
        if (containsVideoNal) emit(accessUnit.ToArray());
    }

    private static void WritePendingZeroBytes(Stream output, int zeroByteCount)
    {
        for (var index = 0; index < zeroByteCount; index++) output.WriteByte(0);
    }
}
