$ErrorActionPreference = 'Stop'
$env:IDF_PATH = 'C:\Espressif\frameworks\esp-idf-v5.5.5'
$env:IDF_TOOLS_PATH = 'C:\Espressif'
$env:HOME = 'C:\EspressifHome'
$env:PATH = 'C:\Espressif\tools\idf-git\2.44.0\cmd;' + $env:PATH
$ProjectPath = $PSScriptRoot
$LogPath = Join-Path $ProjectPath 'build.log'
Start-Transcript -Path $LogPath -Force | Out-Null
try {
    Write-Host '=== ESP32-S3 KVM / build ===' -ForegroundColor Cyan
    Write-Host ('Project: ' + $ProjectPath)
    if (-not (Test-Path (Join-Path $env:IDF_PATH 'export.ps1'))) { throw "ESP-IDF not found: $env:IDF_PATH" }
    if (-not (Test-Path (Join-Path $ProjectPath 'CMakeLists.txt'))) { throw "Project not found: $ProjectPath" }
    & (Join-Path $env:IDF_PATH 'export.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'ESP-IDF export failed' }
    Set-Location -LiteralPath $ProjectPath
    & python (Join-Path $env:IDF_PATH 'tools\idf.py') --version
    if ($LASTEXITCODE -ne 0) { throw 'ESP-IDF Python unavailable' }
    if (-not (Test-Path (Join-Path $ProjectPath 'sdkconfig'))) {
        & python (Join-Path $env:IDF_PATH 'tools\idf.py') set-target esp32s3
        if ($LASTEXITCODE -ne 0) { throw 'set-target failed' }
    } else { Write-Host 'Existing sdkconfig: skipping set-target/fullclean' }
    # Enable TinyUSB HID for both fresh and previously configured builds.
    $SdkPath = Join-Path $ProjectPath 'sdkconfig'
    if (Test-Path $SdkPath) {
        $SdkContent = Get-Content -LiteralPath $SdkPath -Raw
        if ($SdkContent -notmatch '(?m)^CONFIG_TINYUSB_HID_COUNT=2\s*$') {
            $SdkContent = [regex]::Replace($SdkContent, '(?m)^CONFIG_TINYUSB_HID_COUNT=\d+\s*\r?\n?', '')
            $SdkContent = [regex]::Replace($SdkContent, '(?m)^# CONFIG_TINYUSB_HID_COUNT is not set\s*\r?\n?', '')
            $SdkContent = $SdkContent.TrimEnd() + [Environment]::NewLine + 'CONFIG_TINYUSB_HID_COUNT=2' + [Environment]::NewLine
            [System.IO.File]::WriteAllText($SdkPath, $SdkContent, [System.Text.UTF8Encoding]::new($false))
            Write-Host 'Enabled TinyUSB HID in existing sdkconfig' -ForegroundColor Yellow
            & python (Join-Path $env:IDF_PATH 'tools\idf.py') reconfigure
            if ($LASTEXITCODE -ne 0) { throw 'ESP-IDF reconfigure failed' }
        }
    }
    & python (Join-Path $env:IDF_PATH 'tools\idf.py') build
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    Write-Host 'BUILD SUCCESS: ESP32-S3 KVM' -ForegroundColor Green
} catch {
    Write-Host ('BUILD FAILED: ' + $_.Exception.Message) -ForegroundColor Red
    exit 1
} finally {
    Stop-Transcript | Out-Null
}

