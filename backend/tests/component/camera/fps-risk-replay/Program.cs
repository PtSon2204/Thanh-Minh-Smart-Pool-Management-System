using System.Text.Json;
using SmartPool.Application.Features.SafetyMonitoring;

if (args.Length != 1) throw new ArgumentException("Pass the comparison output directory.");
var directory = Path.GetFullPath(args[0]);
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
var results = new List<object>();
foreach (var file in Directory.GetFiles(directory, "*-trace.json").Order())
{
    var thresholds = new RiskOptions(); // Source defaults, not the running API's DB configuration.
    var engine = new RiskDecisionEngine(thresholds);
    var frames = JsonSerializer.Deserialize<TraceFrame[]>(File.ReadAllText(file), json)!;
    var seen = new HashSet<string>();
    var transitions = new List<object>();
    var warningFrames = 0;
    var criticalFrames = 0;
    foreach (var frame in frames)
    {
        var decisions = engine.Observe(frame.Time, frame.Detections);
        if (decisions.Any(x => x.Severity == "WARNING")) warningFrames++;
        if (decisions.Any(x => x.Severity == "CRITICAL")) criticalFrames++;
        foreach (var decision in decisions)
            if (seen.Add($"{decision.TrackId}:{decision.Episode}:{decision.Severity}"))
                transitions.Add(new { frame.Time, decision.TrackId, decision.Severity, decision.Ratio });
    }
    results.Add(new { trace = Path.GetFileName(file), thresholds, warningFrames, criticalFrames, transitions });
}
var output = Path.Combine(directory, "risk-replay.json");
File.WriteAllText(output, JsonSerializer.Serialize(new {
    scope = "Production RiskDecisionEngine replay with source-default thresholds. No DB, popup, ground-truth correctness or human identity labels.",
    results
}, json));
Console.WriteLine(output);

sealed record TraceFrame(double Time, TrackedDetection[] Detections);
