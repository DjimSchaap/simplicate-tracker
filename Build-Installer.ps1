param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist'),
    [string]$CompilerPath
)

$ErrorActionPreference = 'Stop'

if (-not $CompilerPath) {
    $compilerCommand = Get-Command makensis.exe -CommandType Application -ErrorAction SilentlyContinue
    if ($compilerCommand) {
        $CompilerPath = $compilerCommand.Source
    } else {
        foreach ($programFiles in @(${env:ProgramFiles(x86)}, $env:ProgramFiles) | Where-Object { $_ }) {
            $candidate = Join-Path $programFiles 'NSIS\makensis.exe'
            if (Test-Path -LiteralPath $candidate -PathType Leaf) {
                $CompilerPath = $candidate
                break
            }
        }
    }
}

if (-not $CompilerPath -or -not (Test-Path -LiteralPath $CompilerPath -PathType Leaf)) {
    throw 'Install NSIS 3 with its command-line compiler or pass the path to makensis.exe with -CompilerPath.'
}

$compiler = (Get-Item -LiteralPath $CompilerPath).FullName
$outputPath = (New-Item -ItemType Directory -Force -Path $OutputDirectory).FullName
$staging = Join-Path ([System.IO.Path]::GetTempPath()) ('simplicate-tracker-build-' + [guid]::NewGuid().ToString('N'))
[void][System.IO.Directory]::CreateDirectory($staging)
$appBinary = Join-Path $staging 'SimplicateTimeTracker.exe'
$x86Binary = Join-Path $staging 'SimplicateTimeTracker-x86.exe'

try {
    & (Join-Path $PSScriptRoot 'Build.ps1') -Runtime win-x64 -Destination $appBinary
    & (Join-Path $PSScriptRoot 'Build.ps1') -Runtime win-x86 -Destination $x86Binary
    $version = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($appBinary)
    $appVersion = "$($version.FileMajorPart).$($version.FileMinorPart).$($version.FileBuildPart)"

    $installerFile = Join-Path $outputPath "SimplicateTimeTracker-Setup-$appVersion.exe"
    $installerScript = Join-Path $PSScriptRoot 'installer\SimplicateTimeTracker.nsi'
    & $compiler /WX "/DTRACKER_BINARY=$appBinary" "/DTRACKER_X86_BINARY=$x86Binary" `
        "/DTRACKER_VERSION=$appVersion" "/DTRACKER_INSTALLER=$installerFile" $installerScript
    if ($LASTEXITCODE -ne 0) {
        throw "Installer compilation failed with exit code $LASTEXITCODE."
    }

    if (-not (Test-Path -LiteralPath $installerFile -PathType Leaf)) {
        throw 'The compiler did not produce the expected installer.'
    }
    if ((Get-Item -LiteralPath $installerFile).Length -gt 128MB) {
        throw 'The installer exceeds the 128 MiB download limit of the existing Windows updater.'
    }

    Write-Output $installerFile
} finally {
    [System.IO.File]::Delete($appBinary)
    [System.IO.File]::Delete($x86Binary)
    [System.IO.Directory]::Delete($staging)
}
