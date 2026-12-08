param(
    [Parameter(Mandatory)][string]$ModDir,
    [Parameter(Mandatory)][string]$AndroidDllPath,
    [string]$BaseLibDir = "",
    [string]$LanIp = "",
    [string]$PackageName = "com.megacrit.sts2re"
)
$ErrorActionPreference = "Stop"

$stage = Join-Path $env:TEMP "sts2_android_mod_stage"
Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path "$stage\AlphaDefectAdvisor\spirenet" | Out-Null

Copy-Item $AndroidDllPath "$stage\AlphaDefectAdvisor\AlphaDefectAdvisor.dll" -Force
foreach ($f in @("AlphaDefectAdvisor.json", "AlphaDefectAdvisor.pck", "vocab.txt")) {
    Copy-Item (Join-Path $ModDir $f) "$stage\AlphaDefectAdvisor\$f" -Force
}
foreach ($d in @("assets", "cardstats")) {
    Copy-Item (Join-Path $ModDir $d) "$stage\AlphaDefectAdvisor\$d" -Recurse -Force
}
Copy-Item (Join-Path $ModDir "spirenet\vocab.json") "$stage\AlphaDefectAdvisor\spirenet\vocab.json" -Force

$endpoints = @("127.0.0.1:18765")
if ($LanIp) { $endpoints += "${LanIp}:18765" }
Set-Content -Path "$stage\AlphaDefectAdvisor\remote_worker.txt" -Value ($endpoints -join "`n") -Encoding ASCII

$tarItems = @("AlphaDefectAdvisor")
if ($BaseLibDir) {
    New-Item -ItemType Directory -Force -Path "$stage\BaseLib" | Out-Null
    Copy-Item "$BaseLibDir\*" "$stage\BaseLib\" -Recurse -Force
    $tarItems = @("BaseLib", "AlphaDefectAdvisor")
}

$tarPath = Join-Path $env:TEMP "sts2_phone_mods.tar"
tar.exe -cf $tarPath -C $stage @tarItems
adb push $tarPath /data/local/tmp/sts2_phone_mods.tar
adb shell "run-as $PackageName mkdir -p files/mods"
adb shell "run-as $PackageName tar -xf /data/local/tmp/sts2_phone_mods.tar -C files/mods"
adb shell "rm -f /data/local/tmp/sts2_phone_mods.tar"
Write-Host "Deployed AlphaDefectAdvisor (Android TCP bridge) to $PackageName/files/mods!"
