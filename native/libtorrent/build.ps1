param(
    [string]$VcpkgRoot = $env:VCPKG_ROOT,
    [string]$CMake = 'cmake'
)
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
if (-not $VcpkgRoot) { $VcpkgRoot = Join-Path $repoRoot 'artifacts/native-tools/vcpkg' }
$vcpkgExecutable = Join-Path $VcpkgRoot 'vcpkg.exe'
if (-not (Test-Path -LiteralPath $vcpkgExecutable)) {
    throw 'Install/bootstrap vcpkg first, then pass -VcpkgRoot. See native/libtorrent/README.md.'
}
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$cppInstall = if (Test-Path -LiteralPath $vswhere) {
    & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
}
if (-not $cppInstall) {
    throw 'Visual Studio Desktop development with C++ is required (MSVC headers/libraries, CMake, Windows SDK). The .NET/AOT compiler alone is insufficient.'
}
if (-not (Get-Command $CMake -ErrorAction SilentlyContinue)) {
    $CMake = Join-Path $cppInstall 'Common7/IDE/CommonExtensions/Microsoft/CMake/CMake/bin/cmake.exe'
}
if (-not (Get-Command $CMake -ErrorAction SilentlyContinue)) { throw 'CMake 3.24+ is required. Pass -CMake with its executable path.' }
$buildRoot = Join-Path $repoRoot 'artifacts/native-build/win-x64'
$outputRoot = Join-Path $repoRoot 'artifacts/native/win-x64'
& $CMake -S $PSScriptRoot -B $buildRoot -A x64 "-DCMAKE_TOOLCHAIN_FILE=$VcpkgRoot/scripts/buildsystems/vcpkg.cmake" '-DVCPKG_TARGET_TRIPLET=x64-windows-static-md' '-DBUILD_TESTING=ON' "-DCMAKE_INSTALL_PREFIX=$outputRoot"
if ($LASTEXITCODE -ne 0) { throw 'Native CMake configure failed.' }
& $CMake --build $buildRoot --config Release --parallel
if ($LASTEXITCODE -ne 0) { throw 'Native compilation failed.' }
$ctest = Join-Path (Split-Path (Get-Command $CMake).Source) 'ctest.exe'
& $ctest --test-dir $buildRoot -C Release --output-on-failure --no-tests=error
if ($LASTEXITCODE -ne 0) { throw 'Native bridge tests failed.' }
& $CMake --install $buildRoot --config Release
if ($LASTEXITCODE -ne 0) { throw 'Native installation failed.' }
$licenseRoot = Join-Path $outputRoot 'licenses'
New-Item -ItemType Directory -Force -Path $licenseRoot | Out-Null
Get-ChildItem -LiteralPath (Join-Path $buildRoot 'vcpkg_installed/x64-windows-static-md/share') -Recurse -Filter copyright | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $licenseRoot ($_.Directory.Name + '.txt'))
}
Write-Output "Native bridge installed to $outputRoot. Rebuild the .NET app/tests to copy it."
