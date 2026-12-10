param([string]$Destination = (Join-Path $PSScriptRoot 'SimplicateTimeTracker.exe'))

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'Install .NET Framework 4.8 or newer to build the app.'
}

$references = @(
    'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Net.Http.dll',
    'System.Web.Extensions.dll', 'System.Security.dll', 'System.Runtime.Serialization.dll'
)
$arguments = @('/nologo', '/target:winexe', '/platform:anycpu', '/langversion:5', '/optimize+', '/warnaserror+',
    "/out:$Destination", ("/win32icon:" + (Join-Path $PSScriptRoot 'Tracker.ico')))
$arguments += $references | ForEach-Object { "/reference:$_" }
$arguments += Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | ForEach-Object { $_.FullName }

& $compiler @arguments
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE."
}
