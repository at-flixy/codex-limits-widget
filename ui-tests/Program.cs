using CodexLimitsWidget;
using System.Text.Json;
using System.Windows;

var now = DateTimeOffset.FromUnixTimeSeconds(1800000000);
var results = new List<object>();
void Check(string name, bool okay)
{
    results.Add(new { name, passed = okay });
    if (!okay) throw new InvalidOperationException(name);
}
var timer = new LimitCard(new LimitWindow("timer", "TEST timer", 41, now.ToUnixTimeSeconds() + 10, 300), now, false);
Check("live countdown starts at ten seconds", timer.CountdownText.EndsWith("10 с"));
timer.Tick(now.AddSeconds(1), false);
Check("local tick decrements without a service call", timer.CountdownText.EndsWith("09 с"));
timer.Tick(now.AddSeconds(11), false);
Check("expired limit waits for data and never becomes full", timer.CountdownText == "Ожидаем обновления" && timer.PercentText == "41%" && timer.RemainingLabel == "было");
var missing = new LimitCard(new LimitWindow("missing", "TEST missing", null, null, null), now, false);
Check("missing quota and reset remain unavailable", missing.PercentText == "—" && missing.ProgressVisibility == Visibility.Collapsed && missing.CountdownText == "Время сброса не указано");
var fractional = new LimitCard(new LimitWindow("fraction", "TEST fractional", .5, now.ToUnixTimeSeconds()+100, 300), now, false);
Check("positive fractional quota is not rounded to zero", fractional.PercentText == "<1%");
var stale = new LimitCard(new LimitWindow("stale", "TEST stale", 67, now.ToUnixTimeSeconds()+100, 300), now, true);
Check("cached quota explicitly uses past tense", stale.RemainingLabel == "было" && stale.PercentText == "67%");
foreach (var item in new[] { ("42,50 $",42.50m), ("$1,234.56",1234.56m), ("−2,25 $",-2.25m), ("$0.00",0m), ("1 234,24 $",1234.24m) })
    Check(item.Item1,ApiBalance.TryAmount(item.Item1,out var dollars) && dollars==item.Item2);
foreach (var bad in new[] { "42.50", "$1,000", "Spent $10.00", "$1 / $10", "42 €", "—", "10$$", "$1.23456" })
    Check("reject "+bad,!ApiBalance.TryAmount(bad,out _));
var snap = new ApiBalance("Example Labs",42.50m,now,true);
Check("balance freshness and currency",snap.IsFresh(now) && snap.Display=="$42.50" && !snap.IsFresh(now.AddMinutes(11)) && !(snap with {Connected=false}).IsFresh(now));
Console.WriteLine(JsonSerializer.Serialize(new { passed = results.Count, checks = results }));
