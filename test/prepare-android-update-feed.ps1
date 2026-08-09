[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$ApkPath,

    [ValidateRange(1, 65535)]
    [int]$Port = 8765,

    [ValidateRange(0, 2100000000)]
    [long]$InstalledVersionCode = 0,

    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\tmp\android-update-feed')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$resolvedApk = (Resolve-Path -LiteralPath $ApkPath).Path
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

$analysisApk = $resolvedApk
$temporaryAnalysisApk = $null
if ($resolvedApk.ToCharArray() | Where-Object { [int]$_ -gt 127 }) {
    $temporaryAnalysisApk = Join-Path $env:TEMP "InkstoneUpdateCandidate-$PID.apk"
    Copy-Item -LiteralPath $resolvedApk -Destination $temporaryAnalysisApk -Force
    $analysisApk = $temporaryAnalysisApk
}

try {
    $packageName = (& $apkAnalyzer manifest application-id $analysisApk).Trim()
    $versionName = (& $apkAnalyzer manifest version-name $analysisApk).Trim()
    $versionCode = [long](& $apkAnalyzer manifest version-code $analysisApk).Trim()
    if ($packageName -ne 'com.inkstone.writer') {
        throw "Unexpected APK package name: $packageName"
    }
    if ($versionCode -le $InstalledVersionCode) {
        throw "Candidate versionCode $versionCode must be higher than installed versionCode $InstalledVersionCode."
    }

    $signatureReport = & $apkSigner verify --verbose --print-certs $analysisApk
    if ($LASTEXITCODE -ne 0) { throw 'APK signature verification failed.' }
    $certificateLine = $signatureReport |
        Select-String -Pattern 'certificate SHA-256 digest:\s*([0-9A-Fa-f:]+)' |
        Select-Object -First 1
    if ($null -eq $certificateLine) { throw 'Could not read the APK signing certificate fingerprint.' }
    $certificateSha256 = ($certificateLine.Matches[0].Groups[1].Value -replace '[^0-9A-Fa-f]', '').ToUpperInvariant()
} finally {
    if ($null -ne $temporaryAnalysisApk -and (Test-Path -LiteralPath $temporaryAnalysisApk)) {
        Remove-Item -LiteralPath $temporaryAnalysisApk -Force
    }
}

$resolvedOutput = [System.IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $resolvedOutput -Force | Out-Null
$fileName = "Inkstone-Android-$versionName.apk"
$servedApk = Join-Path $resolvedOutput $fileName
Copy-Item -LiteralPath $resolvedApk -Destination $servedApk -Force
$servedFile = Get-Item -LiteralPath $servedApk
$sha256 = (Get-FileHash -LiteralPath $servedApk -Algorithm SHA256).Hash
$feedUrl = "http://127.0.0.1:$Port/update-manifest-android.json"
$manifest = [ordered]@{
    version = $versionName
    versionCode = $versionCode
    releaseDate = [DateTimeOffset]::Now.ToString('O')
    releaseNotes = 'Local loopback update acceptance package.'
    installerUrl = "http://127.0.0.1:$Port/$fileName"
    sha256 = $sha256
    installerSizeBytes = $servedFile.Length
    minimumSupportedVersion = '1.5.0'
    isInstallerSigned = $true
}
$manifestPath = Join-Path $resolvedOutput 'update-manifest-android.json'
[System.IO.File]::WriteAllText(
    $manifestPath,
    ($manifest | ConvertTo-Json -Depth 4) + [Environment]::NewLine,
    [System.Text.UTF8Encoding]::new($false))

[pscustomobject]@{
    Apk = $servedApk
    Manifest = $manifestPath
    Version = "$versionName ($versionCode)"
    Sha256 = $sha256
    CertificateSha256 = $certificateSha256
    FeedUrl = $feedUrl
    ServerCommand = "python -m http.server $Port --bind 127.0.0.1 --directory `"$resolvedOutput`""
    ReverseCommand = "adb reverse tcp:$Port tcp:$Port"
}
