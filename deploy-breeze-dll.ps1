param(
    [string]$WealthLabDirectory = 'C:\Program Files\Quantacula, LLC\WealthLab 8',
    [string]$LayoutDirectory = (Join-Path $env:APPDATA 'WealthLab8')
)

# Compatibility entry point.  Keep all building, backup and hash validation in
# one implementation; this wrapper can no longer install an arbitrary/stale DLL.
& (Join-Path $PSScriptRoot 'deploy-to-wealthlab.ps1') `
    -WealthLabDirectory $WealthLabDirectory `
    -LayoutDirectory $LayoutDirectory `
    -BreezeOnly
exit $LASTEXITCODE
