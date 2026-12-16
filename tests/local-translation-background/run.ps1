#requires -Version 5.1
# Use a new output folder outside the checkout. It will contain a private
# copy of the engines, translated.png and result.json. No desktop capture.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BuildDirectory,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$InputPng,
    [switch]$CompileOnly
)
$ErrorActionPreference = 'Stop'
$build = (Resolve-Path -LiteralPath $BuildDirectory).ProviderPath
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw "Use a new output directory: $output" }
if ($output.StartsWith(($build.TrimEnd('\') + '\'), [StringComparison]::OrdinalIgnoreCase)) {
    throw 'OutputDirectory must be outside BuildDirectory.'
}
$arguments = @($output)
if ($InputPng) {
    $png = (Resolve-Path -LiteralPath $InputPng).ProviderPath
    if ([IO.Path]::GetExtension($png) -ne '.png' -or ![IO.File]::Exists($png)) { throw 'Expected a PNG file.' }
    $arguments += $png
}
if (!$CompileOnly) {
    foreach ($file in @('ocr-engine\Nook.Ocr.exe', 'translator-engine\runtime\python.exe', 'translator-engine\worker.py')) {
        if (!(Test-Path -LiteralPath (Join-Path $build $file) -PathType Leaf)) { throw "Missing component: $file" }
    }
}
# Exercise native tokenization and inference below a non-ASCII Windows path.
# Build the name from code points so Windows PowerShell 5.1 reads it too.
$bin = Join-Path $output ('bin ' + [char]0x6D4B + [char]0x8BD5)
New-Item -ItemType Directory -Path $bin | Out-Null
Copy-Item -LiteralPath "$build\Mori.exe" -Destination $bin
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$refs = @('PresentationCore.dll','PresentationFramework.dll','WindowsBase.dll') | ForEach-Object {
    '/r:' + (Join-Path $framework ('WPF\' + $_))
}
# Mori grants internal access to QingJie.Tests.
$exe = Join-Path $bin 'QingJie.Tests.exe'
& "$framework\csc.exe" /nologo /target:exe /platform:x64 /optimize+ /codepage:65001 "/out:$exe" "/r:$bin\Mori.exe" /r:System.Xaml.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll @refs "$PSScriptRoot\SnapshotTest.cs"
if ($LASTEXITCODE -ne 0) { throw 'Could not compile the screenshot test.' }
if ($CompileOnly) { return }

Get-ChildItem -LiteralPath $build -File -Filter '*.dll' | Copy-Item -Destination $bin
Copy-Item -LiteralPath "$build\Mori.exe.config" -Destination "$bin\QingJie.Tests.exe.config"
foreach ($name in @('ocr-engine','translator-engine','tessdata','symspell','x64','Nook.LineOcr.exe')) {
    Copy-Item -LiteralPath (Join-Path $build $name) -Destination $bin -Recurse
}
Push-Location -LiteralPath $bin
try {
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "Screenshot test failed. See $output\result.json" }
} finally {
    Pop-Location
}
