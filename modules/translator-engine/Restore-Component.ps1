# Restore the standalone Windows x64 CPU translator. No pip, global Python or
# legacy language pack is required. The cache stores original upstream bytes.
[CmdletBinding()]
param(
 [Parameter(Mandatory=$true)][string]$CacheDirectory,
 [Parameter(Mandatory=$true)][string]$OutputDirectory
)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Validate-Component.ps1')
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Assert-SourceFile($Entry,[string]$Path){
 $file=Get-Item -LiteralPath $Path -Force
 if($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    $file.Length -ne $Entry.Bytes -or (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Entry.Sha256){
  throw ('Translator source integrity mismatch. Replace the cache entry: '+$Entry.File)
 }
}
function Restore-SourceFile($Entry,[string]$Root){
 if($Entry.Url -notmatch '^https://' -or $Entry.File -notmatch '^(m2m/)?[A-Za-z0-9_.-]+$' -or $Entry.File -match '\.\.'){
  throw 'Invalid translator source.'
 }
 $path=Join-Path $Root $Entry.File
 $parent=Resolve-TranslatorDirectory ([IO.Path]::GetDirectoryName($path))
 $parent.Create()
 if(Test-Path -LiteralPath $path){Assert-SourceFile $Entry $path;return}
 $temporary=$path+'.'+[guid]::NewGuid().ToString('N')+'.part'
 try{
  Write-Host ('Downloading '+$Entry.File)
  & curl.exe --fail --silent --show-error --location --proto '=https' --proto-redir '=https' --retry 2 --connect-timeout 20 --max-time 1800 --output $temporary $Entry.Url
  if($LASTEXITCODE -ne 0){throw ('Could not download '+$Entry.File)}
  Assert-SourceFile $Entry $temporary
  [IO.File]::Move($temporary,$path)
 }finally{if([IO.File]::Exists($temporary)){[IO.File]::Delete($temporary)}}
}

function Expand-TranslatorRuntime([string]$File,[string]$Root){
 $python=[IO.Path]::GetFileName($File) -eq 'python.zip'
 $prefix=if($python){'runtime/'}else{'runtime/packages/'}
 $archive=[IO.Compression.ZipFile]::OpenRead($File)
 try{
  foreach($entry in $archive.Entries){
   if(!$entry.Name){continue}
   $name=$entry.FullName.Replace('\','/')
   if($name -match '(^/|:|(^|/)\.\.?(/|$))'){throw 'Invalid path in runtime archive.'}
   # Retain notices even when pruning development headers and test folders.
   if($name -match '^numpy-[^/]+\.dist-info/licenses/(.+)$'){
    $relative='licenses/numpy/'+$Matches[1].Replace('/','-')
   }elseif($name -match '(?i)(license|notice|copying)'){
    $relative=$prefix+$name
   }elseif($name -match '(^|/)(tests?|__pycache__|_?examples|include|benchmarks)/|\.(pyc|pyo|pyi|pxd|pyx|cc|h|hpp|lib|a)$|\.dist-info/RECORD$'){
    continue
   }elseif($name -match '^numpy/(conftest\.py|_core/[^/]+_tests\.[^/]+\.pyd)$'){
    continue
   }elseif($name -match '^ctranslate2/cudnn[^/]*\.dll$'){
    # CPU inference has no cuDNN dependency.
    continue
   }else{$relative=$prefix+$name}
   $target=Join-Path $Root $relative
   [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
   [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$target,$false)
  }
 }finally{$archive.Dispose()}
}

$cache=Resolve-TranslatorDirectory $CacheDirectory
$outputRoot=Resolve-TranslatorDirectory $OutputDirectory
if(Test-Path -LiteralPath $outputRoot.FullName){throw 'Choose a new translator output directory.'}
if(($cache.FullName+'\').StartsWith($outputRoot.FullName+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Keep the source cache outside the output.'}
$catalog=Join-Path $PSScriptRoot 'sources.json'
$sources=Get-Content -LiteralPath $catalog -Encoding UTF8 -Raw | ConvertFrom-Json
foreach($source in $sources){Restore-SourceFile $source $cache.FullName}

$root=$outputRoot.FullName
[void][IO.Directory]::CreateDirectory((Join-Path $root 'models/m2m'))
foreach($source in $sources){
 $path=Join-Path $cache.FullName $source.File
 if($source.File.StartsWith('m2m/')){
  [IO.File]::Copy($path,(Join-Path $root ('models/'+$source.File)))
 }else{Expand-TranslatorRuntime $path $root}
}
[IO.File]::WriteAllLines((Join-Path $root 'runtime/python313._pth'),[string[]]@('python313.zip','.','packages'),[Text.Encoding]::ASCII)
foreach($name in @('worker.py','sources.json','THIRD-PARTY-NOTICES.md')){
 [IO.File]::Copy((Join-Path $PSScriptRoot $name),(Join-Path $root $name))
}
foreach($file in Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'licenses') -File){
 [IO.File]::Copy($file.FullName,(Join-Path $root ('licenses/'+$file.Name)))
}
New-TranslatorManifest -Root $root
Assert-TranslatorComponent -Root $root
Write-Host ('Verified standalone translator: '+$root)
