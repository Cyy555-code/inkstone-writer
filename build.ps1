$ErrorActionPreference = 'Stop'

$projectRoot = $PSScriptRoot
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.dotnet-home'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.nuget-packages'
$env:APPDATA = Join-Path $env:DOTNET_CLI_HOME 'AppData'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'

$desktopProject = Join-Path $projectRoot 'src\Inkstone.Desktop\Inkstone.Desktop.csproj'
$testProject = Join-Path $projectRoot 'src\Inkstone.Core.Tests\Inkstone.Core.Tests.csproj'
$nugetConfig = Join-Path $projectRoot 'NuGet.Config'
$outputDirectory = Join-Path $projectRoot 'dist\Inkstone'

function Reset-GeneratedDirectory {
    param(
        [Parameter(Mandatory)]
        [string]$Path,
        [Parameter(Mandatory)]
        [string]$ExpectedRelativePath
    )

    $expectedPath = [System.IO.Path]::GetFullPath((Join-Path $projectRoot $ExpectedRelativePath))
    $resolvedPath = [System.IO.Path]::GetFullPath($Path)
    if (-not [string]::Equals($resolvedPath.TrimEnd('\\'), $expectedPath.TrimEnd('\\'), [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to clean an unexpected generated directory: $resolvedPath"
    }

    if (Test-Path -LiteralPath $resolvedPath) {
        $existing = Get-Item -LiteralPath $resolvedPath -Force
        if (-not $existing.PSIsContainer -or ($existing.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing to clean a non-directory or linked generated path: $resolvedPath"
        }

        Remove-Item -LiteralPath $resolvedPath -Recurse -Force
    }

    New-Item -ItemType Directory -Path $resolvedPath -Force | Out-Null
}

dotnet restore $desktopProject -r win-x64 --configfile $nugetConfig
dotnet restore $testProject --configfile $nugetConfig
dotnet run --project $testProject --no-restore
Reset-GeneratedDirectory -Path $outputDirectory -ExpectedRelativePath 'dist\Inkstone'
dotnet publish $desktopProject -c Release -r win-x64 --no-restore --self-contained true -o $outputDirectory

Write-Host "`nBuild complete: $outputDirectory\Inkstone.exe" -ForegroundColor Green
