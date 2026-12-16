param([string]$SourceDir=(Join-Path $PSScriptRoot '..\ui'))
$ErrorActionPreference='Stop'
$job=Join-Path $PSScriptRoot ('tmp-'+[guid]::NewGuid().ToString('N').Substring(0,8))
$ui=Join-Path $job 'ui'
$dest=Join-Path $job 'results'
New-Item -ItemType Directory -Path $ui,$dest -Force | Out-Null
Get-ChildItem $SourceDir -File | Copy-Item -Destination $ui
Copy-Item (Join-Path $PSScriptRoot 'VisualChecks.cs') -Destination $ui
$f=Join-Path $ui 'MainWindow.InteractionChecks.cs'
$body=[IO.File]::ReadAllText($f)
$hook='        File.WriteAllText(path, JsonSerializer.Serialize(new'
if(!$body.Contains($hook)){throw 'Test hook not found'}
[IO.File]::WriteAllText($f,$body.Replace($hook,'        await ReviewAsync(Path.GetDirectoryName(path)!, Check);'+[Environment]::NewLine+$hook))
$fixture=Join-Path $job 'fixture.json'
[IO.File]::WriteAllText($fixture,'[{"FetchedAt":"2024-01-01T12:00:00Z","Status":"ready","Message":null,"PlanType":"TEST","Windows":[],"CreditsText":null}]')
dotnet build "$ui\CodexLimitsWidget.csproj" -p:NuGetAudit=false -c Release -v:q
if($LASTEXITCODE){throw "Build error"}
$exe=Join-Path $ui 'bin\Release\net10.0-windows\CodexLimitsWidget.exe'
$previousOrg=$env:CODEX_WIDGET_ORG
try {
    $env:CODEX_WIDGET_ORG='Example Labs'
    & $exe --fixture $fixture --interaction-check "$dest\interaction.json" --exit-after-capture | Out-Null
} finally {
    $env:CODEX_WIDGET_ORG=$previousOrg
}
if($LASTEXITCODE -or !(Test-Path -LiteralPath "$dest\interaction.json")){throw "QA process failed ($LASTEXITCODE)"}
$result=Get-Content "$dest\interaction.json" -Raw | ConvertFrom-Json
$result | Select-Object passed,failed | Format-List
$result.checks | Where-Object {-not $_.passed}
$dest
if($result.failed){throw 'Review failed'}
