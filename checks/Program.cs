using System.Text.Json;
using CodexLimitsWidget;

var passed = new List<string>();
void Check(bool condition, string name) { if (!condition) throw new Exception(name); passed.Add(name); }
UsageSnapshot Parse(string json)
{
    using var d = JsonDocument.Parse(json);
    return CodexBridge.Normalize(d.RootElement, DateTimeOffset.UtcNow, "test");
}
var multiple = Parse("""
{"rateLimits":{"primary":{"usedPercent":99}},"rateLimitsByLimitId":{
"codex":{"primary":{"usedPercent":25,"windowDurationMins":300,"resetsAt":2000000000},"secondary":{"usedPercent":59,"windowDurationMins":10080,"resetsAt":2000001000},"credits":{"balance":"0","hasCredits":false,"unlimited":false}},
"other":{"limitName":"Другая модель","primary":{"usedPercent":80,"windowDurationMins":60,"resetsAt":2000002000}}},"rateLimitResetCredits":{"availableCount":1}}
""");
Check(multiple.Windows.Count == 3, "all buckets with no duplicate legacy view");
Check(multiple.Windows[0].Label == "5 часов" && multiple.Windows[0].RemainingPercent == 75, "five hour remaining percentage");
Check(multiple.Windows[1].Label == "Неделя" && multiple.Windows[1].RemainingPercent == 41, "weekly remaining percentage");
Check(multiple.Windows[2].Label.StartsWith("Другая модель"), "additional model bucket labeled");
Check(multiple.CreditsText?.Contains("Доступных сбросов: 1") == true, "earned resets shown without consumption");
var missing = Parse("""{"rateLimits":{"primary":{"windowDurationMins":10080}}}""");
Check(missing.Windows.Single().RemainingPercent is null && missing.Windows.Single().ResetAtUnix is null, "missing quota and reset remain unknown");
var invalid = Parse("""{"rateLimits":{"primary":{"usedPercent":-1,"resetsAt":-1},"secondary":{"usedPercent":124,"windowDurationMins":300,"resetsAt":1}}}""");
Check(invalid.Windows[0].RemainingPercent is null && invalid.Windows[0].ResetAtUnix is null, "invalid negative fields rejected");
Check(invalid.Windows[1].RemainingPercent == 0 && invalid.Windows[1].ResetAtUnix == 1, "over-limit clamps to zero and expired reset is not replenished");
Check(Parse("{}").Status == "unavailable", "no windows are not fabricated");
Check(!JsonSerializer.Serialize(multiple).Contains("\"Context\"", StringComparison.Ordinal), "quota snapshots exclude chat context");
Console.WriteLine(JsonSerializer.Serialize(new { fixtureChecksPassed = passed.Count, checks = passed }));
if (args.Contains("--live"))
{
    await using var bridge = new CodexBridge();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
    var snapshot = await bridge.ReadAsync(timeout.Token);
    Console.WriteLine(JsonSerializer.Serialize(snapshot));
    if (snapshot.Status != "ready" || snapshot.Windows.Count == 0) throw new Exception("Live account quotas were not available");
    var output = args.SkipWhile(x => x != "--out").Skip(1).FirstOrDefault();
    if (output is not null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output, JsonSerializer.Serialize(new { verifiedUtc = DateTimeOffset.UtcNow, fixtureChecksPassed = passed.Count, snapshot }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
