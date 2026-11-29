param([switch]$Test, [switch]$UiTest, [switch]$Package, [string]$ScreenshotDirectory)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "C# compiler not found: $csc" }
$dist = Join-Path $PSScriptRoot 'dist'
$null = New-Item -ItemType Directory -Force -Path $dist
$references = 'System.Windows.Forms.dll', 'System.Drawing.dll', 'System.Web.Extensions.dll' | ForEach-Object { '/r:' + (Join-Path $framework $_) }
$references += 'UIAutomationClient.dll', 'UIAutomationTypes.dll', 'WindowsBase.dll' | ForEach-Object { '/r:' + (Join-Path (Join-Path $framework 'WPF') $_) }
$files = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'release-files.txt'))
$app = @($files | Where-Object { $_ -like 'src/*.cs' } | ForEach-Object { Join-Path $PSScriptRoot $_ })
$common = @('/nologo', '/platform:x64', '/optimize+', '/codepage:65001', '/warn:4') + @($references)
foreach ($file in $files | Where-Object { $_ -like 'src/lang/*.json' }) {
    $code = [IO.Path]::GetFileNameWithoutExtension($file)
    $common += '/resource:' + (Join-Path $PSScriptRoot $file) + ',DesktopShortcutRemap.lang.' + $code
}
$obj = Join-Path $PSScriptRoot 'obj'
$null = New-Item -ItemType Directory -Force -Path $obj
$ico = Join-Path $PSScriptRoot 'DesktopShortcutRemap.ico'
$iconResource = "/resource:$ico,DesktopShortcutRemap.Icon"
$license = Join-Path $PSScriptRoot 'LICENSE'
$licenseResource = "/resource:$license,DesktopShortcutRemap.License"
$exe = Join-Path $dist 'DesktopShortcutRemap.exe'
& $csc @common /target:winexe /main:DesktopShortcutRemap.Program "/win32icon:$ico" $iconResource $licenseResource "/out:$exe" @app
if ($LASTEXITCODE -ne 0) { throw "App compilation failed: $LASTEXITCODE" }
if ($Test -or $UiTest) {
    $sources = @($files | Where-Object { $_ -like 'tests/*.cs' } | ForEach-Object { Join-Path $PSScriptRoot $_ })
    $testExe = Join-Path $obj 'DesktopShortcutRemap.Tests.exe'
    & $csc @common /target:exe /main:DesktopShortcutRemap.TestRunner $iconResource "/out:$testExe" @app @sources
    if ($LASTEXITCODE -ne 0) { throw "Test compilation failed: $LASTEXITCODE" }
    $testArgs = @()
    if ($UiTest) { $testArgs += '--ui' }
    if ($UiTest -and $ScreenshotDirectory) { $testArgs += @('--screenshots', $ScreenshotDirectory) }
    & $testExe @testArgs
    if ($LASTEXITCODE -ne 0) { throw "Tests failed: $LASTEXITCODE" }
}
if ($Package) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $output = Join-Path $dist 'DesktopShortcutRemap-source.zip'
    $staged = Join-Path $dist ([IO.Path]::GetRandomFileName())
    try {
        $zip = [IO.Compression.ZipFile]::Open($staged, 'Create')
        try {
            foreach ($file in $files) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $PSScriptRoot $file), $file)
            }
        } finally { $zip.Dispose() }
        if ([IO.File]::Exists($output)) { [IO.File]::Replace($staged, $output, $null) }
        else { [IO.File]::Move($staged, $output) }
    } finally { if ([IO.File]::Exists($staged)) { [IO.File]::Delete($staged) } }
}
$exe
