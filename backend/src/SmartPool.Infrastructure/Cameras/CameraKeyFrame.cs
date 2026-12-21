using SharpRTSPClient;

namespace SmartPool.Infrastructure.Cameras;

// Tham số codec có thể đến từ SDP, RTP hoặc cả hai. Copy dữ liệu callback trước khi
// thư viện trả lại pooled buffer. FFmpeg nhận một frame Annex B độc lập.
internal sealed class CameraKeyFrame
{
    private const int MaximumFrameBytes = 4 * 1024 * 1024;//giới hạn kích thước frame để tránh tràn bộ nhớ khi nhận dữ liệu không hợp lệ.
    private const int MaximumParameterSetBytes = 64 * 1024;//giới hạn kích thước SPS/PPS/VPS để tránh tràn bộ nhớ khi nhận dữ liệu không hợp lệ.
    private static readonly byte[] AnnexBStartCode = [0, 0, 0, 1];

    private readonly Dictionary<int, byte[]> parameterSets = [];
    private string? frameFormat;

    public void Configure(string codec, IStreamConfigurationData? configuration)
    {
        frameFormat = codec.ToUpperInvariant() switch
        {
            "H264" => "h264",
            "H265" => "hevc",
            "JPEG" => "mjpeg",
            _ => null
        };

        parameterSets.Clear();
        if (configuration is H264StreamConfigurationData h264)
        {
            StoreParameterSet(7, h264.SPS);
            StoreParameterSet(8, h264.PPS);
        }

        if (configuration is H265StreamConfigurationData h265)
        {
            StoreParameterSet(32, h265.VPS);
            StoreParameterSet(33, h265.SPS);
            StoreParameterSet(34, h265.PPS);
        }
    }

    public (byte[] Data, string Format, bool IsKeyFrame)? Read(
        IEnumerable<ReadOnlyMemory<byte>> segments,
        bool capture,
        bool keyFramesOnly = true)
    {
        if (frameFormat is null || !capture) return null;

        var normalizedSegments = new List<ReadOnlyMemory<byte>>();
        var totalBytes = 0;
        var isKeyFrame = frameFormat == "mjpeg";
        var containsPicture = frameFormat == "mjpeg";

        foreach (var segment in segments)
        {
            var normalizedSegment = frameFormat == "mjpeg" ? segment : StripStartCode(segment);
            if (normalizedSegment.IsEmpty) continue;

            totalBytes += normalizedSegment.Length + AnnexBStartCode.Length;
            if (totalBytes > MaximumFrameBytes) return null;

            var nalType = GetNalType(normalizedSegment);
            UpdateParameterSet(nalType, normalizedSegment);
            isKeyFrame |= IsKeyFrameNal(nalType);
            containsPicture |= IsPictureNal(nalType);
            normalizedSegments.Add(normalizedSegment);
        }

        // SPS/PPS/AUD/SEI cập nhật trạng thái codec nhưng không phải picture.
        // Nếu phát chúng như frame, hàng đợi timestamp JPEG sẽ lệch và tạo frame rỗng.
        if (!containsPicture || (keyFramesOnly && !isKeyFrame) || normalizedSegments.Count == 0) return null;

        // Fix sẵn thứ tự parameter set theo key trước khi tính kích thước và ghi,
        // để giữ đúng byte order như phiên bản ban đầu.
        var parameterPrefix = frameFormat == "mjpeg" || !isKeyFrame
            ? Array.Empty<ReadOnlyMemory<byte>>()
            : parameterSets.OrderBy(entry => entry.Key)
                .Select(entry => new ReadOnlyMemory<byte>(entry.Value))
                .ToArray();
        totalBytes += parameterPrefix.Sum(parameterSet => parameterSet.Length + AnnexBStartCode.Length);
        if (totalBytes > MaximumFrameBytes) return null;

        using var output = new MemoryStream(totalBytes);//bộ nhớ RAM tạm thời để ghép các segment và parameter set, tránh tràn bộ nhớ khi nhận dữ liệu không hợp lệ.
        WriteParts(output, parameterPrefix, includeStartCode: true);
        WriteParts(output, normalizedSegments, includeStartCode: frameFormat != "mjpeg");
        return (output.ToArray(), frameFormat, isKeyFrame);
    }

    private void StoreParameterSet(int nalType, byte[]? data)
    {
        if (data is { Length: > 0 and <= MaximumParameterSetBytes })
        {
            parameterSets[nalType] = data.ToArray();
        }
    }

    private void UpdateParameterSet(int nalType, ReadOnlyMemory<byte> segment)
    {
        if (frameFormat == "h264" && nalType is 7 or 8 || frameFormat == "hevc" && nalType is 32 or 33 or 34)
        {
            StoreParameterSet(nalType, segment.ToArray());
        }
    }

    private bool IsKeyFrameNal(int nalType) => frameFormat == "hevc"
        ? nalType is >= 16 and <= 21
        : frameFormat == "h264" && nalType == 5;

    private bool IsPictureNal(int nalType) => frameFormat == "hevc"
        ? nalType <= 31
        : frameFormat == "h264" && nalType is >= 1 and <= 5;

    private int GetNalType(ReadOnlyMemory<byte> segment) => frameFormat == "hevc"
        ? (segment.Span[0] >> 1) & 63
        : segment.Span[0] & 31;

    private static void WriteParts(
        Stream output,
        IEnumerable<ReadOnlyMemory<byte>> parts,
        bool includeStartCode)
    {
        foreach (var part in parts)
        {
            if (includeStartCode) output.Write(AnnexBStartCode);
            output.Write(part.Span);
        }
    }

    private static ReadOnlyMemory<byte> StripStartCode(ReadOnlyMemory<byte> data)
    {
        var span = data.Span;
        if (span.Length >= 4 && span[0] == 0 && span[1] == 0 && span[2] == 0 && span[3] == 1)
        {
            return data[4..];
        }

        if (span.Length >= 3 && span[0] == 0 && span[1] == 0 && span[2] == 1)
        {
            return data[3..];
        }

        return data;
    }
}
