param(
    [string]$Source = (Join-Path $PSScriptRoot 'Breeze\bin\x64\Release\net8.0-windows\Breeze.dll'),
    [string]$WealthLabDirectory = 'C:\Program Files\Quantacula, LLC\WealthLab 8'
)

$ErrorActionPreference = 'Stop'

$currentIdentity = [Security.Principal.WindowsIdentity]::GetCurrent()
$currentPrincipal = [Security.Principal.WindowsPrincipal]::new($currentIdentity)
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $arguments = @(
        '-NoProfile',
        '-ExecutionPolicy', 'Bypass',
        '-File', ('"' + $PSCommandPath + '"'),
        '-Source', ('"' + $Source + '"'),
        '-WealthLabDirectory', ('"' + $WealthLabDirectory + '"')
    )
    $elevated = Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -Wait -PassThru -ArgumentList $arguments
    exit $elevated.ExitCode
}

$sourcePath = [System.IO.Path]::GetFullPath($Source)
$installDirectory = [System.IO.Path]::GetFullPath($WealthLabDirectory).TrimEnd('\')
$destinationPath = Join-Path $installDirectory 'Breeze.dll'
$resultPath = Join-Path $PSScriptRoot 'deployment-breeze-dll-result.txt'

if (-not (Test-Path -LiteralPath $sourcePath -PathType Leaf)) {
    throw "Build file missing: $sourcePath"
}
if ([System.IO.Path]::GetFileName($destinationPath) -ne 'Breeze.dll' -or
    [System.IO.Path]::GetDirectoryName($destinationPath) -ne $installDirectory) {
    throw 'Resolved destination is outside the selected Wealth-Lab directory.'
}

$backupDirectory = Join-Path $installDirectory ('BreezeBackups\' + [Guid]::NewGuid().ToString('N'))
[System.IO.Directory]::CreateDirectory($backupDirectory) | Out-Null
$backupPath = Join-Path $backupDirectory 'Breeze.dll'

try {
    if (Test-Path -LiteralPath $destinationPath -PathType Leaf) {
        [System.IO.File]::Copy($destinationPath, $backupPath, $false)
        if ((Get-FileHash -Algorithm SHA256 -LiteralPath $destinationPath).Hash -ne
            (Get-FileHash -Algorithm SHA256 -LiteralPath $backupPath).Hash) {
            throw 'Installed DLL backup verification failed.'
        }
    }

    [System.IO.File]::Copy($sourcePath, $destinationPath, $true)
    Unblock-File -LiteralPath $destinationPath
    $sourceHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $sourcePath).Hash
    $destinationHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $destinationPath).Hash
    if ($sourceHash -ne $destinationHash) {
        throw 'Installed Breeze.dll does not match the build.'
    }

    $version = (Get-Item -LiteralPath $destinationPath).VersionInfo.FileVersion
    @(
        'File=Breeze.dll'
        "Version=$version"
        "SourceHash=$sourceHash"
        "DestinationHash=$destinationHash"
        'Match=True'
        "BackupPath=$backupPath"
        'RestartRequired=True'
    ) | Set-Content -LiteralPath $resultPath -Encoding UTF8
}
catch {
    if (Test-Path -LiteralPath $backupPath -PathType Leaf) {
        try { [System.IO.File]::Copy($backupPath, $destinationPath, $true) }
        catch { Write-Warning "Could not restore Breeze.dll: $($_.Exception.Message)" }
    }
    @(
        "Deployment failed: $($_.Exception.Message)"
        "BackupPath=$backupPath"
    ) | Set-Content -LiteralPath $resultPath -Encoding UTF8
    exit 1
}
