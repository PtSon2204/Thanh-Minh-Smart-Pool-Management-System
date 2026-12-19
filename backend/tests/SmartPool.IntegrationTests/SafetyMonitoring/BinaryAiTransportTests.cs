using System.Reflection;
using System.Diagnostics;
using System.Text.Json;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [NativeSafetyFact(DisplayName = "MSA-AL-ST-001-01 | BinaryAiTransport_RendersWarningPixels_AndReadsTheNextJsonHeaderWithoutLosingAlignment")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-ST-001-01")]
    public async Task BinaryAiTransport_RendersWarningPixels_AndReadsTheNextJsonHeaderWithoutLosingAlignment()
    {
        var settings = new MonitoringOptions
        {
            Enabled = true,
            PythonPath = Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_TEST_PYTHON")!,
            WorkerPath = Path.Combine(RepositoryRoot(), "backend/ai/worker.py"),
            ModelPath = Path.Combine(RepositoryRoot(), "model/V7_best.onnx"),
            FontPath = Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_TEST_FONT")!
        };
        var type = typeof(CameraAnalysisState).Assembly.GetType("SmartPool.Infrastructure.SafetyMonitoring.AiWorkerClient")!;
        await using var worker = (IAsyncDisposable)Activator.CreateInstance(type, settings, false, (int? )1)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await ((Task)type.GetMethod("ReadyAsync")!.Invoke(worker, [timeout.Token])!).WaitAsync(timeout.Token);
        var jpeg = await File.ReadAllBytesAsync(Path.Combine(RepositoryRoot(), "frontend/thanh-minh-smart-pool/src/assets/anh-be-boi.jpg"));
        var id = Guid.NewGuid();
        for (var i = 0; i < 3; i++)
        {
            using var result = await (Task<JsonDocument>)type.GetMethod("InferAsync")!.Invoke(worker, [id, jpeg, i == 0, timeout.Token, DateTimeOffset.UtcNow])!;
            Assert.True(result.RootElement.TryGetProperty("detections", out _));
            RiskDecision[] boxes = [new("transport-test", "render-only", "WARNING", .8, 0, [.1, .1, .5, .8])];
            var rendered = await ((Task<byte[]>)type.GetMethod("RenderAsync")!.Invoke(worker, [boxes, timeout.Token])!).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(rendered.Length > 4);
            Assert.Equal(0xff, rendered[0]);
            Assert.Equal(0xd8, rendered[1]);
            Assert.Equal(0xff, rendered[^2]);
            Assert.Equal(0xd9, rendered[^1]);
            if (i == 0)
            {
                // Decode the actual returned JPEG and inspect the expected orange
                // rectangle edge. JPEG markers alone do not prove a box was drawn.
                var inspect = new ProcessStartInfo(settings.PythonPath)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                inspect.ArgumentList.Add("-c");
                inspect.ArgumentList.Add("import sys,cv2,numpy as np; im=cv2.imdecode(np.frombuffer(sys.stdin.buffer.read(),dtype=np.uint8),1); h,w=im.shape[:2]; p=im[int(.2*h):int(.7*h),int(.1*w):int(.1*w)+3]; print(int(((p[:,:,2]>180)&(p[:,:,1]>55)&(p[:,:,1]<180)&(p[:,:,0]<100)).sum()))");
                using var pixels = Process.Start(inspect)!;
                var output = pixels.StandardOutput.ReadToEndAsync();
                var errors = pixels.StandardError.ReadToEndAsync();
                await pixels.StandardInput.BaseStream.WriteAsync(rendered, timeout.Token);
                pixels.StandardInput.Close();
                await pixels.WaitForExitAsync(timeout.Token);
                Assert.True(pixels.ExitCode == 0, await errors);
                Assert.True(int.Parse((await output).Trim()) > 20, "Returned JPEG must contain orange WARNING edge pixels at the requested box.");
            }

            using var next = await (Task<JsonDocument>)type.GetMethod("SendAsync")!.Invoke(worker, [new { op = "capture" }, timeout.Token])!;
            Assert.NotEmpty(next.RootElement.GetProperty("jpeg").GetString()!);
        }
    }
}
