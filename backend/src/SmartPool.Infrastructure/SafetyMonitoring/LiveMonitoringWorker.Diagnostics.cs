using Microsoft.Extensions.Logging;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;

namespace SmartPool.Infrastructure.SafetyMonitoring;

// Diagnostics observe the pipeline; they never contribute risk evidence.
public sealed partial class LiveMonitoringWorker
{
    private void RecordFrameDiagnostics(Guid cameraId, CameraCapturedFrame captured, double inferenceMs,
        TrackedDetection[] detections, IReadOnlyList<string> activeTrackIds,
        (IReadOnlyList<RiskDecision> Rendered, IReadOnlyList<RiskDecision> Current) display,
        int decisionCount, string? cameraSession, string workerSession, double renderMs, double analysisMs)
    {
        if (diagnostics?.ShouldSampleFrame(cameraId, DateTimeOffset.UtcNow) == true)
        {
            diagnostics.Record(new CameraDiagnosticEvent(DateTimeOffset.UtcNow, "camera_analysis_frame", cameraId,
                captured.FrameId, captured.RtpTimestamp, captured.CapturedAt, inferenceMs, detections.Length,
                detections.Select(d => new DiagnosticDetection(d.TrackId, d.Class, d.Confidence, d.Box)).Take(DiagnosticItemLimit).ToArray(),
                activeTrackIds.Take(DiagnosticItemLimit).ToArray(),
                display.Rendered.Select(d => new DiagnosticBox(d.TrackId, d.Episode, d.Severity, d.Box)).Take(DiagnosticItemLimit).ToArray(),
                display.Current.Select(d => new DiagnosticBox(d.TrackId, d.Episode, d.Severity, d.Box)).Take(DiagnosticItemLimit).ToArray(),
                decisionCount, display.Rendered.Count, cameraSession, workerSession,
                RenderMilliseconds: renderMs, AnalysisMilliseconds: analysisMs));
        }
    }

    private (string Tracks, string Risks) LogRiskChanges(Guid cameraId, TrackedDetection[] detections,
        IReadOnlyList<RiskDecision> decisions, DateTimeOffset timestamp, string? oldTracks, string? oldRisks)
    {
        var tracks = string.Join(",", detections.Select(d => d.TrackId).Distinct().OrderBy(value => value, StringComparer.Ordinal));
        if (oldTracks != tracks)
        {
            logger.LogInformation("Camera {CameraId} tracks changed: [{PreviousTracks}] -> [{Tracks}] at {ObservedAt}.", cameraId, oldTracks, tracks, timestamp);
        }
        var risks = string.Join(",", decisions.OrderBy(d => d.TrackId, StringComparer.Ordinal).Select(d => $"{d.TrackId}:{d.Severity}:{d.Episode}"));
        if (oldRisks != risks)
        {
            logger.LogInformation("Camera {CameraId} active risk boxes changed: [{PreviousRisks}] -> [{Risks}] at {ObservedAt}. Empty means no current risk box, not confirmed recovery.", cameraId, oldRisks, risks, timestamp);
        }
        return (tracks, risks);
    }
}
