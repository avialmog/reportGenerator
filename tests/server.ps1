# בודק את ReportServer.exe כמו שמורידים אותו: קובץ אחד בתיקייה ריקה, קודם בחלון ואחר כך כ-Service
param([string]$Exe)
$ErrorActionPreference = 'Stop'
$folder = Join-Path $env:RUNNER_TEMP 'Report Server'
New-Item -ItemType Directory -Force "$folder\App_Data\reports" | Out-Null
Copy-Item $Exe $folder
Copy-Item "$PSScriptRoot/runner-report.json" "$folder\App_Data\reports\test_0123456789abcdef0123456789abcdef.rson"
$server = "$folder\ReportServer.exe"
$site = 'http://localhost:5080'

function Invoke-Server { $null | & $server @args; if ($LASTEXITCODE -ne 0) { throw "$args failed: $LASTEXITCODE" } }
function Wait-Site { foreach ($i in 1..60) { try { return (Invoke-WebRequest $site -TimeoutSec 3).Content } catch { Start-Sleep 1 } }; throw 'The site does not answer' }
function Test-Site($where) {
  if ((Wait-Site) -notmatch '<html') { throw "${where}: no page" }
  $key = (Get-Content "$folder\appsettings.Local.json" -Raw | ConvertFrom-Json).Api.Keys.'my-app'
  $reports = Invoke-RestMethod "$site/api/v1/reports" -Headers @{ 'X-Api-Key' = $key }
  if (@($reports).Count -ne 1) { throw "${where}: $(@($reports).Count) reports" }
  $none = Invoke-WebRequest "$site/api/v1/reports" -SkipHttpErrorCheck
  if ($none.StatusCode -ne 401) { throw "${where}: $($none.StatusCode) without a key" }
  "${where}: ok"
}

Invoke-Server setup
Invoke-Server --script-worker
$empty = Join-Path $env:RUNNER_TEMP 'empty.txt'; New-Item -ItemType File -Force $empty | Out-Null
$window = Start-Process $server -PassThru -RedirectStandardInput $empty -WorkingDirectory $env:RUNNER_TEMP
Test-Site 'window'
$window.Kill($true); $window.WaitForExit()

Invoke-Server install
Test-Site 'service'
$service = Get-CimInstance Win32_Service -Filter "Name='ReportGeneratorServer'"
"$($service.State) $($service.StartMode) $($service.StartName)"
if ($service.State -ne 'Running' -or $service.StartMode -ne 'Auto' -or $service.StartName -notmatch 'NT SERVICE') { throw 'Wrong service settings' }
# ה-Service כותב בתיקיית הנתונים, ומשתמש רגיל לא קורא את ההגדרות
$definition = @{ name = 'נשמר'; fields = @(@{ table = 'dbo.Orders'; column = 'OrderId' }) } | ConvertTo-Json -Depth 5
Invoke-RestMethod "$site/api/reports" -Method Post -ContentType 'application/json; charset=utf-8' -Body $definition | Out-Null
if (@(Get-ChildItem "$folder\App_Data\reports" -Filter *.rson).Count -ne 2) { throw 'The service did not save the report' }
if ((icacls "$folder\appsettings.Local.json" | Out-String) -match 'Users|Everyone') { throw 'The settings are open to every user' }
Invoke-Server install # התקנה חוזרת מעדכנת
Test-Site 'service again'

Invoke-Server uninstall
if (Get-Service ReportGeneratorServer -ErrorAction SilentlyContinue) { throw 'The service was left installed' }
if (-not (Test-Path "$folder\appsettings.Local.json")) { throw 'The settings were deleted' }
'uninstall: ok'
