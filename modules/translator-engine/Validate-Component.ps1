function Resolve-TranslatorDirectory([string]$Root){
 $directory=[IO.DirectoryInfo]::new($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Root))
 for($parent=$directory;$parent;$parent=$parent.Parent){
  if($parent.Exists -and ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Linked translator component directory refused.'}
 }
 return $directory
}

# Enumerate from disk before consuming paths supplied by component.json. Reject
# links before descending and hidden entries that Compress-Archive would omit.
function Get-TranslatorInventory([string]$Root){
 $directory=Resolve-TranslatorDirectory $Root
 if(!$directory.Exists){throw 'Missing translator engine. Build with -TranslatorEngineDirectory first.'}
 $files=[Collections.Generic.Dictionary[string,IO.FileInfo]]::new([StringComparer]::OrdinalIgnoreCase)
 $pending=[Collections.Generic.Stack[IO.DirectoryInfo]]::new()
 $pending.Push($directory)
 $prefix=$directory.FullName.TrimEnd('\').Length+1
 while($pending.Count){
  foreach($item in $pending.Pop().EnumerateFileSystemInfos()){
   if($item.Attributes -band ([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::Hidden)){throw ('Linked or hidden translator component entry: '+$item.FullName)}
   if($item -is [IO.DirectoryInfo]){$pending.Push($item);continue}
   $path=$item.FullName.Substring($prefix).Replace('\','/')
   if($path -eq 'component.json'){continue}
   $files.Add($path,$item)
  }
 }
 foreach($required in @('worker.py','runtime/python.exe','runtime/python313.dll',
     'models/m2m/model.bin','models/m2m/config.json','models/m2m/shared_vocabulary.json','models/m2m/sentencepiece.bpe.model')){
  if(!$files.ContainsKey($required) -or !$files[$required].Length){throw ('Missing or empty translator file: '+$required)}
 }
 return $files
}

function New-TranslatorManifest([string]$Root){
 $Root=(Resolve-TranslatorDirectory $Root).FullName
 $files=Get-TranslatorInventory $Root
 [string[]]$paths=@($files.Keys)
 [Array]::Sort($paths,[StringComparer]::Ordinal)
 $entries=foreach($path in $paths){
  $file=$files[$path]
  [ordered]@{Path=$path;Bytes=$file.Length;Sha256=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256 -ErrorAction Stop).Hash.ToLowerInvariant()}
 }
 $json=ConvertTo-Json -InputObject ([ordered]@{Schema=1;Files=$entries}) -Depth 4 -Compress
 [IO.File]::WriteAllText((Join-Path $Root 'component.json'),$json,[Text.UTF8Encoding]::new($false))
}

function Assert-TranslatorComponent([string]$Root,[switch]$PassThru){
 $files=Get-TranslatorInventory $Root
 $manifest=Get-Content -LiteralPath (Join-Path $Root 'component.json') -Raw -Encoding UTF8 -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
 if(($manifest.Schema -isnot [int] -and $manifest.Schema -isnot [long]) -or $manifest.Schema -ne 1 -or $manifest.Files -isnot [array] -or $manifest.Files.Count -ne $files.Count){
  throw 'Unexpected translator schema or incomplete file inventory.'
 }
 foreach($entry in $manifest.Files){
  $path=$entry.Path
  if($path -isnot [string] -or !$files.ContainsKey($path)){throw ('Unknown or duplicate translator file: '+$path)}
  $file=$files[$path]
  if(($entry.Bytes -isnot [int] -and $entry.Bytes -isnot [long]) -or $entry.Bytes -ne $file.Length -or
     $entry.Sha256 -isnot [string] -or $entry.Sha256 -notmatch '^[a-f0-9]{64}$' -or
     (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256 -ErrorAction Stop).Hash -ne $entry.Sha256){
   throw ('Translator component integrity mismatch: '+$path)
  }
  [void]$files.Remove($path)
 }
 if($PassThru){return $manifest}
}

function Copy-TranslatorComponent([string]$Source,[string]$Destination){
 $Source=(Resolve-TranslatorDirectory $Source).FullName
 $target=Resolve-TranslatorDirectory $Destination
 if(Test-Path -LiteralPath $Destination){throw 'Use a fresh translator payload directory.'}
 $manifest=Assert-TranslatorComponent $Source -PassThru
 $target.Create()
 foreach($path in @('component.json')+@($manifest.Files.Path)){
  $file=Join-Path $target.FullName $path
  [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
  [IO.File]::Copy((Join-Path $Source $path),$file)
 }
 Assert-TranslatorComponent $target.FullName
}

function Assert-TranslatorManifestResource([string]$Root,[string]$Executable){
 $manifest=Join-Path (Resolve-TranslatorDirectory $Root).FullName 'component.json'
 if(!(Test-Path -LiteralPath $manifest -PathType Leaf)){throw 'Missing translator manifest. Build with -TranslatorEngineDirectory first.'}
 # Load bytes without running the application or locking the staged executable.
 $assembly=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Get-Item -LiteralPath $Executable -ErrorAction Stop).FullName))
 $resource=$assembly.GetManifestResourceStream('QingJie.VerifiedTranslatorManifest.json')
 if(!$resource){throw 'Mori.exe has no embedded translator manifest. Rebuild with -TranslatorEngineDirectory.'}
 try{
  if((Get-FileHash -InputStream $resource -Algorithm SHA256 -ErrorAction Stop).Hash -ne (Get-FileHash -LiteralPath $manifest -Algorithm SHA256 -ErrorAction Stop).Hash){
   throw 'Translator manifest does not match the resource embedded in Mori.exe.'
  }
 }finally{$resource.Dispose()}
}
