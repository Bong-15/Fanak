# Builds the ready-to-copy folder dist\Fanak with the C# compiler included in Windows.
# Python 3.12 with the advanced engine dependencies is required for packaging.
param([string]$PythonExe = 'python')
$ErrorActionPreference = 'Stop'

$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fw 'csc.exe'
if (-not (Test-Path $csc)) { throw "C# compiler not found: $csc" }

$root = $PSScriptRoot
$out = Join-Path $root 'dist\Fanak'
New-Item -ItemType Directory -Force -Path $out | Out-Null

$refs = @(
    "$fw\WPF\PresentationCore.dll",
    "$fw\WPF\PresentationFramework.dll",
    "$fw\WPF\WindowsBase.dll",
    "$fw\System.Xaml.dll",
    "$fw\System.Windows.Forms.dll",
    "$fw\System.Drawing.dll",
    "$fw\System.IO.Compression.dll",
    "$fw\System.Management.dll",
    "$fw\System.Xml.dll",
    "$fw\System.Xml.Linq.dll",
    "$fw\System.Web.Extensions.dll",
    "$fw\System.Runtime.WindowsRuntime.dll",
    "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Runtime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.dll",
    "$env:WINDIR\System32\WinMetadata\Windows.Data.winmd",
    "$env:WINDIR\System32\WinMetadata\Windows.Foundation.winmd",
    "$env:WINDIR\System32\WinMetadata\Windows.Globalization.winmd",
    "$env:WINDIR\System32\WinMetadata\Windows.Graphics.winmd",
    "$env:WINDIR\System32\WinMetadata\Windows.Media.winmd",
    "$env:WINDIR\System32\WinMetadata\Windows.Storage.winmd",
    "$env:WINDIR\System32\WinMetadata\Windows.UI.winmd"
) | ForEach-Object { "/r:$_" }

$sources = Get-ChildItem -Path (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName }
$icon = Join-Path $root 'src\Fanak.ico'

& $csc /nologo /target:winexe /optimize+ /codepage:65001 "/win32icon:$icon" "/resource:$icon,Fanak.ico" "/out:$out\Fanak.exe" $refs $sources
if ($LASTEXITCODE -ne 0) { throw "Build failed (exit code $LASTEXITCODE)" }
& $csc /nologo /target:winexe /optimize+ /codepage:65001 "/out:$out\FanakUpdater.exe" "/r:$fw\System.IO.Compression.dll" "/r:$fw\System.Windows.Forms.dll" (Join-Path $root 'src\UpdatePackage.cs') (Join-Path $root 'tools\WindowsUpdater.cs')
if ($LASTEXITCODE -ne 0) { throw 'Updater build failed' }

Copy-Item -Path (Join-Path $root 'package\*') -Destination $out -Force
& (Join-Path $root 'tools\BundleQpdf.ps1') -Destination (Join-Path $out 'qpdf')
& $PythonExe (Join-Path $root 'macos\fetch_model.py')
if ($LASTEXITCODE -ne 0) { throw 'AI model preparation failed' }
Push-Location (Join-Path $root 'macos')
try {
    & $PythonExe -m PyInstaller --noconfirm --clean --onedir --console --name FanakAdvanced `
        --distpath (Join-Path $out 'advanced') --workpath (Join-Path $root 'dist\advanced-build') `
        --add-data 'models/u2netp.onnx:models' --collect-all onnxruntime --collect-all imageio_ffmpeg `
        --collect-all pypdfium2 --collect-all pypdfium2_raw --collect-all pillow_heif --collect-all pikepdf `
        --collect-all jakal_hwpx windows_advanced.py
    if ($LASTEXITCODE -ne 0) { throw 'Advanced engine packaging failed' }
    & $PythonExe -c "from pathlib import Path; from configure_bundle import license_files; import sys; license_files(Path(sys.argv[1]))" (Join-Path $out 'ThirdPartyLicenses')
    if ($LASTEXITCODE -ne 0) { throw 'Third-party license collection failed' }
} finally { Pop-Location }
Copy-Item (Join-Path $root 'macos\THIRD_PARTY.md') (Join-Path $out 'ThirdParty-Notice.md') -Force
Write-Output "Built: $out"
