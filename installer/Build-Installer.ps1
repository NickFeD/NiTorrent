param(
    [string]$Compiler,
    [string]$PublishDirectory = 'publish/win-x64',
    [string]$OutputDirectory = 'installer-output',
    [string]$ExpectedVersion
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent

function Get-RepositoryPath([string]$Path) {
    if (-not [IO.Path]::IsPathRooted($Path)) { $Path = Join-Path $repoRoot $Path }
    [IO.Path]::GetFullPath($Path)
}

if ($Compiler) {
    $Compiler = (Resolve-Path -LiteralPath $Compiler).Path
} else {
    $Compiler = (Get-Command ISCC.exe -CommandType Application -ErrorAction SilentlyContinue).Source
    if (-not $Compiler) {
        $Compiler = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe'
    }
}
if (-not (Test-Path -LiteralPath $Compiler -PathType Leaf)) {
    throw 'Inno Setup compiler not found. Pass the path to ISCC.exe with -Compiler.'
}

$publishPath = Get-RepositoryPath $PublishDirectory
$outputPath = Get-RepositoryPath $OutputDirectory
if ((Test-Path -LiteralPath $publishPath) -and (Get-ChildItem -LiteralPath $publishPath -Force | Select-Object -First 1)) {
    throw "Choose a clean publish directory. It already contains files: $publishPath"
}
if (-not (Test-Path -LiteralPath (Join-Path $repoRoot 'artifacts/native/win-x64/nitorrent_libtorrent.dll') -PathType Leaf)) {
    throw 'Build the x64 libtorrent bridge first with native/libtorrent/build.ps1.'
}

$project = Join-Path $repoRoot 'src/NiTorrent.App/NiTorrent.App.csproj'
Push-Location $repoRoot
try {
    # Keep XBF line info enabled: WinUI SDK 2.7 fails to load MainWindow without it.
    # WindowsAppSDKSelfContained is set in the application project only.
    dotnet publish $project -c Release -r win-x64 --self-contained true `
        -p:Platform=x64 -p:WindowsPackageType=None -p:PublishSingleFile=false `
        -p:PublishTrimmed=false -p:PublishAot=false -p:PublishReadyToRun=true `
        -p:DisableXbfLineInfo=false -o $publishPath
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
} finally {
    Pop-Location
}

$app = Get-Item -LiteralPath (Join-Path $publishPath 'NiTorrent.App.exe')
$version = $app.VersionInfo.ProductVersion
if ([string]::IsNullOrWhiteSpace($version)) { throw 'The published app has no product version.' }
if ($ExpectedVersion -and $ExpectedVersion -ne $version) {
    throw "Published app version $version differs from release version $ExpectedVersion."
}

New-Item -ItemType Directory -Path $outputPath -Force | Out-Null
$previousPublishDir = $env:PUBLISH_DIR
$previousInstallerDir = $env:INSTALLER_OUTPUT_DIR
$previousVersion = $env:APP_VERSION
try {
    $env:PUBLISH_DIR = $publishPath
    $env:INSTALLER_OUTPUT_DIR = $outputPath
    $env:APP_VERSION = $version
    & $Compiler (Join-Path $PSScriptRoot 'NiTorrent.iss')
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE." }
} finally {
    $env:PUBLISH_DIR = $previousPublishDir
    $env:INSTALLER_OUTPUT_DIR = $previousInstallerDir
    $env:APP_VERSION = $previousVersion
}

$installerPath = Join-Path $outputPath "NiTorrent-Setup-v$version-x64.exe"
Get-Item -LiteralPath $installerPath
