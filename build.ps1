param([switch]$Test, [switch]$Package)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "C# compiler not found: $csc" }
$dist = Join-Path $PSScriptRoot 'dist'
$null = New-Item -ItemType Directory -Force -Path $dist
$references = 'System.Windows.Forms.dll', 'System.Drawing.dll', 'System.Web.Extensions.dll' | ForEach-Object { '/r:' + (Join-Path $framework $_) }
$app = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' -File | ForEach-Object FullName)
$common = @('/nologo', '/platform:x64', '/optimize+', '/codepage:65001', '/warn:4') + @($references)
$obj = Join-Path $PSScriptRoot 'obj'
$null = New-Item -ItemType Directory -Force -Path $obj
$ico = Join-Path $dist 'DesktopGameRemap.ico'
$iconBuilder = Join-Path $obj 'BuildIcon.exe'
& $csc @common /target:exe "/out:$iconBuilder" (Join-Path $PSScriptRoot 'tools\BuildIcon.cs')
if ($LASTEXITCODE -ne 0) { throw "Icon builder compilation failed: $LASTEXITCODE" }
& $iconBuilder $ico
if ($LASTEXITCODE -ne 0) { throw "Icon creation failed: $LASTEXITCODE" }
$iconResource = "/resource:$ico,DesktopGameRemap.Icon"
$exe = Join-Path $dist 'DesktopGameRemap.exe'
& $csc @common /target:winexe /main:DesktopGameRemap.Program "/win32icon:$ico" $iconResource "/out:$exe" @app
if ($LASTEXITCODE -ne 0) { throw "App compilation failed: $LASTEXITCODE" }
if ($Test) {
    $sources = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'tests') -Filter '*.cs' -File | ForEach-Object FullName)
    $testExe = Join-Path $obj 'DesktopGameRemap.Tests.exe'
    & $csc @common /target:exe /main:DesktopGameRemap.TestRunner $iconResource "/out:$testExe" @app @sources
    if ($LASTEXITCODE -ne 0) { throw "Test compilation failed: $LASTEXITCODE" }
    & $testExe
    if ($LASTEXITCODE -ne 0) { throw "Tests failed: $LASTEXITCODE" }
}
if ($Package) {
    $paths = @('src', 'tests', 'tools', 'build.ps1', 'install.ps1', 'README.md') | ForEach-Object { Join-Path $PSScriptRoot $_ }
    Compress-Archive -LiteralPath $paths -DestinationPath (Join-Path $dist 'DesktopGameRemap-source.zip') -Force
}
$exe
