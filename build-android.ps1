[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+(?:\.\d+)?$')]
    [string]$Version,

    [Parameter(Mandatory = $true)]
    [ValidateRange(1, 2100000000)]
    [long]$VersionCode,

    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$ReleaseNotes,

    [string]$InstallerDownloadUrl,
    [string]$MinimumSupportedVersion = '1.5.0',
    [switch]$NoRestore
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Require-EnvironmentValue([string]$Name) {
    $value = [Environment]::GetEnvironmentVariable($Name)
    if ([string]::IsNullOrWhiteSpace($value)) {
        throw "Missing environment variable $Name. Signing credentials are never read from repository files."
    }
    return $value
}

function Normalize-Fingerprint([string]$Value) {
    return ($Value -replace '[^0-9A-Fa-f]', '').ToUpperInvariant()
}

$sourceRoot = $PSScriptRoot
if ($sourceRoot.ToCharArray() | Where-Object { [int]$_ -gt 127 }) {
    throw 'The Android build path must contain ASCII characters only. Run C:\Users\chenyy\Inkstone\build-android.ps1.'
}

$projectPath = Join-Path $sourceRoot 'src\Inkstone.Mobile\Inkstone.Mobile.csproj'
$distDirectory = Join-Path $sourceRoot 'dist'
$manifestDirectory = Join-Path $distDirectory 'update'
$keyStorePath = [System.IO.Path]::GetFullPath((Require-EnvironmentValue 'INKSTONE_ANDROID_KEYSTORE'))
$keyAlias = Require-EnvironmentValue 'INKSTONE_ANDROID_KEY_ALIAS'
$expectedCertificate = Normalize-Fingerprint (Require-EnvironmentValue 'INKSTONE_ANDROID_CERT_SHA256')
if (-not (Test-Path -LiteralPath $keyStorePath -PathType Leaf)) {
    throw "Android signing keystore does not exist: $keyStorePath"
}
if ($expectedCertificate.Length -ne 64) {
    throw 'INKSTONE_ANDROID_CERT_SHA256 must be a 64-digit SHA-256 fingerprint.'
}
if ([string]::IsNullOrWhiteSpace($env:INKSTONE_ANDROID_STORE_PASSWORD) -or
    [string]::IsNullOrWhiteSpace($env:INKSTONE_ANDROID_KEY_PASSWORD)) {
    throw 'INKSTONE_ANDROID_STORE_PASSWORD and INKSTONE_ANDROID_KEY_PASSWORD are required.'
}

if ([string]::IsNullOrWhiteSpace($InstallerDownloadUrl)) {
    $InstallerDownloadUrl = "https://github.com/Cyy555-code/Inkstone/releases/download/android-latest/Inkstone-Android-$Version.apk"
}
$installerUri = $null
if (-not [Uri]::TryCreate($InstallerDownloadUrl, [UriKind]::Absolute, [ref]$installerUri) -or
    $installerUri.Scheme -ne 'https' -or
    -not $installerUri.AbsolutePath.EndsWith('.apk', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'InstallerDownloadUrl must be an HTTPS URL ending in .apk.'
}

$androidHome = if ([string]::IsNullOrWhiteSpace($env:ANDROID_HOME)) {
    Join-Path $env:LOCALAPPDATA 'Android\Sdk'
} else {
    $env:ANDROID_HOME
}
$apkAnalyzer = Join-Path $androidHome 'cmdline-tools\latest\bin\apkanalyzer.bat'
$buildTools = Get-ChildItem -LiteralPath (Join-Path $androidHome 'build-tools') -Directory |
    Sort-Object { [version]$_.Name } -Descending |
    Select-Object -First 1
if ($null -eq $buildTools) { throw 'No Android SDK build-tools installation was found.' }
$apkSigner = Join-Path $buildTools.FullName 'apksigner.bat'
foreach ($tool in @($apkAnalyzer, $apkSigner)) {
    if (-not (Test-Path -LiteralPath $tool -PathType Leaf)) {
        throw "Missing Android build tool: $tool"
    }
}

$projectXml = [xml](Get-Content -LiteralPath $projectPath -Raw -Encoding UTF8)
$configuredVersion = [string]$projectXml.Project.PropertyGroup.ApplicationDisplayVersion
$configuredVersionCode = [long]$projectXml.Project.PropertyGroup.ApplicationVersion
if ($configuredVersion -ne $Version -or $configuredVersionCode -ne $VersionCode) {
    throw "Project version $configuredVersion ($configuredVersionCode) does not match $Version ($VersionCode)."
}

$publishArguments = @(
    'publish',
    $projectPath,
    '-f', 'net10.0-android',
    '-c', 'Release',
    '-p:AndroidPackageFormat=apk',
    '-p:EmbedAssembliesIntoApk=true',
    '-p:AndroidUseSharedRuntime=false',
	'-p:AndroidStoreUncompressedFileExtensions=.so',
    '-p:AndroidKeyStore=true',
    "-p:AndroidSigningKeyStore=$keyStorePath",
    "-p:AndroidSigningKeyAlias=$keyAlias",
    '-p:AndroidSigningStorePass=env:INKSTONE_ANDROID_STORE_PASSWORD',
    '-p:AndroidSigningKeyPass=env:INKSTONE_ANDROID_KEY_PASSWORD'
)
if ($NoRestore) { $publishArguments += '--no-restore' }

$buildStartedAtUtc = [DateTime]::UtcNow
& dotnet @publishArguments
if ($LASTEXITCODE -ne 0) { throw "Android Release build failed with exit code $LASTEXITCODE." }

$releaseDirectory = Join-Path (Split-Path $projectPath -Parent) 'bin\Release\net10.0-android'
$signedApk = Get-ChildItem -LiteralPath $releaseDirectory -Recurse -File -Filter '*-Signed.apk' |
    Where-Object { $_.LastWriteTimeUtc -ge $buildStartedAtUtc.AddSeconds(-2) } |
    Sort-Object LastWriteTimeUtc -Descending |
    Select-Object -First 1
if ($null -eq $signedApk) {
    throw 'The build completed without producing a new signed APK; stale artifacts will not be released.'
}

$packageName = (& $apkAnalyzer manifest application-id $signedApk.FullName).Trim()
$apkVersion = (& $apkAnalyzer manifest version-name $signedApk.FullName).Trim()
$apkVersionCode = [long](& $apkAnalyzer manifest version-code $signedApk.FullName).Trim()
$isDebuggable = (& $apkAnalyzer manifest debuggable $signedApk.FullName).Trim()
if ($packageName -ne 'com.inkstone.writer') { throw "Unexpected APK package name: $packageName" }
if ($apkVersion -ne $Version -or $apkVersionCode -ne $VersionCode) {
    throw "APK version $apkVersion ($apkVersionCode) does not match the release parameters."
}
if ($isDebuggable -ne 'false') { throw 'The Release APK is debuggable; publication is blocked.' }

Add-Type -AssemblyName System.IO.Compression.FileSystem
$apkArchive = [System.IO.Compression.ZipFile]::OpenRead($signedApk.FullName)
try {
    $nativeEntries = @($apkArchive.Entries | Where-Object {
        $_.FullName.StartsWith('lib/', [StringComparison]::Ordinal) -and
        $_.FullName.EndsWith('.so', [StringComparison]::OrdinalIgnoreCase)
    })
    if ($nativeEntries.Count -eq 0) {
        throw 'The APK contains no native runtime libraries.'
    }

    $compressedNativeEntries = @($nativeEntries | Where-Object {
        $_.CompressedLength -ne $_.Length
    })
    if ($compressedNativeEntries.Count -gt 0) {
        $firstInvalidEntry = $compressedNativeEntries[0].FullName
        throw "The APK compresses native library '$firstInvalidEntry'. Android publication is blocked because the app would abort before startup."
    }

    if (-not ($nativeEntries | Where-Object {
        $_.FullName.EndsWith('/libassembly-store.so', [StringComparison]::Ordinal)
    })) {
        throw 'The APK does not contain the managed assembly store.'
    }
} finally {
    $apkArchive.Dispose()
}

$signatureReport = & $apkSigner verify --verbose --print-certs $signedApk.FullName
if ($LASTEXITCODE -ne 0) { throw 'APK signature verification failed.' }
$certificateLine = $signatureReport |
    Select-String -Pattern 'certificate SHA-256 digest:\s*([0-9A-Fa-f:]+)' |
    Select-Object -First 1
if ($null -eq $certificateLine) { throw 'Could not read the APK signing certificate fingerprint.' }
$actualCertificate = Normalize-Fingerprint $certificateLine.Matches[0].Groups[1].Value
if ($actualCertificate -ne $expectedCertificate) {
    throw "APK signing certificate mismatch. Actual: $actualCertificate"
}

New-Item -ItemType Directory -Path $distDirectory -Force | Out-Null
New-Item -ItemType Directory -Path $manifestDirectory -Force | Out-Null
$versionedApkPath = Join-Path $distDirectory "Inkstone-Android-$Version.apk"
$stableApkPath = Join-Path $distDirectory 'Inkstone-Android.apk'
Copy-Item -LiteralPath $signedApk.FullName -Destination $versionedApkPath -Force
Copy-Item -LiteralPath $signedApk.FullName -Destination $stableApkPath -Force

$apkFile = Get-Item -LiteralPath $versionedApkPath
$apkHash = (Get-FileHash -LiteralPath $versionedApkPath -Algorithm SHA256).Hash
$manifest = [ordered]@{
    version = $Version
    versionCode = $VersionCode
    releaseDate = [DateTimeOffset]::Now.ToString('O')
    releaseNotes = $ReleaseNotes.Trim()
    installerUrl = $InstallerDownloadUrl
    sha256 = $apkHash
    installerSizeBytes = $apkFile.Length
    minimumSupportedVersion = $MinimumSupportedVersion
    isInstallerSigned = $true
}
$manifestPath = Join-Path $manifestDirectory 'update-manifest-android.json'
$manifestJson = $manifest | ConvertTo-Json -Depth 4
[System.IO.File]::WriteAllText(
    $manifestPath,
    $manifestJson + [Environment]::NewLine,
    [System.Text.UTF8Encoding]::new($false))

[pscustomobject]@{
    Apk = $versionedApkPath
    StableApk = $stableApkPath
    Manifest = $manifestPath
    Version = "$Version ($VersionCode)"
    Size = $apkFile.Length
    Sha256 = $apkHash
    CertificateSha256 = $actualCertificate
    Debuggable = $isDebuggable
}
