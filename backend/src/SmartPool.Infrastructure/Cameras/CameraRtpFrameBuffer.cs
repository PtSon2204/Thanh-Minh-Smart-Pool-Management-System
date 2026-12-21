namespace SmartPool.Infrastructure.Cameras;

internal sealed record BufferedRtpFrame(uint Timestamp, DateTimeOffset CapturedAt, ReadOnlyMemory<byte>[] Parts);//đối tượng chứa dữ liệu

// Một ảnh có thể đến qua nhiều callback hoặc lát cắt cùng RTP timestamp.
// Chỉ đóng access unit khi timestamp kế tiếp xuất hiện để giữ nguyên độ trễ một frame.
internal sealed class CameraRtpFrameBuffer
{
    private const int MaximumFrameBytes = 4 * 1024 * 1024;
    private const int MaximumSlicesPerFrame = 1024;

    private uint? currentTimestamp;
    private DateTimeOffset firstSliceCapturedAt;
    private readonly List<ReadOnlyMemory<byte>> frameSlices = [];
    private int frameBytes;
    private bool isCurrentFrameDiscarded;

    public BufferedRtpFrame? Push(
        uint nextTimestamp,
        DateTimeOffset observedAt,
        IEnumerable<ReadOnlyMemory<byte>> incomingSlices)
    {
        var completedFrame = CompletePreviousFrameIfTimestampChanged(nextTimestamp);
        StartFrameIfNeeded(nextTimestamp, observedAt);

        // Khi một frame vượt giới hạn, bỏ toàn bộ frame thay vì phát ra dữ liệu không đầy đủ.
        if (isCurrentFrameDiscarded) return completedFrame;

        foreach (var slice in incomingSlices)
        {
            if (slice.IsEmpty) continue;

            var exceedsByteLimit = slice.Length > MaximumFrameBytes - frameBytes;
            var exceedsSliceLimit = frameSlices.Count >= MaximumSlicesPerFrame;
            if (exceedsByteLimit || exceedsSliceLimit)
            {
                DiscardCurrentFrame();
                break;
            }

            // RTSP library sở hữu buffer callback dạng pooled; phải copy trước khi callback kết thúc.
            frameSlices.Add(slice.ToArray());
            frameBytes += slice.Length;
        }

        return completedFrame;
    }

    private BufferedRtpFrame? CompletePreviousFrameIfTimestampChanged(uint nextTimestamp)
    {
        if (!currentTimestamp.HasValue || currentTimestamp.Value == nextTimestamp) return null;

        BufferedRtpFrame? completedFrame = null;
        if (!isCurrentFrameDiscarded && frameSlices.Count > 0)
        {
            completedFrame = new(currentTimestamp.Value, firstSliceCapturedAt, frameSlices.ToArray());
        }

        ResetCurrentFrame();
        return completedFrame;
    }

    private void StartFrameIfNeeded(uint timestamp, DateTimeOffset capturedAt)
    {
        if (currentTimestamp.HasValue) return;

        currentTimestamp = timestamp;
        firstSliceCapturedAt = capturedAt;
    }

    private void DiscardCurrentFrame()
    {
        frameSlices.Clear();
        frameBytes = 0;
        isCurrentFrameDiscarded = true;
    }

    private void ResetCurrentFrame()
    {
        frameSlices.Clear();
        frameBytes = 0;
        isCurrentFrameDiscarded = false;
        currentTimestamp = null;
    }
}
