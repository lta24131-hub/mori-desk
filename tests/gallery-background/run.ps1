#requires -Version 5.1
param(
 [Parameter(Mandatory=$true)][string]$BuildDirectory,
 [ValidateSet('Regression','Gallery','CanvasMemory')][string]$Mode='Regression',
 [string]$OutputDirectory
)
$ErrorActionPreference='Stop'
$dir=(Resolve-Path -LiteralPath $BuildDirectory).Path
if(!(Test-Path -LiteralPath "$dir\Mori.exe" -PathType Leaf)){throw 'A separate Nook build is required.'}
if(!$OutputDirectory){$OutputDirectory=Join-Path ([IO.Path]::GetTempPath()) ('gallery-'+[guid]::NewGuid().ToString('N').Substring(0,10))}
$root=[IO.Path]::GetFullPath($OutputDirectory)
if(Test-Path -LiteralPath $root){throw 'OutputDirectory must be a new, short path.'}
New-Item -ItemType Directory -Path $root | Out-Null
New-Item -ItemType Directory -Path "$root\tmp" | Out-Null
Get-ChildItem -LiteralPath $dir -Filter '*.dll' -File | Copy-Item -Destination $root
Copy-Item -LiteralPath "$dir\Mori.exe" -Destination $root
Copy-Item -LiteralPath "$dir\Mori.exe.config" -Destination "$root\QingJie.Tests.exe.config"
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$refs=@('System.dll','System.Core.dll','System.Drawing.dll','System.Windows.Forms.dll','System.Web.Extensions.dll','System.Xaml.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll','WPF\WindowsBase.dll') | ForEach-Object {'/r:'+(Join-Path $framework $_)}
$refs+='/r:'+(Join-Path $root 'Mori.exe')
$runner=Join-Path $root 'QingJie.Tests.exe'
& (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 /optimize+ ('/out:'+$runner) @refs (Join-Path $PSScriptRoot ($Mode+'.cs'))
if($LASTEXITCODE -ne 0){throw 'Gallery test compilation failed.'}
Write-Output ("$Mode "+[Reflection.AssemblyName]::GetAssemblyName("$root\Mori.exe").Version+" in "+$root)
$oldData=$env:MORI_DESK_DATA
$oldTemp=$env:TEMP
$oldTmp=$env:TMP
try{
 $env:MORI_DESK_DATA=Join-Path $root 'data'
 $env:TEMP=$env:TMP=Join-Path $root 'tmp'
 $process=Start-Process -FilePath $runner -ArgumentList 'fixture' -WorkingDirectory $root -WindowStyle Hidden -PassThru -RedirectStandardOutput "$root\results.txt" -RedirectStandardError "$root\errors.txt"
 $null=$process.Handle
 if(!$process.WaitForExit(150000)){$process.Kill();throw "Gallery check timed out in $root"}
 $process.Refresh()
 Get-Content -LiteralPath "$root\results.txt" -Encoding UTF8
 Get-Content -LiteralPath "$root\errors.txt" -Encoding UTF8
 if($process.ExitCode -ne 0){throw "Gallery check failed in $root"}
}finally{
 $env:MORI_DESK_DATA=$oldData
 $env:TEMP=$oldTemp
 $env:TMP=$oldTmp
}
