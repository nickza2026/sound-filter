param([switch]$Test)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$OutDir = & .\output-dir.ps1
$fx = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$compiler = "$fx\csc.exe"
$refs = @('System.dll','System.Core.dll','System.Xml.dll','System.IO.Compression.dll','System.Runtime.Serialization.dll','System.Xaml.dll','System.Windows.Forms.dll','System.Drawing.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll') | ForEach-Object { "/r:$fx\$_" }
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
Copy-Item vendor\NAudio.dll,vendor\NAudio-License.txt $OutDir -Force
$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
& .\flac-build.cmd $vs $OutDir
if ($LASTEXITCODE) { throw 'FLAC build failed' }
$common=@('/nologo','/optimize+','/platform:x64','/codepage:65001','/r:vendor\NAudio.dll','Dsp.cs','AutoEq.cs','Rhythm.cs','Playback.cs','Flac.cs','AudioDevice.cs','AppAudioPolicy.cs','BrowserRoute.cs','Updates.cs')
& $compiler /target:winexe /win32icon:assets\SoundFilter.ico /out:$OutDir\SoundFilter.exe /resource:Main.xaml,Main.xaml @refs @common App.cs Mixer.cs Shell.cs Video.cs
if ($LASTEXITCODE) { throw 'C# build failed' }
if ($Test) {
    $ui = Start-Process -WindowStyle Hidden -FilePath "$PSScriptRoot\$OutDir\SoundFilter.exe" -ArgumentList '--check-ui' -PassThru
    if (!$ui.WaitForExit(15000)) { $ui.Kill(); throw 'UI test timeout' }
    if ($ui.ExitCode) { Get-Content "$OutDir\check-error.txt"; throw "UI test failed" }
    Write-Output 'PASS UI logo, profiles, modes, queue and search'
    & $compiler /target:exe /out:$OutDir\Checks.exe @refs @common tests\Checks.cs tests\RhythmTests.cs Video.cs
    if ($LASTEXITCODE) { throw 'Test build failed' }
    & "$OutDir\Checks.exe"
    if ($LASTEXITCODE) { throw 'Checks failed' }
}
