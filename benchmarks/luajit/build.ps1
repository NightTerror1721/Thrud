# Builds LuaJIT for the benchmarks: lua51.dll, from the official sources, at a fixed commit so that every machine
# measures the same LuaJIT. Needs git and the Visual Studio C++ tools (any edition, Build Tools included).
# The library ends up in benchmarks/luajit/bin, which git ignores; Thrud.Benchmarks copies it next to the program.
param(
    [string]$Commit = "b82d612fe6d4d9901e63cb9fb9d7ddd201b03180"
)

$ErrorActionPreference = "Stop"

# Windows PowerShell turns what a program writes to stderr (git's progress) into errors: run programs with
# "Continue" and check their exit code instead.
function Invoke-Tool([scriptblock]$command) {
    $ErrorActionPreference = "Continue"
    & $command 2>&1 | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0) {
        throw "Failed: $command"
    }
}
$here = $PSScriptRoot
$source = Join-Path $here "src"
$bin = Join-Path $here "bin"

if (-not (Test-Path (Join-Path $source ".git"))) {
    Invoke-Tool { git clone --quiet https://github.com/LuaJIT/LuaJIT.git $source }
}

Invoke-Tool { git -C $source fetch --quiet origin }
Invoke-Tool { git -C $source checkout --quiet $Commit }
Invoke-Tool { git -C $source clean -fdxq }

$installer = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer"
$vswhere = Join-Path $installer "vswhere.exe"
# vcvars64.bat looks for vswhere on the PATH, where outside a developer prompt it usually is not.
$env:PATH = "$installer;$env:PATH"
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) {
    throw "The Visual Studio C++ tools were not found."
}

$vcvars = Join-Path $vs "VC\Auxiliary\Build\vcvars64.bat"
Invoke-Tool { cmd /c "call `"$vcvars`" >nul && cd /d `"$source\src`" && msvcbuild.bat" }

New-Item -ItemType Directory -Force $bin | Out-Null
Copy-Item (Join-Path $source "src\lua51.dll") $bin
Copy-Item (Join-Path $source "src\luajit.exe") $bin
Write-Host "LuaJIT $Commit built in $bin."
