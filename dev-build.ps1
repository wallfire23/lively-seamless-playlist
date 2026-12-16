# Builds the Lively core and WinUI app (Debug, x64) and assembles a runnable dev copy.
# Player plugins (Mpv, WebView2) and the Watchdog are not in the repo; they are copied
# once from the installed Lively. The UI plugin is always our own fresh build.
param(
    [string]$Configuration = "Debug",
    [string]$InstalledLively = "$env:LOCALAPPDATA\Programs\Lively Wallpaper"
)
$ErrorActionPreference = "Stop"
$src = Join-Path $PSScriptRoot "src\Lively"
$coreOut = Join-Path $src "Lively\bin\x64\$Configuration\net9.0-windows10.0.18362.0"
$uiOut   = Join-Path $src "Lively.UI.WinUI\bin\x64\$Configuration\net9.0-windows10.0.22621.0"

if (Get-Process -Name Lively, Lively.UI.WinUI -ErrorAction SilentlyContinue) {
    throw "Lively is running. Quit it from the tray icon first."
}

foreach ($proj in "Lively\Lively.csproj", "Lively.UI.WinUI\Lively.UI.WinUI.csproj") {
    dotnet build (Join-Path $src $proj) -c $Configuration -p:Platform=x64 -nologo -v:q -clp:ErrorsOnly
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $proj" }
}

$plugins = Join-Path $coreOut "Plugins"
foreach ($name in "Mpv", "WebView2", "Watchdog") {
    $dest = Join-Path $plugins $name
    if (-not (Test-Path $dest)) {
        $from = Join-Path $InstalledLively "Plugins\$name"
        if (-not (Test-Path $from)) { throw "Missing $from (is Lively installed?)" }
        Copy-Item $from $dest -Recurse
    }
}

$uiDest = Join-Path $plugins "UI"
if (Test-Path $uiDest) { Remove-Item $uiDest -Recurse -Force }
Copy-Item $uiOut $uiDest -Recurse

Write-Host "Ready: $(Join-Path $coreOut 'Lively.exe')"
