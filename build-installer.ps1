param(
    [ValidatePattern('^\d+\.\d+\.\d+(\.\d+)?$')]
    [string]$Version = '1.11.0',
    [switch]$SkipTests,
    [switch]$SkipPublish,
    [switch]$FrameworkDependent,
    [string]$InnoCompiler,
    [string]$CertificateThumbprint = $env:INKSTONE_SIGNING_CERT_THUMBPRINT,
    [string]$SignToolPath,
    [ValidatePattern('^https?://')]
    [string]$TimestampUrl = 'http://timestamp.digicert.com',
    [ValidatePattern('^$|^https://')]
    [string]$UpdateFeedUrl = '',
    [ValidatePattern('^$|^https://')]
    [string]$InstallerDownloadUrl = '',
    [ValidatePattern('^\d+\.\d+\.\d+(\.\d+)?$')]
    [string]$MinimumSupportedVersion = '1.4.0',
    [string]$ReleaseNotes = 'Multiple writing formats, Fountain export, Fanqie manuscript filling, and a refreshed workspace.',
    [string]$ReleaseNotesFile = '',
    [switch]$RequireSigned
)

$ErrorActionPreference = 'Stop'

$projectRoot = $PSScriptRoot
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.dotnet-home'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.nuget-packages'
$env:APPDATA = Join-Path $env:DOTNET_CLI_HOME 'AppData'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'

$desktopProject = Join-Path $projectRoot 'src\Inkstone.Desktop\Inkstone.Desktop.csproj'
$testProject = Join-Path $projectRoot 'src\Inkstone.Core.Tests\Inkstone.Core.Tests.csproj'
$nugetConfig = Join-Path $projectRoot 'NuGet.Config'
$publishDirectory = Join-Path $projectRoot 'artifacts\publish\win-x64'
$installerScript = Join-Path $projectRoot 'installer\Inkstone.iss'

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

if (-not [string]::IsNullOrWhiteSpace($ReleaseNotesFile)) {
    $resolvedReleaseNotesFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReleaseNotesFile)
    if (-not (Test-Path -LiteralPath $resolvedReleaseNotesFile -PathType Leaf)) {
        throw "Release notes file was not found: $resolvedReleaseNotesFile"
    }
    $ReleaseNotes = (Get-Content -LiteralPath $resolvedReleaseNotesFile -Raw -Encoding UTF8).Trim()
}

function Resolve-SignToolPath {
    param([string]$RequestedPath)

    if (-not [string]::IsNullOrWhiteSpace($RequestedPath)) {
        if (-not (Test-Path -LiteralPath $RequestedPath -PathType Leaf)) {
            throw "SignTool was not found: $RequestedPath"
        }

        return (Resolve-Path -LiteralPath $RequestedPath).Path
    }

    $command = Get-Command 'signtool.exe' -ErrorAction SilentlyContinue
    if ($command) {
        return $command.Source
    }

    $windowsKitsBin = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    if (Test-Path -LiteralPath $windowsKitsBin -PathType Container) {
        $sdkVersions = Get-ChildItem -LiteralPath $windowsKitsBin -Directory |
            Sort-Object Name -Descending

        foreach ($sdkVersion in $sdkVersions) {
            $candidate = Join-Path $sdkVersion.FullName 'x64\signtool.exe'
            if (Test-Path -LiteralPath $candidate -PathType Leaf) {
                return $candidate
            }
        }
    }

    return $null
}

function Invoke-SignFile {
    param(
        [Parameter(Mandatory)]
        [string]$Path,
        [Parameter(Mandatory)]
        [string]$Thumbprint,
        [Parameter(Mandatory)]
        [string]$ToolPath,
        [Parameter(Mandatory)]
        [string]$TimestampServer,
        [switch]$UseMachineStore
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "File to sign was not found: $Path"
    }

    $signArguments = @('sign')
    if ($UseMachineStore) {
        $signArguments += '/sm'
    }

    $signArguments += @(
        '/sha1', $Thumbprint,
        '/fd', 'SHA256',
        '/td', 'SHA256',
        '/tr', $TimestampServer,
        $Path
    )

    & $ToolPath @signArguments
    if ($LASTEXITCODE -ne 0) {
        throw "Signing failed: $Path"
    }
}

function Assert-ValidSignature {
    param(
        [Parameter(Mandatory)]
        [string]$Path,
        [Parameter(Mandatory)]
        [string]$ToolPath
    )

    & $ToolPath verify /pa /all $Path
    if ($LASTEXITCODE -ne 0) {
        throw "SignTool verification failed: $Path"
    }

    $signature = Get-AuthenticodeSignature -FilePath $Path
    if ($signature.Status -ne [System.Management.Automation.SignatureStatus]::Valid) {
        throw "Authenticode verification failed for '$Path': $($signature.StatusMessage)"
    }
}

$signingEnabled = -not [string]::IsNullOrWhiteSpace($CertificateThumbprint)
$signingCertificate = $null
$useMachineCertificateStore = $false

if ($RequireSigned -and -not $signingEnabled) {
    throw 'A trusted code-signing certificate is required. Pass -CertificateThumbprint or set INKSTONE_SIGNING_CERT_THUMBPRINT.'
}

if ($signingEnabled) {
    $CertificateThumbprint = ($CertificateThumbprint -replace '\s', '').ToUpperInvariant()
    $SignToolPath = Resolve-SignToolPath -RequestedPath $SignToolPath
    if ([string]::IsNullOrWhiteSpace($SignToolPath)) {
        throw 'SignTool was not found. Install the Windows SDK or pass -SignToolPath.'
    }

    $signingCertificate = @(
        Get-ChildItem -Path Cert:\CurrentUser\My -CodeSigningCert -ErrorAction SilentlyContinue
        Get-ChildItem -Path Cert:\LocalMachine\My -CodeSigningCert -ErrorAction SilentlyContinue
    ) | Where-Object { $_.Thumbprint -eq $CertificateThumbprint } | Select-Object -First 1

    if (-not $signingCertificate) {
        throw "Code-signing certificate was not found in the CurrentUser or LocalMachine personal store: $CertificateThumbprint"
    }

    if (-not $signingCertificate.HasPrivateKey) {
        throw "The code-signing certificate has no accessible private key: $CertificateThumbprint"
    }

    if ($signingCertificate.NotBefore -gt (Get-Date)) {
        throw "The code-signing certificate is not valid until $($signingCertificate.NotBefore.ToString('u'))."
    }

    if ($signingCertificate.NotAfter -le (Get-Date)) {
        throw "The code-signing certificate expired on $($signingCertificate.NotAfter.ToString('u'))."
    }

    $useMachineCertificateStore = $signingCertificate.PSPath -like '*LocalMachine*'
}

if (-not $SkipPublish) {
    if (-not $SkipTests) {
        dotnet restore $testProject --configfile $nugetConfig
        if ($LASTEXITCODE -ne 0) { throw 'Test project restore failed.' }

        dotnet run --project $testProject --no-restore
        if ($LASTEXITCODE -ne 0) { throw 'Core tests failed. Installer build stopped.' }
    }

    dotnet restore $desktopProject -r win-x64 --configfile $nugetConfig
    if ($LASTEXITCODE -ne 0) { throw 'Desktop project restore failed.' }

    Reset-GeneratedDirectory -Path $publishDirectory -ExpectedRelativePath 'artifacts\publish\win-x64'

    $publishArguments = @(
        'publish', $desktopProject,
        '-c', 'Release',
        '-r', 'win-x64',
        '--no-restore',
        ("-p:Version=$Version"),
        '-p:DebugType=None',
        '-p:DebugSymbols=false',
        '-o', $publishDirectory
    )

    if ($FrameworkDependent) {
        $publishArguments += '--self-contained'
        $publishArguments += 'false'
    }
    else {
        $publishArguments += '--self-contained'
        $publishArguments += 'true'
    }

    if (-not [string]::IsNullOrWhiteSpace($UpdateFeedUrl)) {
        $publishArguments += "-p:UpdateFeedUrl=$UpdateFeedUrl"
    }

    dotnet @publishArguments
    if ($LASTEXITCODE -ne 0) { throw 'Desktop application publish failed.' }
}

if (-not (Test-Path -LiteralPath (Join-Path $publishDirectory 'Inkstone.exe'))) {
    throw "Published application was not found: $publishDirectory\Inkstone.exe"
}

$signedApplicationFiles = @(
    (Join-Path $publishDirectory 'Inkstone.exe'),
    (Join-Path $publishDirectory 'Inkstone.dll'),
    (Join-Path $publishDirectory 'Inkstone.Core.dll')
)

if ($signingEnabled) {
    foreach ($applicationFile in $signedApplicationFiles) {
        Invoke-SignFile `
            -Path $applicationFile `
            -Thumbprint $CertificateThumbprint `
            -ToolPath $SignToolPath `
            -TimestampServer $TimestampUrl `
            -UseMachineStore:$useMachineCertificateStore
        Assert-ValidSignature -Path $applicationFile -ToolPath $SignToolPath
    }
}

if ([string]::IsNullOrWhiteSpace($InnoCompiler)) {
    $knownCompilers = @(
        (Join-Path $env:ProgramFiles 'Inno Setup 7\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 7\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    $InnoCompiler = $knownCompilers |
        Where-Object { $_ -and (Test-Path -LiteralPath $_) } |
        Select-Object -First 1
}

if ([string]::IsNullOrWhiteSpace($InnoCompiler) -or -not (Test-Path -LiteralPath $InnoCompiler)) {
    throw 'Inno Setup 6 or 7 was not found. Install it or pass the ISCC.exe path with -InnoCompiler.'
}

$publishDefine = '/DPublishDir=' + $publishDirectory
$versionDefine = '/DAppVersion=' + $Version
$innoArguments = @($versionDefine, $publishDefine)

if ($signingEnabled) {
    $innoSignCommand = '$q' + $SignToolPath + '$q sign'
    if ($useMachineCertificateStore) {
        $innoSignCommand += ' /sm'
    }

    $innoSignCommand += " /sha1 $CertificateThumbprint /fd SHA256 /td SHA256 /tr $TimestampUrl " + '$f'
    $innoArguments += '/DEnableSigning=1'
    $innoArguments += "/Sinkstone=$innoSignCommand"
}

$innoArguments += $installerScript
& $InnoCompiler @innoArguments
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }

$setupPath = Join-Path $projectRoot "dist\installer\Inkstone-Setup-$Version-win-x64.exe"
if ($signingEnabled) {
    Assert-ValidSignature -Path $setupPath -ToolPath $SignToolPath
}
elseif ($RequireSigned) {
    throw 'The installer was built without a signature.'
}

$portableDirectory = Join-Path $projectRoot 'dist\portable'
$portablePath = Join-Path $portableDirectory "Inkstone-$Version-win-x64-portable.zip"
New-Item -ItemType Directory -Path $portableDirectory -Force | Out-Null
Compress-Archive -Path (Join-Path $publishDirectory '*') -DestinationPath $portablePath -CompressionLevel Optimal -Force

$updateOutputDirectory = Join-Path $projectRoot 'dist\update'
New-Item -ItemType Directory -Path $updateOutputDirectory -Force | Out-Null
$isManifestReady = -not [string]::IsNullOrWhiteSpace($InstallerDownloadUrl)
$manifestInstallerUrl = if ($isManifestReady) {
    $InstallerDownloadUrl
}
else {
    "https://replace-with-your-download-host.example/Inkstone-Setup-$Version-win-x64.exe"
}
$manifest = [ordered]@{
    version = $Version
    releaseDate = (Get-Date).ToUniversalTime().ToString('o')
    releaseNotes = $ReleaseNotes
    installerUrl = $manifestInstallerUrl
    sha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $setupPath).Hash
    installerSizeBytes = (Get-Item -LiteralPath $setupPath).Length
    minimumSupportedVersion = $MinimumSupportedVersion
    isInstallerSigned = $signingEnabled
}
$manifestFileName = if ($isManifestReady) { 'update-manifest.json' } else { 'update-manifest.template.json' }
$manifestPath = Join-Path $updateOutputDirectory $manifestFileName
$manifest | ConvertTo-Json | Set-Content -LiteralPath $manifestPath -Encoding UTF8

Write-Host "`nInstaller created: $setupPath" -ForegroundColor Green
Write-Host "Portable package created: $portablePath" -ForegroundColor Green
Write-Host "Update manifest created: $manifestPath" -ForegroundColor Green
Write-Host 'Upgrades and uninstall preserve novels and settings under %LOCALAPPDATA%\Inkstone.' -ForegroundColor Green
if ($signingEnabled) {
    Write-Host "Authenticode signature verified: $($signingCertificate.Subject)" -ForegroundColor Green
}
else {
    Write-Warning 'This installer is UNSIGNED and may be blocked by Windows 11 Smart App Control. Do not distribute it to end users.'
}
if (-not $isManifestReady) {
    Write-Warning 'The update manifest is a template. Pass -InstallerDownloadUrl and -UpdateFeedUrl with real HTTPS addresses for automatic updates.'
}
