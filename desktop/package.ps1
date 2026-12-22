$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$out = & .\output-dir.ps1
& .\build.ps1 -Test
$version=(Get-Item -LiteralPath "$out\SoundFilter.exe").VersionInfo.ProductVersion
$bundle=Join-Path (Split-Path $PSScriptRoot -Parent) "Sound-Filter-Desktop-$version-x64.zip"
if ($out -ne "bin\v$version") { throw 'ProductVersion mismatch' }
$files = @("$out\SoundFilter.exe","$out\NAudio.dll","$out\SoundVideo.dll","$out\SoundFlac.dll","$out\NAudio-License.txt","README.md","ThirdParty.txt")
Compress-Archive -LiteralPath $files -DestinationPath $bundle -Force
$compiler = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $compiler /nologo /codepage:65001 /target:exe /platform:x64 /out:$out\UpdateTests.exe /r:System.Runtime.Serialization.dll /r:System.IO.Compression.dll Updates.cs tests\UpdateTests.cs
if ($LASTEXITCODE) { throw 'Update test build failed' }
& "$out\UpdateTests.exe" $bundle $version
if ($LASTEXITCODE) { throw 'Package validation failed' }
Write-Output $bundle
