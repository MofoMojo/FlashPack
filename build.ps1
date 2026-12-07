[CmdletBinding()]
param(
    [switch]$Run,

    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Debug"
)

$ErrorActionPreference = "Stop"

$solutionPath = Join-Path $PSScriptRoot "FlashPack.sln"
$appProjectPath = Join-Path $PSScriptRoot "FlashPack.App\FlashPack.App.csproj"

Write-Host "Building FlashPack ($Configuration)..." -ForegroundColor Cyan
dotnet build $solutionPath -c $Configuration --nologo
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

if ($Run) {
    $exePath = Join-Path $PSScriptRoot "FlashPack.App\bin\$Configuration\net8.0-windows\FlashPack.App.exe"
    if (Test-Path $exePath) {
        Write-Host "Launching FlashPack..." -ForegroundColor Green
        Start-Process -FilePath $exePath
    }
    else {
        Write-Host "Launching FlashPack via dotnet run..." -ForegroundColor Green
        dotnet run --project $appProjectPath -c $Configuration --no-build
    }
}
