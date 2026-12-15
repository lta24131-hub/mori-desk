#requires -Version 5.1
[CmdletBinding()]
param([Parameter(Mandatory)][string]$BuildDirectory)
$ErrorActionPreference='Stop'
$project=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$base=(Resolve-Path -LiteralPath $BuildDirectory).Path
$commands=Get-Content -LiteralPath (Join-Path $base 'compile.rsp') -Encoding UTF8
$tests=Get-ChildItem -LiteralPath "$project\modules\capture\tests" -Filter '*.cs' | ForEach-Object {'"'+$_.FullName+'"'}
# .NET Framework fixtures generate their own nested GUID folders.
$run=Join-Path (Split-Path $base -Parent) ('checks-'+[IO.Path]::GetRandomFileName())
$background=Join-Path $run 'background'
$sandbox=Join-Path $run 'sandbox'
New-Item -ItemType Directory -Path $run,$background,$sandbox | Out-Null
New-Item -ItemType File -Path "$sandbox\.capture-background-sandbox" | Out-Null
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
function Build-CaptureCheck([string[]]$Options,[string]$Name){
    $file=Join-Path $run ($Name+'.rsp')
    [IO.File]::WriteAllLines($file,$Options,[Text.UTF8Encoding]::new($false))
    & "$framework\csc.exe" ('@'+$file)
    if($LASTEXITCODE -ne 0){throw "Compilation failed for $Name"}
}
$oldData=$env:MORI_DESK_DATA
$oldTemp=$env:TEMP
$oldTmp=$env:TMP
try{
    $env:MORI_DESK_DATA=Join-Path $sandbox 'data'
    $env:TEMP=$env:TMP=Join-Path $sandbox 'tmp'
    New-Item -ItemType Directory -Path $env:MORI_DESK_DATA,$env:TEMP | Out-Null
    Get-ChildItem -LiteralPath $base -Filter '*.dll' | Copy-Item -Destination $background
    Get-ChildItem -LiteralPath $base -Filter '*.dll' | Copy-Item -Destination $run
    foreach($name in @('tessdata','x64','symspell')){
        Copy-Item -LiteralPath (Join-Path $base $name) -Destination $run -Recurse
    }
    Copy-Item -LiteralPath "$base\Mori.exe" -Destination $run
    Copy-Item -LiteralPath "$base\Mori.exe.config" -Destination "$run\QingJie.Tests.exe.config"
    Copy-Item -LiteralPath "$base\Mori.exe.config" -Destination "$background\Mori.exe.config"
    $bg=@('/target:exe','/main:CaptureBackgroundTests','/define:CAPTURE_BACKGROUND_TESTS,CAPTURE_BACKGROUND_FULL',('"/out:'+$background+'\Mori.exe"'))+
        @($commands | Where-Object {$_ -notmatch '"/(out|main|target):'})+$tests
    Build-CaptureCheck $bg 'background'
    $focused=@('/nologo','/target:exe','/main:Tests','/platform:x64','/codepage:65001',('"/out:'+$run+'\QingJie.Tests.exe"'),('"/r:'+$run+'\Mori.exe"'))+
        @($commands | Where-Object {$_ -like '"/r:*'})+$tests
    Build-CaptureCheck $focused 'focused'
    & "$background\Mori.exe" $sandbox *> "$run\background.txt"
    $result=$LASTEXITCODE
    Get-Content -LiteralPath "$sandbox\background-summary.txt" -Encoding UTF8 -TotalCount 2
    if($result -ne 0){throw "Background tests failed. See $run\background.txt"}
    foreach($case in @('--screenshot-translation-only','--snap-only')){
        $log=Join-Path $run ($case.TrimStart('-')+'.txt')
        & "$run\QingJie.Tests.exe" $case *> $log
        if($LASTEXITCODE -ne 0){throw "Focused tests failed. See $log"}
        Get-Content -LiteralPath $log -Tail 1
    }
}finally{
    $env:MORI_DESK_DATA=$oldData
    $env:TEMP=$oldTemp
    $env:TMP=$oldTmp
    Write-Output "Test artifacts: $run"
}
