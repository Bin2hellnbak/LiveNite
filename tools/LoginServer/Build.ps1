# Packs Source into Out\BackendServer.exe, LiveNite's login server. Takes a few seconds and downloads nothing.
# -Install also puts it in the release files and records its checksum. -Check runs the tests against the new build.
param([switch]$Install,[switch]$Check)
$ErrorActionPreference='Stop'
$source=Join-Path $PSScriptRoot 'Source'
$out=Join-Path $PSScriptRoot 'Out'
$defaults=Join-Path $PSScriptRoot '..\ReleaseTools\seed\Defaults'
$seed=Join-Path $defaults 'Runtime\LoginServer'
$utf8=New-Object Text.UTF8Encoding $false
$marker=[Text.Encoding]::ASCII.GetBytes('<nexe~~sentinel>')

# The program is: Node.js, loader, packed files, marker, loader size, packed size (nexe's layout).
# Node.js itself never changes, so it is taken from the current build.
$current=[IO.File]::ReadAllBytes((Join-Path $seed 'BackendServer.exe'))
$end=$current.Length-32
if([Text.Encoding]::ASCII.GetString($current,$end,16) -cne '<nexe~~sentinel>'){throw 'BackendServer.exe has an unexpected layout'}
$node=$end-[long][BitConverter]::ToDouble($current,$end+16)-[long][BitConverter]::ToDouble($current,$end+24)

function Write-Program([string]$path,[string]$loader,[byte[]]$files){
    $code=$utf8.GetBytes($loader)
    $stream=[IO.File]::Create($path)
    try{
        $stream.Write($current,0,$node)
        foreach($part in $code,$files,$marker,[BitConverter]::GetBytes([double]$code.Length),[BitConverter]::GetBytes([double]$files.Length)){
            $stream.Write($part,0,$part.Length)
        }
    }finally{$stream.Dispose()}
}

New-Item -ItemType Directory $out -Force|Out-Null
$packed=New-Object IO.MemoryStream
$index=New-Object Collections.Generic.List[string]
foreach($file in Get-ChildItem $source -Recurse -File|Sort-Object FullName){
    $name=$file.FullName.Substring($source.Length+1)
    # These stay beside the program: LiveNite writes config.ini for each session, and the hotfix files are listed from their folder.
    if($name -eq 'Config\config.ini' -or $name.StartsWith('CloudStorage\')){
        $copy=Join-Path $out $name
        New-Item -ItemType Directory (Split-Path $copy) -Force|Out-Null
        Copy-Item $file.FullName $copy -Force
        continue
    }
    $bytes=[IO.File]::ReadAllBytes($file.FullName)
    $index.Add("`"./$($name.Replace('\','\\'))`":[$($packed.Length),$($bytes.Length)]")
    $packed.Write($bytes,0,$bytes.Length)
}
$loader=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'loader.js')).Replace('__FILES__','{'+($index -join ',')+'}')
$program=Join-Path $out 'BackendServer.exe'
Write-Program $program $loader $packed.ToArray()
Write-Host ("Packed {0} files into {1} ({2:n1} MB)" -f $index.Count,$program,((Get-Item $program).Length/1MB))

if($Check){
    # The same Node.js, running an ordinary script.
    $runner=Join-Path $out 'node.exe'
    Write-Program $runner ';' ([byte[]]@(32))
    & $runner (Join-Path $PSScriptRoot 'Tests\run.cjs') $out
    if($LASTEXITCODE){throw 'A login server check failed'}
}

if($Install){
    foreach($name in 'BackendServer.exe','Config','CloudStorage'){Copy-Item (Join-Path $out $name) $seed -Recurse -Force}
    $file=Join-Path $defaults 'runtime.json'
    $settings=[IO.File]::ReadAllText($file)
    $hash=(Get-FileHash $program).Hash.ToLowerInvariant()
    $updated=[regex]::Replace($settings,'("LoginServer":\s*\{[^}]*"sha256":\s*")[0-9a-f]{64}',"`${1}$hash")
    if(!$updated.Contains($hash)){throw 'runtime.json was not updated'}
    [IO.File]::WriteAllText($file,$updated,$utf8)
    # LawinServer is GPL-3.0, so each release also carries the changed source.
    $notices=Join-Path $defaults '..\Notices\LawinServer'
    Copy-Item (Join-Path $PSScriptRoot 'LICENSE.txt') $notices -Force
    Compress-Archive -Path (Join-Path $source 'index.js'),(Join-Path $source 'structure') -DestinationPath (Join-Path $notices 'source.zip') -Force
    Write-Host 'Installed into the release files.'
}
