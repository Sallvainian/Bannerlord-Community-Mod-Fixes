[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet(
        'bk-diplomacy',
        'better-troop-hud',
        'relentless-smith-bk-redux',
        'captivity-events-1.4.7'
    )]
    [string]$Target,

    # Omit to package whatever version the tracked module DLL already carries.
    # Release runs always pass this so the payload is checked against the tag.
    [ValidatePattern('^\d+\.\d+\.\d+(?:[.-][0-9A-Za-z.-]+)?$')]
    [string]$Version,

    [string]$OutputDirectory = $env:RUNNER_TEMP
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path ([System.IO.Path]::GetTempPath()) 'bannerlord-community-mod-releases'
}

switch ($Target) {
    'bk-diplomacy' {
        $projectPath = 'mods/banner-kings-redux-diplomacy-compatibility'
        $archivePrefix = 'Banner-Kings-Redux-Diplomacy-Compatibility-v'
        $tagPrefix = 'bk-diplomacy-v'
        $moduleRoot = 'BK_Diplomacy_ModuleLoader_Patch'
        $versionedDll = 'BK_Diplomacy_ModuleLoader_Patch.dll'
        $requiredDlls = @($versionedDll)
        $displayName = 'Banner Kings Redux - Diplomacy Compatibility'
    }
    'better-troop-hud' {
        $projectPath = 'mods/better-troop-hud-1.4.7'
        $archivePrefix = 'Better-Troop-HUD-1.4.7-v'
        $tagPrefix = 'better-troop-hud-v'
        $moduleRoot = 'BetterTroopHUD.147'
        $versionedDll = 'BetterTroopHUD.dll'
        $requiredDlls = @($versionedDll)
        $displayName = 'Better Troop HUD - Bannerlord 1.4.7 Compatibility Port'
    }
    'relentless-smith-bk-redux' {
        $projectPath = 'mods/relentless-smith-bk-redux-compatibility'
        $archivePrefix = 'Relentless-Smith-BK-Redux-Compatibility-v'
        $tagPrefix = 'relentless-smith-bk-redux-v'
        $moduleRoot = 'RelentlessSmithConcise.BKRedux.Fixes'
        $versionedDll = 'RelentlessSmithConcise.BKRedux.Fixes.dll'
        $requiredDlls = @($versionedDll)
        $displayName = 'Relentless Smith - Banner Kings Redux Compatibility'
    }
    'captivity-events-1.4.7' {
        $projectPath = 'mods/captivity-events-1.4.7-compatibility-addon'
        $archivePrefix = 'Captivity-Events-Updated-1.4.7-v'
        $tagPrefix = 'captivity-events-1.4.7-v'
        $moduleRoot = 'zCaptivityEvents'
        # The upstream Captivity Events assembly carries its own version, so only
        # the safety layer is checked against the release version.
        $versionedDll = 'CaptivityEvents.147Fix.dll'
        $requiredDlls = @(
            'CaptivityEvents.dll',
            $versionedDll
        )
        $displayName = 'Captivity Events (Updated 1.4.7)'
    }
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$payloadRoot = Join-Path $repositoryRoot (Join-Path $projectPath 'Module')

if (-not (Test-Path -LiteralPath $payloadRoot -PathType Container)) {
    throw "Release payload directory not found: $payloadRoot"
}

$payloadRoots = @(Get-ChildItem -LiteralPath $payloadRoot -Force | ForEach-Object Name)
if ($payloadRoots.Count -ne 1 -or $payloadRoots[0] -ne $moduleRoot) {
    throw "$projectPath/Module must contain only the '$moduleRoot' module root; found: $($payloadRoots -join ', ')"
}

$modulePath = Join-Path $payloadRoot $moduleRoot

$manifestPath = Join-Path $modulePath 'SubModule.xml'
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw "Payload is missing $moduleRoot/SubModule.xml."
}

$binaryDirectory = Join-Path $modulePath (Join-Path 'bin' 'Win64_Shipping_Client')
foreach ($dllName in $requiredDlls) {
    $dllPath = Join-Path $binaryDirectory $dllName
    if (-not (Test-Path -LiteralPath $dllPath -PathType Leaf)) {
        throw "Payload is missing $moduleRoot/bin/Win64_Shipping_Client/$dllName."
    }
}

# The compatibility DLLs are built locally against an installed game, so the
# tracked payload is the only thing that proves which build is being released.
$versionedDllPath = Join-Path $binaryDirectory $versionedDll
$actualVersion = [System.Reflection.AssemblyName]::GetAssemblyName($versionedDllPath).Version
$actualVersionCore = '{0}.{1}.{2}' -f $actualVersion.Major, $actualVersion.Minor, $actualVersion.Build

if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = $actualVersionCore
}
else {
    # Refuse to publish a payload that was not rebuilt for this version.
    $expectedVersionCore = ($Version -split '[-.]' | Select-Object -First 3) -join '.'
    if ($actualVersionCore -ne $expectedVersionCore) {
        throw "$versionedDll is version $actualVersionCore but release $Version was requested. Rebuild the module and commit the updated payload."
    }
}

$archiveName = "$archivePrefix$Version.zip"
$releaseTag = "$tagPrefix$Version"

New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$outputArchive = Join-Path $OutputDirectory $archiveName
if (Test-Path -LiteralPath $outputArchive) {
    Remove-Item -LiteralPath $outputArchive -Force
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $payloadRoot,
    $outputArchive,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false
)

# Re-read the archive so the published bytes are validated, not just the payload
# directory they were produced from.
$archive = [System.IO.Compression.ZipFile]::OpenRead($outputArchive)
try {
    $entryNames = @($archive.Entries | ForEach-Object FullName)
    $topLevelRoots = @(
        $entryNames |
            Where-Object { $_ } |
            ForEach-Object { ($_ -split '/')[0] } |
            Sort-Object -Unique
    )

    if ($topLevelRoots.Count -ne 1 -or $topLevelRoots[0] -ne $moduleRoot) {
        throw "Archive must contain only the '$moduleRoot' module root."
    }

    $manifestEntry = "$moduleRoot/SubModule.xml"
    if ($manifestEntry -notin $entryNames) {
        throw "Archive is missing $manifestEntry."
    }

    foreach ($dllName in $requiredDlls) {
        $dllEntry = "$moduleRoot/bin/Win64_Shipping_Client/$dllName"
        if ($dllEntry -notin $entryNames) {
            throw "Archive is missing $dllEntry."
        }
    }

    $entryCount = $entryNames.Count
}
finally {
    $archive.Dispose()
}

$sha256 = (Get-FileHash -LiteralPath $outputArchive -Algorithm SHA256).Hash

if ($env:GITHUB_OUTPUT) {
    @(
        "archive_path=$outputArchive"
        "archive_name=$archiveName"
        "release_tag=$releaseTag"
        "display_name=$displayName"
        "version=$Version"
        "sha256=$sha256"
    ) | Add-Content -LiteralPath $env:GITHUB_OUTPUT
}

[pscustomobject]@{
    Target = $Target
    Version = $Version
    ReleaseTag = $releaseTag
    DisplayName = $displayName
    Archive = $outputArchive
    Entries = $entryCount
    SHA256 = $sha256
}
