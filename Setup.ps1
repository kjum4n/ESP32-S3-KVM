$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$bytes=New-Object byte[] 12
[System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$key=[BitConverter]::ToString($bytes).Replace('-','')
if (!(Test-Path Firmware/main/password.h)) {
    ('#define PASSWORD "'+$key+'"') | Set-Content Firmware/main/password.h -Encoding ascii
    "S3-KVM  $key" | Set-Content WiFi.txt -Encoding ascii
}
foreach($pkg in 'AForge','AForge.Video','AForge.Video.DirectShow'){
    $id=$pkg.ToLowerInvariant()
    $temp=Join-Path $env:TEMP ([guid]::NewGuid().ToString())
    New-Item -ItemType Directory $temp | Out-Null
    Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/$id/2.2.5/$id.2.2.5.nupkg" -OutFile "$temp/package.zip" -UseBasicParsing
    Expand-Archive "$temp/package.zip" "$temp/lib"
    Get-ChildItem "$temp/lib" -Recurse -Filter "$pkg.dll" | Copy-Item -Destination $PSScriptRoot
}
& .\Windows\build.cmd
if($LASTEXITCODE){throw 'Windows build failed'}
