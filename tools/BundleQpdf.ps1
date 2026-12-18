param([Parameter(Mandatory = $true)][string]$Destination)

$ErrorActionPreference = 'Stop'
$version = '12.4.3'
$name = "qpdf-$version-mingw64"
$sha256 = 'a57bcfb65b55586401a53a70a723c5ab831cbfcd88333ed230e401ba10b885fb'
$cache = Join-Path $PSScriptRoot '.qpdf-cache'
$archive = Join-Path $cache "$name.zip"
New-Item -ItemType Directory -Force -Path $cache, $Destination | Out-Null

if (-not (Test-Path -LiteralPath $archive)) {
    Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/qpdf/qpdf/releases/download/v$version/$name.zip" -OutFile $archive
}
if ((Get-FileHash -Algorithm SHA256 -LiteralPath $archive).Hash.ToLowerInvariant() -ne $sha256) {
    throw "QPDF checksum mismatch. Delete this download and retry: $archive"
}

Expand-Archive -LiteralPath $archive -DestinationPath $cache -Force
$bin = Join-Path (Join-Path $cache $name) 'bin'
Copy-Item -LiteralPath (Join-Path $bin 'qpdf.exe') -Destination $Destination -Force
Get-ChildItem -LiteralPath $bin -Filter '*.dll' | Copy-Item -Destination $Destination -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Qpdf-LICENSE.txt') -Destination (Join-Path $Destination 'LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Qpdf-NOTICE.md') -Destination (Join-Path $Destination 'NOTICE.md') -Force
$licenses = Join-Path $Destination 'third-party-licenses'
New-Item -ItemType Directory -Force -Path $licenses | Out-Null
Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'qpdf-third-party') -File | Copy-Item -Destination $licenses -Force
& (Join-Path $Destination 'qpdf.exe') --copyright | Out-File -FilePath (Join-Path $Destination 'COPYRIGHT.txt') -Encoding utf8
if ($LASTEXITCODE -ne 0) { throw 'QPDF engine failed to start' }
