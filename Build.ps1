param(
    [string]$Destination = (Join-Path $PSScriptRoot 'SimplicateTimeTracker.exe'),
    [ValidateSet('win-x64', 'win-x86')]
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'SimplicateTimeTracker.csproj'
$publishPath = Join-Path $PSScriptRoot "bin/publish/$Runtime"

dotnet publish $project -c Release -r $Runtime --self-contained true -o $publishPath `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None
if ($LASTEXITCODE -ne 0) {
    throw "Publishing $Runtime failed with exit code $LASTEXITCODE."
}
Copy-Item -LiteralPath (Join-Path $publishPath 'SimplicateTimeTracker.exe') -Destination $Destination -Force
