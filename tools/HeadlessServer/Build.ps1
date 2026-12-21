# Builds LiveNite.Server.dll and LiveNite.Client.dll from Source and the LiveNite headers beside this file.
#   Build.ps1            builds both into Out
#   Build.ps1 -Check     also runs LockerCheck.cpp, which tests teams and lockers without a game
#   Build.ps1 -Install   also puts them in the release files and updates their hashes
# The compiler is in Toolchain. It is not in Git: it is MSVC 14.44 and the Windows SDK 10.0.26100 from Microsoft.
param([switch] $Install, [switch] $Check)
$ErrorActionPreference = 'Stop'
$tools = "$PSScriptRoot\Toolchain"
$out = "$PSScriptRoot\Out"
if (!(Test-Path "$tools\bin\cl.exe")) { throw "The compiler is missing from $tools." }
$before = $env:PATH, $env:INCLUDE, $env:LIB
$env:PATH = "$tools\bin;$env:PATH"
$env:INCLUDE = ('msvc', 'ucrt', 'um', 'shared', 'winrt' | ForEach-Object { "$tools\include\$_" }) -join ';'
$env:LIB = ('msvc', 'ucrt', 'um' | ForEach-Object { "$tools\lib\$_" }) -join ';'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory "$out\client" | Out-Null
Push-Location "$PSScriptRoot\Source\Project Reboot 3.0"
try {
    $options = '/nologo', '/std:c++latest', '/EHsc', '/MT', '/O2', '/Gy', '/bigobj', '/utf-8', '/DNDEBUG', '/DPROJECTREBOOT30_EXPORTS',
        '/D_WINDOWS', '/D_USRDLL', '/DUNICODE', '/D_UNICODE', '/I.', '/I../vendor', "/I$PSScriptRoot"
    $libraries = ('fmt/fmt', 'spdlog/spdlog', 'MinHook/minhook.x64' | ForEach-Object { "../vendor/$_.lib" }) +
        ('oleaut32', 'onecore', 'kernel32', 'user32', 'gdi32', 'winspool', 'comdlg32', 'advapi32', 'shell32', 'ole32', 'uuid', 'odbc32', 'odbccp32' | ForEach-Object { "$_.lib" })
    $units = ([xml](Get-Content -Raw 'Project Reboot 3.0.vcxproj')).Project.ItemGroup.ClCompile.Include | Where-Object { $_ -like '*.cpp' }
    function Show-Errors { $input | Where-Object { $_ -match 'error' } | Select-Object -First 20 | Out-Host }
    & cl.exe /MP $options /c "/Fo$out/" $units | Show-Errors
    if ($LASTEXITCODE) { throw 'Server compilation failed' }
    $objects = $units | ForEach-Object { "$out\" + [IO.Path]::GetFileNameWithoutExtension($_) + '.obj' }
    & link.exe /nologo /DLL /OPT:REF /OPT:ICF "/OUT:$out\LiveNite.Server.dll" $objects $libraries | Show-Errors
    if ($LASTEXITCODE) { throw 'Server linking failed' }
    # The same source with LIVENITE_CLIENT is the part that runs in the player's own game.
    & cl.exe $options /DLIVENITE_CLIENT /c "/Fo$out/client/" dllmain.cpp | Show-Errors
    if ($LASTEXITCODE) { throw 'Client compilation failed' }
    $shared = $objects | Where-Object { (Split-Path $_ -Leaf) -ne 'dllmain.obj' }
    & link.exe /nologo /DLL /OPT:REF /OPT:ICF "/OUT:$out\LiveNite.Client.dll" "$out\client\dllmain.obj" $shared $libraries | Show-Errors
    if ($LASTEXITCODE) { throw 'Client linking failed' }
    if ($Check) {
        & cl.exe /nologo /std:c++latest /EHsc /MT "/I$PSScriptRoot" "$PSScriptRoot\LockerCheck.cpp" "/Fo$out/client/" "/Fe$out\LockerCheck.exe" | Show-Errors
        if ($LASTEXITCODE) { throw 'The check did not compile' }
        & "$out\LockerCheck.exe"
        if ($LASTEXITCODE) { throw 'The team and locker check failed' }
        'PASS teams and lockers'
    }
}
finally {
    Pop-Location
    $env:PATH, $env:INCLUDE, $env:LIB = $before
}
foreach ($name in 'LiveNite.Server.dll', 'LiveNite.Client.dll') {
    $hash = (Get-FileHash "$out\$name").Hash
    "$name $hash"
    if (!$Install) { continue }
    $seed = "$PSScriptRoot\..\ReleaseTools\seed\Defaults"
    $old = (Get-FileHash "$seed\Runtime\$name").Hash
    $list = [IO.File]::ReadAllText("$seed\runtime.json")
    $found = [regex]::Matches($list, $old, 'IgnoreCase')
    if ($found.Count -ne 1) { throw "runtime.json lists $name $($found.Count) times." }
    if ($found[0].Value -ceq $old.ToLower()) { $hash = $hash.ToLower() }
    Copy-Item "$out\$name" "$seed\Runtime\$name"
    [IO.File]::WriteAllText("$seed\runtime.json", $list.Replace($found[0].Value, $hash))
    "$name is in the release files"
}
