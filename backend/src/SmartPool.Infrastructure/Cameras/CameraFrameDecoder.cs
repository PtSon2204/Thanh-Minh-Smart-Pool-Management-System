using SmartPool.Application.Features.ManageEquipments;
using System.Diagnostics;
using Microsoft.Extensions.Options;
using SmartPool.Application.Interfaces.Services;

namespace SmartPool.Infrastructure.Cameras;

public sealed class CameraFrameDecoder(IOptions<CameraOptions> options) : ICameraFrameDecoder
{
    private const int MaximumEncodedFrameBytes = 4 * 1024 * 1024;
    private const int MaximumDecodedFrameBytes = 4 * 1024 * 1024;
    private const int DecoderTimeoutSeconds = 8;
    private const int OutputReadBufferBytes = 8192;
    private const int ErrorReadBufferBytes = 4096;

    public async Task<byte[]?> DecodeAsync(byte[] encodedFrame, string format, CancellationToken cancellationToken)
    {
        // Chỉ nhận codec đã biết và frame trong giới hạn để tránh tạo process vô ích.
        if (format is not ("h264" or "hevc" or "mjpeg") || encodedFrame.Length > MaximumEncodedFrameBytes)
        {
            return null;
        }

        ValidateFfmpegConfiguration();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(DecoderTimeoutSeconds));

        using var process = StartDecoder(format);
        using var cancellation = timeout.Token.Register(() => KillProcess(process));
        var outputTask = ReadBoundedAsync(process.StandardOutput.BaseStream, MaximumDecodedFrameBytes, timeout.Token);
        var errorTask = DrainAsync(process.StandardError.BaseStream, timeout.Token);

        try
        {
            await WriteInputAndCloseAsync(process, encodedFrame, timeout.Token);
            var output = await outputTask;
            await process.WaitForExitAsync(timeout.Token);
            await errorTask;
            return IsValidJpeg(process.ExitCode, output) ? output : null;
        }
        finally
        {
            KillProcess(process);
            try
            {
                await Task.WhenAll(outputTask, errorTask);
            }
            catch (Exception)
            {
                // Chỉ observe task; không log input/output của decoder.
            }
        }
    }

    private void ValidateFfmpegConfiguration()
    {
        var ffmpegPath = options.Value.FfmpegPath;
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !Path.IsPathFullyQualified(ffmpegPath) || !File.Exists(ffmpegPath))
        {
            throw new CameraConnectionException("NotConfigured", "Chưa cấu hình đường dẫn FFmpeg cho camera.");
        }
    }

    private Process StartDecoder(string format)
    {
        var startInfo = new ProcessStartInfo(options.Value.FfmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        // Decoder chỉ nhận byte qua stdin, không bao giờ nhận URL, password hoặc network protocol.
        foreach (var argument in new[]
        {
            "-hide_banner", "-loglevel", "error", "-nostdin", "-protocol_whitelist", "pipe",
            "-threads", "1", "-filter_threads", "1", "-f", format, "-i", "pipe:0",
            "-frames:v", "1", "-vf", "scale=640:-2", "-f", "image2pipe", "-vcodec", "mjpeg",
            "-threads", "1", "pipe:1"
        })
        {
            startInfo.ArgumentList.Add(argument);
        }

        return Process.Start(startInfo)
            ?? throw new CameraConnectionException("NotConfigured", "Không thể khởi động bộ giải mã camera.");
    }

    private static async Task WriteInputAndCloseAsync(Process process, byte[] encodedFrame, CancellationToken cancellationToken)
    {
        await process.StandardInput.BaseStream.WriteAsync(encodedFrame, cancellationToken);
        process.StandardInput.Close();
    }

    private static void KillProcess(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(true);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static bool IsValidJpeg(int exitCode, byte[] output) =>
        exitCode == 0 && output.Length > 4 &&
        output[0] == 0xff && output[1] == 0xd8 &&
        output[^2] == 0xff && output[^1] == 0xd9;

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int limit, CancellationToken token)
    {
        using var output = new MemoryStream();
        var buffer = new byte[OutputReadBufferBytes];
        int read;
        while ((read = await stream.ReadAsync(buffer, token)) > 0)//read: số byte thực tế được đọc từ luồng đầu ra chuẩn của tiến trình FFmpeg vào bộ đệm buffer.
        {
            if (output.Length + read > limit) throw new InvalidDataException("Camera frame exceeds decoder limit.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static async Task DrainAsync(Stream stream, CancellationToken token)
    {
        var buffer = new byte[ErrorReadBufferBytes];
        while (await stream.ReadAsync(buffer, token) > 0) { }
    }
}
