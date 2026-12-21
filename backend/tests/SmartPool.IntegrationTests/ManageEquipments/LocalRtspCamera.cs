using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SmartPool.IntegrationTests.ManageEquipments;

// A loopback RTSP server emitting genuine H.264/H.265 RTP packets. No application success responses are mocked.
internal sealed class LocalRtspCamera : IAsyncDisposable
{
    private TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentBag<TcpClient> clients = [];
    private readonly byte[][] nals;
    private readonly bool hevc;
    private readonly byte[][][]? numbered;
    private string session = "test-session";
    public string Session => session;
    public bool CorruptNumberedFrames { get; set; }
    public bool FragmentVideo { get; set; }
    public bool AggregateParameters { get; set; }
    public bool OmitSdpParameters { get; set; }
    // The legacy fixture accelerates its RTP timeline. Browser metadata tests
    // need the 90kHz RTP clock to advance by the actual 200ms emission interval.
    public bool UseRealtimeClock { get; set; }
    private Task accepting;
    public bool RequireAuthentication { get; set; }
    public bool InvalidVideo { get; set; }
    public string? RedirectUrl { get; set; }
    public int AcceptedConnections;
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
    public string Url => $"rtsp://127.0.0.1:{Port}/live";

    private LocalRtspCamera(byte[][] nals, bool hevc, byte[][][]? numbered = null)
    {
        this.nals = nals;
        this.hevc = hevc;
        this.numbered = numbered;
        listener.Start();
        accepting = AcceptLoopAsync();
    }

    // A real RTSP source restart: drop every connection, restart the accept loop and
    // mint a fresh RTSP session id. The server process itself (listener/port) stays up.
    // A real RTSP source restart: drop every connection, restart the accept loop on the
    // SAME endpoint and mint a fresh RTSP session id. The server process (host/port) stays
    // up; only the RTSP session rotates, which is what a re-booted camera or a restarted
    // MediaMTX does.
    public Task RestartAsync()
    {
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        DisconnectClients();
        listener.Stop();
        try { accepting.Wait(TimeSpan.FromSeconds(5)); } catch (Exception) { }
        listener = new TcpListener(endpoint);
        session = "test-session-" + Guid.NewGuid().ToString("N");
        accepting = AcceptLoopAsync();
        return Task.CompletedTask;
    }

    private Task AcceptLoopAsync()
    {
        listener.Start();
        return Task.Run(async () =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(stop.Token);
                    clients.Add(client);
                    Interlocked.Increment(ref AcceptedConnections);
                    _ = HandleAsync(client);
                }
            }
            catch (Exception) when (stop.IsCancellationRequested) { }
        });
    }

    // Encode a 4-bit frame number as uniform image luminance. Its identity can
    // be recovered from decoded pixels independently of the timestamp metadata.
    public static async Task<LocalRtspCamera> StartNumberedAsync(string ffmpeg, bool hevc = false)
    {
        var file = Path.Combine(Path.GetTempPath(), "smartpool-numbered-" + Guid.NewGuid().ToString("N") + ".h264");
        try
        {
            var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "color=black:s=64x64:r=10",
                "-vf", "geq=lum='16+12*mod(N,16)':cb=128:cr=128", "-frames:v", "16", "-c:v", hevc ? "libx265" : "libx264",
                "-profile:v", hevc ? "main" : "baseline",
                "-preset", "ultrafast", "-tune", "zerolatency", hevc ? "-x265-params" : "-x264-params",
                hevc ? "keyint=1:repeat-headers=1:pools=1:frame-threads=1" : "keyint=1:repeat-headers=1:slices=1",
                "-f", hevc ? "hevc" : "h264", file }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var cancel = deadline.Token.Register(() => { try { process.Kill(true); } catch { } });
            await process.WaitForExitAsync(deadline.Token);
            if (process.ExitCode != 0) throw new IOException(await error);
            var units = SplitNals(await File.ReadAllBytesAsync(file));
            var parameters = units.Where(n => hevc ? ((n[0] >> 1) & 63) is 32 or 33 or 34 : (n[0] & 31) is 7 or 8)
                .Take(hevc ? 3 : 2).ToArray();
            var pictures = units.Where(n => hevc ? ((n[0] >> 1) & 63) is 19 or 20 : (n[0] & 31) == 5)
                .Select(n => parameters.Append(n).ToArray()).ToArray();
            if (pictures.Length != 16) throw new IOException("Numbered fixture must have exactly 16 independently decodable pictures.");
            return new LocalRtspCamera(pictures[0], hevc, pictures);
        }
        finally { File.Delete(file); }
    }

    public static async Task<LocalRtspCamera> StartAsync(string ffmpeg, bool hevc = false, string color = "blue", int width = 64, int height = 64)
    {
        var file = Path.Combine(Path.GetTempPath(), "smartpool-camera-" + Guid.NewGuid().ToString("N") + ".h264");
        try
        {
            var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", $"color=c={color}:s={width}x{height}:r=1", "-frames:v", "1", "-c:v", hevc ? "libx265" : "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-f", hevc ? "hevc" : "h264", file }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
            catch { try { if (!process.HasExited) process.Kill(true); } catch { } throw; }
            if (process.ExitCode != 0) throw new InvalidOperationException("Unable to generate H.264 test fixture: " + await error);
            return new LocalRtspCamera(SplitNals(await File.ReadAllBytesAsync(file)), hevc);
        }
        finally { File.Delete(file); }
    }

    private async Task HandleAsync(TcpClient client)
    {
        try
        {
            var stream = client.GetStream();
            while (!stop.IsCancellationRequested)
            {
                var header = await ReadHeaderAsync(stream, stop.Token);
                if (header == null) return;
                var lines = header.Split("\r\n");
                var method = lines[0].Split(' ')[0];
                var cseq = lines.First(x => x.StartsWith("CSeq:", StringComparison.OrdinalIgnoreCase)).Split(':')[1].Trim();
                var extra = string.Empty;
                var body = string.Empty;
                var code = "200 OK";
                if (method != "OPTIONS" && RequireAuthentication && !lines.Any(x => x.Trim().Equals("Authorization: Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes("camera-test:camera-password-test")), StringComparison.OrdinalIgnoreCase)))
                {
                    code = "401 Unauthorized";
                    extra = "WWW-Authenticate: Basic realm=\"camera-test\"\r\n";
                }
                else if (method == "DESCRIBE" && RedirectUrl != null) { code = "302 Moved Temporarily"; extra = $"Location: {RedirectUrl}\r\n"; }
                else if (method == "OPTIONS") extra = "Public: OPTIONS, DESCRIBE, SETUP, PLAY, TEARDOWN\r\n";
                else if (method == "DESCRIBE")
                {
                    var sps = Convert.ToBase64String(nals.First(x => NalType(x) == (hevc ? 33 : 7)));
                    var pps = Convert.ToBase64String(nals.First(x => NalType(x) == (hevc ? 34 : 8)));
                    var fmtp = hevc ? $"sprop-vps={Convert.ToBase64String(nals.First(x => NalType(x) == 32))};sprop-sps={sps};sprop-pps={pps}" : $"packetization-mode=1;sprop-parameter-sets={sps},{pps}";
                    body = $"v=0\r\no=- 0 0 IN IP4 127.0.0.1\r\ns=Camera test\r\nt=0 0\r\na=control:*\r\nm=video 0 RTP/AVP 96\r\na=rtpmap:96 {(hevc ? "H265" : "H264")}/90000\r\n";
                    if (!OmitSdpParameters) body += $"a=fmtp:96 {fmtp}\r\n";
                    body += "a=control:trackID=0\r\n";
                    extra = $"Content-Type: application/sdp\r\nContent-Base: {Url}/\r\n";
                }
                else if (method == "SETUP") extra = $"Transport: RTP/AVP/TCP;unicast;interleaved=0-1\r\nSession: {session}\r\n";
                else if (method == "PLAY") extra = $"Session: {session}\r\n";
                var bytes = Encoding.ASCII.GetBytes($"RTSP/1.0 {code}\r\nCSeq: {cseq}\r\n{extra}Content-Length: {Encoding.ASCII.GetByteCount(body)}\r\n\r\n{body}");
                await stream.WriteAsync(bytes, stop.Token);
                if (method == "PLAY" && code == "200 OK") { await SendVideoAsync(stream); return; }
            }
        }
        catch (Exception) { /* Client disconnects and test shutdown are expected. */ }
        finally { client.Dispose(); }
    }

    private async Task SendVideoAsync(NetworkStream stream)
    {
        ushort sequence = 0;
        uint timestamp = 0;
        var pictureIndex = 0;
        while (!stop.IsCancellationRequested)
        {
            var current = numbered == null ? nals : numbered[pictureIndex % numbered.Length];
            var parameters = current.Where(x => hevc ? NalType(x) is 32 or 33 or 34 : NalType(x) is 7 or 8).ToArray();
            var payloads = new List<(byte[] Data, bool Marker)>();
            if (hevc && AggregateParameters)
            {
                using var ap = new MemoryStream();
                ap.Write(new byte[] { 48 << 1, 1 });
                foreach (var nal in parameters) { ap.WriteByte((byte)(nal.Length >> 8)); ap.WriteByte((byte)nal.Length); ap.Write(nal); }
                payloads.Add((ap.ToArray(), false));
            }
            else payloads.AddRange(parameters.Select(x => (x, false)));
            foreach (var original in current.Where(x => hevc ? NalType(x) is >= 16 and <= 21 : NalType(x) == 5))
            {
                var corrupt = InvalidVideo || numbered != null && CorruptNumberedFrames && pictureIndex % numbered.Length == 7;
                var nal = corrupt ? hevc ? new byte[] { 38, 1, 0 } : new byte[] { 0x65, 0 } : original;
                if (hevc && FragmentVideo)
                {
                    for (var offset = 2; offset < nal.Length; offset += 8)
                    {
                        var count = Math.Min(8, nal.Length - offset);
                        var last = offset + count == nal.Length;
                        var fu = new byte[count + 3];
                        fu[0] = (byte)((nal[0] & 0x81) | 49 << 1); fu[1] = nal[1];
                        fu[2] = (byte)(NalType(nal) | (offset == 2 ? 128 : 0) | (last ? 64 : 0));
                        Buffer.BlockCopy(nal, offset, fu, 3, count);
                        payloads.Add((fu, last));
                    }
                }
                else payloads.Add((nal, true));
            }
            foreach (var (nal, marker) in payloads)
            {
                var packet = new byte[16 + nal.Length];
                packet[0] = (byte)'$'; packet[1] = 0;
                packet[2] = (byte)((12 + nal.Length) >> 8); packet[3] = (byte)(12 + nal.Length);
                packet[4] = 0x80; packet[5] = (byte)(96 | (marker ? 128 : 0));
                packet[6] = (byte)(sequence >> 8); packet[7] = (byte)sequence++;
                packet[8] = (byte)(timestamp >> 24); packet[9] = (byte)(timestamp >> 16); packet[10] = (byte)(timestamp >> 8); packet[11] = (byte)timestamp;
                packet[15] = 1;
                Buffer.BlockCopy(nal, 0, packet, 16, nal.Length);
                await stream.WriteAsync(packet, stop.Token);
            }
            pictureIndex++;
            timestamp += numbered == null ? (UseRealtimeClock ? 18000u : 90000u) : 9000u;
            await Task.Delay(numbered == null ? 200 : 100, stop.Token);
        }
    }

    public void DisconnectClients() { foreach (var client in clients) client.Dispose(); }
    private int NalType(byte[] nal) => hevc ? (nal[0] >> 1) & 63 : nal[0] & 31;

    private static async Task<string?> ReadHeaderAsync(Stream stream, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        var one = new byte[1];
        while (buffer.Length < 16384 && await stream.ReadAsync(one, token) > 0)
        {
            buffer.WriteByte(one[0]);
            var bytes = buffer.GetBuffer();
            var length = (int)buffer.Length;
            if (length >= 4 && bytes[length - 4] == 13 && bytes[length - 3] == 10 && bytes[length - 2] == 13 && bytes[length - 1] == 10)
                return Encoding.ASCII.GetString(bytes, 0, length);
        }
        return null;
    }

    private static byte[][] SplitNals(byte[] data)
    {
        var result = new List<byte[]>();
        var start = -1;
        for (var i = 0; i < data.Length - 3; i++)
        {
            var count = data[i] == 0 && data[i + 1] == 0 ? data[i + 2] == 1 ? 3 : data[i + 2] == 0 && data[i + 3] == 1 ? 4 : 0 : 0;
            if (count == 0) continue;
            if (start >= 0) result.Add(data[start..i]);
            start = i + count;
            i += count - 1;
        }
        if (start >= 0) result.Add(data[start..]);
        return result.Where(x => x.Length > 0).ToArray();
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel(); listener.Stop(); DisconnectClients();
        try { await accepting.WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception) { }
    }
}

internal static class CameraTestEnvironment
{
    public static void ConfigureWebRtcPorts(SmartPool.Infrastructure.Cameras.CameraOptions options)
    {
        var start = Environment.GetEnvironmentVariable("SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_START");
        if (string.IsNullOrWhiteSpace(start)) return;
        if (!int.TryParse(start, out var first) || !int.TryParse(Environment.GetEnvironmentVariable("SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_END"), out var last)
            || first < 1024 || last > 65535 || first >= last) throw new InvalidOperationException("Invalid test WebRTC port range.");
        options.WebRtc.PortRangeStart = first; options.WebRtc.PortRangeEnd = last;
    }

    private static string? cachedFfmpeg;
    private static bool searched;

    public static string? ResolveFfmpeg()
    {
        if (searched) return cachedFfmpeg;
        searched = true;

        var env = Environment.GetEnvironmentVariable("SMARTPOOL_CAMERA_TEST_FFMPEG");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
        {
            cachedFfmpeg = env;
            return cachedFfmpeg;
        }

        var exeName = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var full = Path.Combine(dir, exeName);
                if (File.Exists(full))
                {
                    cachedFfmpeg = full;
                    return cachedFfmpeg;
                }
            }
            catch { }
        }

        if (OperatingSystem.IsWindows())
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var winget = Path.Combine(localAppData, "Microsoft", "WinGet", "Links", "ffmpeg.exe");
            if (File.Exists(winget))
            {
                cachedFfmpeg = winget;
                return cachedFfmpeg;
            }
        }

        return null;
    }

    public static string GetRequiredFfmpeg()
    {
        return ResolveFfmpeg()
            ?? throw new InvalidOperationException("FFmpeg was not found. Install FFmpeg or set SMARTPOOL_CAMERA_TEST_FFMPEG to run camera tests.");
    }
}

public sealed class CameraFactAttribute : FactAttribute
{
    public CameraFactAttribute()
    {
        if (CameraTestEnvironment.ResolveFfmpeg() is null)
        {
            Skip = "FFmpeg was not found. Install FFmpeg or set SMARTPOOL_CAMERA_TEST_FFMPEG to run camera tests.";
        }
    }
}

public sealed class CameraTheoryAttribute : TheoryAttribute
{
    public CameraTheoryAttribute()
    {
        if (CameraTestEnvironment.ResolveFfmpeg() is null)
        {
            Skip = "FFmpeg was not found. Install FFmpeg or set SMARTPOOL_CAMERA_TEST_FFMPEG to run camera tests.";
        }
    }
}
