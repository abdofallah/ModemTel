# build-all.ps1

# Define source files location with correct relative paths
$sourceFiles = @(
    "./serialib.cpp",
    "./serialib.h",
    "./serialib_wrapper.cpp",
    "./serialib_wrapper.h",
    "./SerialPortInfo.cpp",
    "./SerialPortInfo.h"
)

# Print current directory and list files
Write-Host "Current directory: $PWD"
Write-Host "Files in current directory:"
Get-ChildItem -File | ForEach-Object { Write-Host $_.Name }

# Ensure the output directories exist
New-Item -ItemType Directory -Force -Path "build-win64"
New-Item -ItemType Directory -Force -Path "build-linux64"

# Build Windows version
Write-Host "`nBuilding Windows version..."

# Create build directory structure
Push-Location build-win64

# Copy source files to build directory
foreach ($file in $sourceFiles) {
    $sourceFile = Join-Path $PSScriptRoot $file.TrimStart("./")
    if (Test-Path $sourceFile) {
        Copy-Item $sourceFile .
        Write-Host "Copied: $file"
    } else {
        Write-Host "Warning: Source file not found: $sourceFile"
    }
}

# Copy CMakeLists.txt
$cmakeListsPath = Join-Path $PSScriptRoot "CMakeLists.txt"
if (Test-Path $cmakeListsPath) {
    Copy-Item $cmakeListsPath .
    Write-Host "Copied: CMakeLists.txt"
} else {
    Write-Host "Error: CMakeLists.txt not found"
    exit 1
}

# Run CMake
Write-Host "`nRunning CMake..."
cmake . -G "MinGW Makefiles"
if ($LASTEXITCODE -eq 0) {
    cmake --build . --config Release
}
Pop-Location

# Check if Docker is running
$dockerRunning = $false
try {
    docker version | Out-Null
    $dockerRunning = $true
} catch {
    Write-Host "`nDocker is not running or not installed properly. Please check Docker Desktop installation."
    Write-Host "Skipping Linux build..."
}

if ($dockerRunning) {
    # Build Linux version using Docker
    Write-Host "`nBuilding Linux version..."
    docker build -t serialib-builder .

    # Create and get absolute path for temp directory
    $tempDir = Join-Path $PWD "temp-build"
    $tempDirAbs = (Get-Item $tempDir -ErrorAction SilentlyContinue).FullName
    if (-not $tempDirAbs) {
        New-Item -ItemType Directory -Force -Path $tempDir
        $tempDirAbs = (Get-Item $tempDir).FullName
    }

    # Copy source files to temporary directory
    foreach ($file in $sourceFiles) {
        $sourceFile = Join-Path $PSScriptRoot $file.TrimStart("./")
        if (Test-Path $sourceFile) {
            Copy-Item $sourceFile -Destination $tempDir
            Write-Host "Copied to temp: $file"
        } else {
            Write-Host "Warning: Source file not found: $sourceFile"
        }
    }
    Copy-Item $cmakeListsPath -Destination $tempDir

    # Convert Windows path to Docker path format
    $dockerPath = $tempDirAbs.Replace('\', '/').Replace('C:', '/c').Replace('D:', '/d').Replace('H:', '/h')

    # Build inside Docker
    Write-Host "`nBuilding in Docker using path: $dockerPath"
    docker run --rm -v "${dockerPath}:/src" serialib-builder /bin/bash -c $'
	mkdir -p build && cd build && \
	cmake .. && \
	make'

    # Copy the built Linux library
    if (Test-Path "$tempDir/build/lib/libserialib.so") {
        Copy-Item -Path "$tempDir/build/lib/libserialib.so" -Destination "build-linux64/"
        Write-Host "Linux build completed successfully"
    } else {
        Write-Host "Error: Linux build failed - library not found"
    }

    # Cleanup
    Remove-Item -Recurse -Force $tempDir
}

Write-Host "`nBuild process complete!"