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

dotnet restore $desktopProject -r win-x64 --configfile $nugetConfig
dotnet restore $testProject --configfile $nugetConfig
dotnet run --project $testProject --no-restore
dotnet publish $desktopProject -c Release -r win-x64 --no-restore --self-contained true -o $outputDirectory

Write-Host "`nBuild complete: $outputDirectory\Inkstone.exe" -ForegroundColor Green
