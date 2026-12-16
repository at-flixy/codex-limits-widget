global using Process = SandboxProcess;
using CodexLimitsWidget;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

if (args.Length == 1 && args[0] == "--child") return FakeProvider.Run();
var root = Path.Combine(AppContext.BaseDirectory, "fixture-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
Environment.SetEnvironmentVariable("CODEX_HOME",root);
Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR",root);
var mode = Path.Combine(root,"mode.txt");
var rev = Path.Combine(root,".credentials.json");
var checks = new List<object>();
int failed = 0;
void Check(string title, Func<bool> test)
{
    bool ok;
    string? error = null;
    try { ok = test(); }
    catch(Exception e) { ok = false; error = e.GetType().Name; }
    if (!ok) { failed++; Console.Error.WriteLine($"FAILED {title} {error}"); }
    checks.Add(new {title,passed=ok,error});
}
void Step(string action) => File.WriteAllText(mode,action);
var date = DateTimeOffset.FromUnixTimeSeconds(1750000000);
UsageSnapshot C(string json) => CodexBridge.Normalize(JsonSerializer.Deserialize<JsonElement>(json),date,null);
UsageSnapshot A(string json) => ClaudeBridge.Normalize(JsonSerializer.Deserialize<JsonElement>(json),date);
UsageSnapshot WindowC(string w) => C("{\"rateLimits\":{\"primary\":"+w+"}}");
UsageSnapshot WindowA(string w) => A("{\"rate_limits_available\":true,\"rate_limits\":{\"five_hour\":"+w+"}}");
Check("Codex no limits",()=>C("{}").Status=="unavailable");
Check("Codex null",()=>C("null").Status=="unavailable");
Check("Codex non-object",()=>C("[]").Status=="unavailable");
Check("Codex malformed slots",()=>C("""{"rateLimits":{"primary":32,"secondary":true}}""").Windows.Count==0);
Check("Codex zero used",()=>WindowC("""{"usedPercent":0}""").Windows.Single().RemainingPercent==100);
Check("Codex fully spent",()=>WindowC("""{"usedPercent":100}""").Windows.Single().RemainingPercent==0);
Check("Codex excess",()=>WindowC("""{"usedPercent":120}""").Windows.Single().RemainingPercent==0);
Check("Codex below one percent",()=>WindowC("""{"usedPercent":99.875}""").Windows.Single().RemainingPercent==.125);
Check("Codex negative used never ready",()=>WindowC("""{"usedPercent":-1}""").Status!="ready");
Check("Codex numbers in quotes never ready",()=>WindowC("""{"usedPercent":"10"}""").Status!="ready");
Check("Codex empty slot never ready",()=>WindowC("{}").Status!="ready");
Check("Codex no reset fabricated",()=>WindowC("""{"usedPercent":50,"resetsAt":253402300800}""").Windows.Single().ResetAtUnix is null);
Check("Codex no duration fabricated",()=>WindowC("""{"usedPercent":50,"windowDurationMins":-100}""").Windows.Single().WindowMinutes is null);
Check("Codex one valid slot remains useful",()=>C("""{"rateLimits":{"primary":{"usedPercent":null},"secondary":{"usedPercent":15,"windowDurationMins":10080}}}""") is {Status:"ready"} s&&s.Windows.Any(w=>w.RemainingPercent==85&&w.WindowMinutes==10080));
Check("Codex duplicate matching primary/secondary",()=>C("""{"rateLimits":{"primary":{"usedPercent":11,"windowDurationMins":300},"secondary":{"usedPercent":11,"windowDurationMins":300}}}""").Windows.Count==1);
Check("Codex legacy fallback when map empty",()=>C("""{"rateLimitsByLimitId":{},"rateLimits":{"primary":{"usedPercent":11}}}""").Windows.Single().RemainingPercent==89);
Check("Codex account before per-model",()=>C("""{"rateLimitsByLimitId":{"beta":{"primary":{"usedPercent":11}},"codex":{"primary":{"usedPercent":55}}}}""").Windows.Select(w=>w.RemainingPercent).SequenceEqual(new double?[]{45,89}));
Check("Codex no duplicate from legacy",()=>C("""{"rateLimitsByLimitId":{"codex":{"primary":{"usedPercent":11}}},"rateLimits":{"primary":{"usedPercent":50}}}""").Windows.Single().RemainingPercent==89);
Check("Codex ignored unknown resets",()=>C("""{"rateLimitResetCredits":{"availableCount":-1}}""").CreditsText is null);
Check("Codex non-numeric credits never in quota percent",()=>C("""{"rateLimits":{"credits":{"unlimited":true},"primary":{"usedPercent":50}}}""") is { CreditsText:not null } got && got.Windows.Single().RemainingPercent==50);

Check("Claude non-object",()=>A("null").Status=="unavailable");
Check("Claude absent availability",()=>A("""{"rate_limits":{"five_hour":{"utilization":20}}}""").Status=="unavailable");
Check("Claude signed out excludes stray data",()=>A("""{"rate_limits_available":false,"rate_limits":{"five_hour":{"utilization":10}}}""") is {Status:"not-applicable",Windows.Count:0});
Check("Claude absent slots",()=>A("""{"rate_limits_available":true,"rate_limits":{}}""").Status=="unavailable");
Check("Claude non-objects ignored",()=>WindowA("false").Windows.Count==0);
Check("Claude empty object never ready",()=>WindowA("{}").Status!="ready");
Check("Claude negative never ready",()=>WindowA("""{"utilization":-1}""").Status!="ready");
Check("Claude over 100 never ready",()=>WindowA("""{"utilization":101}""").Status!="ready");
Check("Claude strings never ready",()=>WindowA("""{"utilization":"100"}""").Status!="ready");
Check("Claude fully spent",()=>WindowA("""{"utilization":100}""").Windows.Single().RemainingPercent==0);
Check("Claude hundred left",()=>WindowA("""{"utilization":0}""").Windows.Single().RemainingPercent==100);
Check("Claude fractional quota",()=>WindowA("""{"utilization":99.75}""").Windows.Single().RemainingPercent==.25);
Check("Claude local date rejected",()=>WindowA("""{"utilization":1,"resets_at":"2026-11-01T18:00:00"}""").Windows.Single().ResetAtUnix is null);
Check("Claude invalid calendar rejected",()=>WindowA("""{"utilization":1,"resets_at":"2026-02-31T18:00:00Z"}""").Windows.Single().ResetAtUnix is null);
Check("Claude ISO offset normalized",()=>WindowA("""{"utilization":1,"resets_at":"2026-11-01T18:00:00.012345+06:00"}""").Windows.Single().ResetAtUnix==new DateTimeOffset(2026,11,1,12,0,0,TimeSpan.Zero).ToUnixTimeSeconds());
Check("Claude weekly only remains weekly",()=>A("""{"rate_limits_available":true,"rate_limits":{"seven_day":{"utilization":85}}}""").Windows.Single() is {Id:"claude:seven_day",RemainingPercent:15,WindowMinutes:10080});
Check("Claude model duplicate, blank and control chars",()=>A("""{"rate_limits_available":true,"rate_limits":{"seven_day_opus":{"utilization":15},"model_scoped":[{"display_name":"opus","utilization":20},{"display_name":"  "},{"display_name":"Demo\n","utilization":19}]}}""").Windows is {Count:2} w && w.Last().Label.EndsWith("Demo"));
Check("Claude extra usage does not become a quota",()=>A("""{"rate_limits_available":true,"rate_limits":{"extra_usage":{"is_enabled":true}}}""") is {Windows.Count:0,CreditsText:not null});
Check("Claude read-only launch flags",()=>ClaudeBridge.CreateStartInfo("fake",root,root).ArgumentList.Contains("--tools=")&&ClaudeBridge.CreateStartInfo("fake",root,root).ArgumentList.Contains("--no-session-persistence"));

ProcessStartInfo FakeStart()
{
    var start=new ProcessStartInfo(Environment.ProcessPath!) {WorkingDirectory=root,CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardInput=true,RedirectStandardError=true};
    start.Environment.Clear();
    start.Environment["SystemRoot"]=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    start.ArgumentList.Add("--child");
    return start;
}

await using(var bridge=new ClaudeBridge(root,FakeStart,TimeSpan.FromSeconds(2)))
{
    Task<UsageSnapshot> Read()=>bridge.ReadAsync(CancellationToken.None);
    Step("ok");
    var ok=await Read();
    Check("Claude native protocol first read",()=>ok is {Status:"ready",Windows.Count:1} && ok.Windows.Single().RemainingPercent==75);
    Step("partial");
    var cached=await Read();
    Check("Claude incomplete response preserves last good value",()=>cached.Status=="cached"&&cached.FetchedAt==ok.FetchedAt&&cached.Windows.Single().RemainingPercent==75);
    Step("ok"); ok=await Read();
    Step("bad-data"); cached=await Read();
    Check("Claude invalid values preserve last good value",()=>cached.Status=="cached"&&cached.FetchedAt==ok.FetchedAt&&cached.Windows.Single().RemainingPercent==75);
    Step("ok"); ok=await Read();
    Step("reject"); cached=await Read();
    Check("Claude failed control request preserved snapshot",()=>cached.Status=="cached"&&cached.FetchedAt==ok.FetchedAt);
    Check("Claude errors do not expose raw protocol",()=>!(cached.Message??"").Contains("fixture-marker"));
    Step("new"); var current=await Read();
    Check("Claude recovered after rejection",()=>current.Status=="ready"&&current.Windows.Single().RemainingPercent==90);
    Step("logout"); var logout=await Read();
    Check("Claude sign out clears state",()=>logout is {Status:"not-applicable",Windows.Count:0});
    Step("eof"); var noData=await Read();
    Check("Claude exit after logout cannot restore private data",()=>noData is {Status:"error",Windows.Count:0});
    Step("ok"); ok=await Read();
    Step("hang"); cached=await Read();
    Check("Claude hung RPC returns previous data stale",()=>cached.Status=="cached"&&cached.FetchedAt==ok.FetchedAt);
    Step("noise"); current=await Read();
    Check("Claude recovers and ignores malformed lines, notifications and unmatched IDs",()=>current.Status=="ready"&&current.Windows.Single().RemainingPercent==75);
    Step("rotate"); current=await Read();
    Check("Claude metadata change in flight",()=>current is {Status:"account-changed",Windows.Count:0});
    Step("ok"); current=await Read();
    File.AppendAllText(rev, "fixture");
    Step("reject"); current=await Read();
    Check("Claude metadata change before failure",()=>current is {Status:"account-changed",Windows.Count:0});
    Step("hang");
    using var cts = new CancellationTokenSource(200);
    bool cancelled=false;
    try { await bridge.ReadAsync(cts.Token); } catch(OperationCanceledException) {cancelled=true;}
    Check("Claude explicit cancel",()=>cancelled);
    Step("ok");
    var reads=await Task.WhenAll(Enumerable.Range(0,5).Select(_=>Read()));
    Check("Claude serializes concurrent readers after cancellation",()=>reads.All(r=>r.Status=="ready"&&r.Windows.Single().RemainingPercent==75));
}
await using(var missing=new ClaudeBridge(root,()=>throw new FileNotFoundException(),TimeSpan.FromSeconds(2)))
{
    var none=await missing.ReadAsync(CancellationToken.None);
    Check("Claude missing binary",()=>none is {Status:"not-installed",Windows.Count:0});
    await missing.DisposeAsync();
    bool stopped=false;
    try {await missing.ReadAsync(CancellationToken.None);} catch(ObjectDisposedException) {stopped=true;}
    Check("Claude disposal is final and idempotent",()=>stopped);
}

await using(var bridge=new ClaudeBridge(root,FakeStart,TimeSpan.FromSeconds(2)))
{
    Step("ok");
    await bridge.ReadAsync(CancellationToken.None);
    Step("rotate-error"); var current=await bridge.ReadAsync(CancellationToken.None);
    Check("Claude identity changes during RPC failure",()=>current is {Status:"account-changed",Windows.Count:0});
    Step("ok");
    await bridge.ReadAsync(CancellationToken.None);
    Step("hang");
    var queued = bridge.ReadAsync(CancellationToken.None);
    await Task.Delay(100);
    await bridge.DisposeAsync();
    Check("Claude disposal cancels an ongoing read",()=>queued.IsCanceled);
}
await using(var codex=new CodexBridge())
{
    // Wire a local pipe into the bridge to exercise actual RPC and cache logic.
    // SandboxProcess disallows process discovery even if the fake process fails.
    var field=typeof(CodexBridge).GetField("process", BindingFlags.NonPublic|BindingFlags.Instance) ?? throw new MissingFieldException();
    async Task<UsageSnapshot> ReadCodex(string action)
    {
        Step(action);
        if (field.GetValue(codex) is null)
        {
            var mock=new SandboxProcess {StartInfo=FakeStart()};
            if(!mock.Start())throw new IOException();
            field.SetValue(codex,mock);
        }
        using var limit = new CancellationTokenSource(5000);
        return await codex.ReadAsync(limit.Token);
    }
    var ok=await ReadCodex("ok");
    Check("Codex authenticated RPC",()=>ok is {Status:"ready",PlanType:"test"}&&ok.Windows.Single().RemainingPercent==60);
    var current=await ReadCodex("partial");
    Check("Codex partial response leaves cache stale",()=>current.Status=="cached"&&current.FetchedAt==ok.FetchedAt&&current.Windows.Single().RemainingPercent==60);
    current=await ReadCodex("bad-data");
    Check("Codex negative quota preserves good cache",()=>current.Status=="cached"&&current.FetchedAt==ok.FetchedAt&&current.Windows.Single().RemainingPercent==60);
    current=await ReadCodex("reject");
    Check("Codex rejected RPC is stale and sanitized",()=>current.Status=="cached"&&current.FetchedAt==ok.FetchedAt&&!(current.Message??"").Contains("fixture-marker"));
    current=await ReadCodex("new");
    Check("Codex recovers with a new value",()=>current.Status=="ready"&&current.Windows.Single().RemainingPercent==90);
    current=await ReadCodex("logout");
    Check("Codex sign out",()=>current is {Status:"signed-out",Windows.Count:0});
    current=await ReadCodex("reject");
    Check("Codex post sign-out failure cannot recover previous data",()=>current is {Status:"error",Windows.Count:0});
    await ReadCodex("ok");
    current=await ReadCodex("rotate");
    Check("Codex identity changes during successful RPC",()=>current is {Status:"account-changed",Windows.Count:0});
    await ReadCodex("ok");
    current=await ReadCodex("rotate-error");
    Check("Codex identity changes during failed RPC",()=>current is {Status:"account-changed",Windows.Count:0});
    ok=await ReadCodex("ok");
    current=await ReadCodex("eof");
    Check("Codex pipe closure returns marked stale data",()=>current.Status=="cached"&&current.FetchedAt==ok.FetchedAt);
    current=await ReadCodex("ok");
    Check("Codex recovered after pipe closure",()=>current.Status=="ready"&&current.Windows.Single().RemainingPercent==60);
}

foreach(var file in new[]{"mode.txt",".credentials.json","auth.json"}) File.Delete(Path.Combine(root,file));
Directory.Delete(root);
var output=new { source="offline fake JSON, in-process checks and child-process pipe exchanges",passed=checks.Count-failed,failed,checks };
Console.WriteLine(JsonSerializer.Serialize(output,new JsonSerializerOptions{WriteIndented=true}));
return failed>0?1:0;

sealed class SandboxProcess : System.Diagnostics.Process
{
    public new bool Start()
    {
        if (StartInfo.FileName!=Environment.ProcessPath ||
            StartInfo.ArgumentList.Count!=1 || StartInfo.ArgumentList[0]!="--child") throw new InvalidOperationException("Only local fixture child can run");
        return base.Start();
    }
    public static new SandboxProcess Start(ProcessStartInfo info) => throw new InvalidOperationException("External process discovery disabled");
}

static class FakeProvider
{
    static void Write(object data)=>Console.WriteLine(JsonSerializer.Serialize(data));
    public static int Run()
    {
        while (Console.ReadLine() is { } line)
        {
            var frame=JsonSerializer.Deserialize<JsonElement>(line);
            var step=File.ReadAllText("mode.txt");
            if (frame.TryGetProperty("method",out var method))
            {
                int id=frame.GetProperty("id").GetInt32();
                if(method.GetString()=="account/read")
                {
                    if(step=="logout") Write(new{id,result=new{account=(object?)null}});
                    else Write(new{id,result=new{account=new{type="chatgpt",planType="test"}}});
                    continue;
                }
                if(method.GetString()!="account/rateLimits/read")return 2;
                if(step.StartsWith("rotate"))File.AppendAllText("auth.json","fixture");
                if(step=="eof")return 0;
                if(step is "rotate-error" or "reject")Write(new{id,error="fixture-marker"});
                else if(step=="partial")Write(new{id,result=new{}});
                else Write(new{id,result=new{rateLimits=new{primary=new{usedPercent=step=="bad-data"?-1:step=="new"?10:40,windowDurationMins=10080}}}});
                continue;
            }
            var request=frame.GetProperty("request");
            var request_id=frame.GetProperty("request_id").GetString();
            void Respond(object body)=>Write(new{type="control_response",response=new{request_id,subtype="success",response=body}});
            if(request.GetProperty("subtype").GetString()=="initialize"){Respond(new{});continue;}
            if(request.GetProperty("subtype").GetString()!="get_usage"||!request.GetProperty("skip_behaviors").GetBoolean())return 3;
            if(step.StartsWith("rotate"))File.AppendAllText(".credentials.json","fixture");
            switch (step)
            {
                case "hang":Thread.Sleep(10000);return 0;
                case "eof":return 0;
                case "reject":case "rotate-error":Write(new{type="control_response",response=new{request_id,subtype="error",error="fixture-marker"}});continue;
                case "partial":Respond(new{rate_limits_available=true});continue;
                case "logout":Respond(new{rate_limits_available=false});continue;
                case "noise":
                    Console.WriteLine("not JSON");
                    Write(new{type="system"});
                    Write(new{type="control_response",response=new{request_id="unmatched",subtype="error"}});
                    break;
            }
            Respond(new{rate_limits_available=true,rate_limits=new{five_hour=new{utilization=step=="bad-data"?-5:step=="new"?10:25}}});
        }
        return 0;
    }
}
