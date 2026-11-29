param([switch]$Uninstall, [switch]$Launch, [string]$InstallDir)
$ErrorActionPreference = 'Stop'
$homeDir = if ($InstallDir) { [IO.Path]::GetFullPath($InstallDir) } else {
    Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'DesktopShortcutRemap'
}
$destination = Join-Path $homeDir 'DesktopShortcutRemap.exe'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$name = 'DesktopShortcutRemap'
$command = '"' + $destination + '"'
$registration = $null
if (Test-Path -LiteralPath $runKey) { $registration = (Get-Item -LiteralPath $runKey).GetValue($name) }
if ($registration -and $registration -ne $command) { throw "The startup name is already in use by another path: $registration" }
if (Get-Process -Name @($name, 'DesktopGameRemap') -ErrorAction SilentlyContinue) { throw 'Exit DesktopShortcutRemap from the notification area before installing or uninstalling.' }
if ($Uninstall) {
    if ($registration) { Remove-ItemProperty -LiteralPath $runKey -Name $name -Confirm:$false }
    if (Test-Path -LiteralPath $destination) { Remove-Item -LiteralPath $destination -Confirm:$false }
    'Removed the executable and its startup entry. User settings were kept.'
    return
}
$source = Join-Path $PSScriptRoot 'dist\DesktopShortcutRemap.exe'
if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw 'Build the executable first with build.ps1.' }
if ((Test-Path -LiteralPath $destination) -and -not $registration -and
    (Get-FileHash -LiteralPath $destination).Hash -ne (Get-FileHash -LiteralPath $source).Hash) {
    throw "An executable already exists at $destination without a matching startup registration. Move it before installing."
}
$null = New-Item -ItemType Directory -Path $homeDir -Force
Copy-Item -LiteralPath $source -Destination $destination -Force
$register = Start-Process -FilePath $destination -ArgumentList '--register-login' -PassThru -Wait
if ($register.ExitCode -ne 0) { throw 'The Windows sign-in entry could not be registered.' }
if ((Get-Item -LiteralPath $runKey).GetValue($name) -ne $command) { throw 'The Windows sign-in entry could not be verified.' }
if ($Launch) { Start-Process -FilePath $destination }
"Installed: $destination"
"Sign-in command: $command"
