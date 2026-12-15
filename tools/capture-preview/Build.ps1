#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$OcrEngineDirectory,
    [Parameter(Mandatory)][string]$ScrollCaptureDirectory,
    [Parameter(Mandatory)][string]$OfflinePackDirectory
)
$ErrorActionPreference='Stop'
$project=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$dest=[IO.Path]::GetFullPath($OutputDirectory)
if(Test-Path -LiteralPath $dest){throw 'Choose a new output directory. Never build over an installation or an existing Data directory.'}
$pack=(Resolve-Path -LiteralPath $OfflinePackDirectory).Path
$manifest=Get-Content -LiteralPath (Join-Path $pack 'current.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$expected=Get-Content -LiteralPath (Join-Path $project 'modules\capture\offline\catalog.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$id=$manifest.Catalog.Identity
if($id -cnotmatch '^pack-[0-9]+-[A-F0-9]{16}$' -or
   $expected.Revision -ne $manifest.Catalog.Revision -or
   ($expected.Artifacts.Sha256 -join ';') -ne ($manifest.Catalog.Artifacts.Sha256 -join ';')){
    throw 'Use a trusted offline pack installed from the bundled catalog.'
}
foreach($file in @('worker.py','runtime\python.exe','models\en_zh\model\model.bin','models\zh_en\model\model.bin')){
    if(!(Test-Path -LiteralPath (Join-Path $pack "$id\$file") -PathType Leaf)){throw "Missing translation payload: $file"}
}
# Build the integrated desktop app with its normal component validation first.
# Only the separate preview receives a different executable entry point.
$stage=Join-Path (Split-Path $dest -Parent) ('capture-build-'+[Guid]::NewGuid().ToString('N'))
& "$project\build.ps1" -OutputDirectory $stage -OcrEngineDirectory $OcrEngineDirectory -ScrollCaptureDirectory $ScrollCaptureDirectory
$rsp=Join-Path $stage 'compile.rsp'
$preview=Join-Path $stage 'preview.rsp'
$commands=[IO.File]::ReadAllText($rsp)
if(!$commands.Contains('/main:MoriDesk.Entry')){throw 'Unexpected application entry point.'}
$commands=$commands.Replace('/main:MoriDesk.Entry','/main:MoriDesk.CapturePreview')+[Environment]::NewLine+'"'+(Join-Path $PSScriptRoot 'CapturePreview.cs')+'"'
[IO.File]::WriteAllText($preview,$commands,[Text.UTF8Encoding]::new($false))
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" ('@'+$preview)
if($LASTEXITCODE -ne 0){throw 'Capture preview compilation failed.'}
New-Item -ItemType Directory -Path $dest | Out-Null
Get-ChildItem -LiteralPath $stage -File | Where-Object {
    $_.Extension -in @('.dll','.md','.txt','.ico','.png') -or
    $_.Name -in @('Mori.exe','Mori.exe.config','Nook.LineOcr.exe')
} | Copy-Item -Destination $dest
foreach($name in @('ocr-engine','scroll-capture','model-licenses','svg-licenses','webview2-licenses','symspell',
                   'tessdata','x64','image-codecs','pdf-text','preview-support')){
    Copy-Item -LiteralPath (Join-Path $stage $name) -Destination $dest -Recurse
}
foreach($name in @('THIRD-PARTY-NOTICES.md','licenses')){
    Copy-Item -LiteralPath (Join-Path $project "modules\capture\$name") -Destination $dest -Recurse
}
$offline=Join-Path $dest 'Data\capture\offline-translation'
New-Item -ItemType Directory -Path $offline -Force | Out-Null
foreach($name in @('current.json',$id)){
    Copy-Item -LiteralPath (Join-Path $pack $name) -Destination $offline -Recurse
}
$test=Start-Process -FilePath (Join-Path $dest 'Mori.exe') -ArgumentList '--capture-preview-self-test' -WindowStyle Hidden -Wait -PassThru
if($test.ExitCode -ne 0){throw "Preview startup check failed with exit code $($test.ExitCode)."}
Write-Output "Capture preview built in $dest. Build intermediates: $stage"
