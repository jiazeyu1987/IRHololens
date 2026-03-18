param(
    [string]$ScenePath = "Scenes\\TrackingSample.unity",
    [string]$BridgeHost = "0.0.0.0",
    [int]$Port = 18944,
    [int]$DurationSec = 20,
    [switch]$AllowNoClient
)

$ErrorActionPreference = "Stop"

Write-Host "== 1) Static scene wiring check ==" -ForegroundColor Cyan
python "client\\bridge_tests\\scene_bridge_check.py" --scene $ScenePath --assets-root "."
if ($LASTEXITCODE -ne 0) {
    throw "scene_bridge_check failed with exit code $LASTEXITCODE"
}

Write-Host ""
Write-Host "== 2) Bridge protocol smoke test (mock MRRegister server) ==" -ForegroundColor Cyan
Write-Host "Tip: Start Unity Play mode before this step if you want end-to-end validation." -ForegroundColor Yellow

$args = @(
    "client\\bridge_tests\\mock_mrregister_server.py",
    "--host", $BridgeHost,
    "--port", $Port,
    "--duration", $DurationSec
)
if ($AllowNoClient) {
    $args += "--allow-no-client"
}

python @args
if ($LASTEXITCODE -ne 0) {
    throw "mock_mrregister_server failed with exit code $LASTEXITCODE"
}

Write-Host ""
Write-Host "[DONE] bridge auto tests finished." -ForegroundColor Green
