# Compatibility wrapper. Official packaging now builds a setup exe via make-setup.ps1.
& (Join-Path $PSScriptRoot 'make-setup.ps1') @args
exit $LASTEXITCODE
