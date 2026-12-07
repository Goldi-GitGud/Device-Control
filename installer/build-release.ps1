# build-release.ps1 - build, test, publish, stage, and checksum a self-contained win-x64 release package.
#
# Run from 64-bit PowerShell (no elevation required):
#   powershell -NoProfile -ExecutionPolicy Bypass -File installer\build-release.ps1 -Version 1.5.0
#
# Output layout under <OutputDir> (defaults to <RepoRoot>\dist):
#   DeviceControl-v<Version>-win-x64\
#   DeviceControl-v<Version>-win-x64.zip
#   SHA256SUMS.txt

[CmdletBinding()]
param(
    [string]$Version = '1.5.0',
    [string]$OutputDir,
    [switch]$SkipTests
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$scriptDirectory = $PSScriptRoot
if ([string]::IsNullOrEmpty($scriptDirectory) -and -not [string]::IsNullOrEmpty($PSCommandPath)) {
    $scriptDirectory = Split-Path -Parent $PSCommandPath
}

if ([string]::IsNullOrEmpty($scriptDirectory) -or
    -not (Test-Path -LiteralPath (Join-Path $scriptDirectory 'install.ps1'))) {
    Write-Host ''
    Write-Host ('ERROR: cannot locate this script''s folder. Run it as a file, not as pasted text: ' +
        'powershell -NoProfile -ExecutionPolicy Bypass -File installer\build-release.ps1')
    exit 1
}

function Invoke-DotNet {
    param([Parameter(Mandatory = $true)][string[]]$Arguments)

    Write-Host ('RUN dotnet ' + ($Arguments -join ' '))
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw ("dotnet command failed with exit code " + $LASTEXITCODE + ": dotnet " + ($Arguments -join ' '))
    }
}

try {
    $repoRoot = [System.IO.Path]::GetFullPath((Split-Path -Parent $scriptDirectory))
    $solutionPath = Join-Path $repoRoot 'DeviceControl.sln'
    if (-not (Test-Path -LiteralPath $solutionPath -PathType Leaf)) {
        throw ("DeviceControl.sln not found at repository root: " + $repoRoot)
    }

    if ([string]::IsNullOrWhiteSpace($Version) -or
        $Version -notmatch '^(\d+\.\d+\.\d+)(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$') {
        throw ("Invalid -Version '" + $Version + "'. Expected semantic version such as '1.0.0' or '1.0.0-rc1'.")
    }
    $numericPrefix = $Matches[1]

    $dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($null -eq $dotnetCmd) {
        throw 'dotnet SDK not found on PATH. Install the .NET 10 SDK and re-run build-release.ps1.'
    }

    if ([string]::IsNullOrWhiteSpace($OutputDir)) {
        $OutputDir = Join-Path $repoRoot 'dist'
    }
    else {
        $OutputDir = [System.IO.Path]::GetFullPath($OutputDir)
    }

    $packageName = 'DeviceControl-v' + $Version + '-win-x64'
    $stageRoot = Join-Path $OutputDir $packageName
    $appStageDir = Join-Path $stageRoot 'app'
    $serviceStageDir = Join-Path $stageRoot 'service'
    $installStageDir = Join-Path $stageRoot 'install'
    $configStageDir = Join-Path $stageRoot 'config'
    $zipPath = Join-Path $OutputDir ($packageName + '.zip')
    $checksumsPath = Join-Path $OutputDir 'SHA256SUMS.txt'

    $appProject = Join-Path $repoRoot 'src\App.Windows\App.Windows.csproj'
    $serviceProject = Join-Path $repoRoot 'src\Service.Windows\Service.Windows.csproj'
    $coreTestsProject = Join-Path $repoRoot 'tests\Core.Tests\Core.Tests.csproj'
    $integrationTestsProject = Join-Path $repoRoot 'tests\Integration.Windows\Integration.Windows.csproj'
    $toolsInstallDir = Join-Path $repoRoot 'tools\install'
    $sampleConfigSource = Join-Path $repoRoot 'config\sample.json'
    $licenseSource = Join-Path $repoRoot 'LICENSE'

    foreach ($requiredFile in @(
        $appProject,
        $serviceProject,
        $coreTestsProject,
        $integrationTestsProject,
        (Join-Path $toolsInstallDir 'install-service.ps1'),
        (Join-Path $toolsInstallDir 'uninstall-service.ps1'),
        (Join-Path $toolsInstallDir 'service-install-common.ps1'),
        (Join-Path $scriptDirectory 'install.ps1'),
        (Join-Path $scriptDirectory 'uninstall.ps1'),
        (Join-Path $scriptDirectory 'README-INSTALL.txt'),
        $sampleConfigSource,
        $licenseSource
    )) {
        if (-not (Test-Path -LiteralPath $requiredFile -PathType Leaf)) {
            throw ("Required release input not found: " + $requiredFile)
        }
    }

    Write-Host ''
    Write-Host 'Device Control - Build Release Package'
    Write-Host ('Repository    : ' + $repoRoot)
    Write-Host ('Version       : ' + $Version + ' (assembly prefix ' + $numericPrefix + ')')
    Write-Host ('Output dir    : ' + $OutputDir)
    Write-Host ('Skip tests    : ' + $SkipTests.IsPresent)

    $repoRootPrefix = $repoRoot.TrimEnd('\') + '\'
    foreach ($proc in @(Get-Process -Name 'DeviceControl.App.Windows', 'DeviceControl.Service.Windows' -ErrorAction SilentlyContinue)) {
        $procPath = $null
        try {
            $procPath = $proc.Path
        }
        catch {
            continue
        }

        if ([string]::IsNullOrWhiteSpace($procPath)) {
            continue
        }

        $normalizedProcPath = [System.IO.Path]::GetFullPath($procPath)
        if ($normalizedProcPath.StartsWith($repoRootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw (
                "Cannot build release package while " + $proc.ProcessName + " (PID " + $proc.Id +
                ") is running from inside the repository: '" + $normalizedProcPath + "'. " +
                "Windows locks bin\Release binaries during dotnet test/publish. Close the tray app from its tray menu " +
                "(or run: `"" + $normalizedProcPath + "`" --shutdown) and re-run build-release.ps1."
            )
        }
    }

    if (-not $SkipTests.IsPresent) {
        Invoke-DotNet @('test', $coreTestsProject, '-c', 'Release', '--nologo')
        Invoke-DotNet @('test', $integrationTestsProject, '-c', 'Release', '--nologo')
    }

    New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
    if (Test-Path -LiteralPath $stageRoot) {
        Remove-Item -LiteralPath $stageRoot -Recurse -Force
    }
    if (Test-Path -LiteralPath $zipPath) {
        Remove-Item -LiteralPath $zipPath -Force
    }

    New-Item -ItemType Directory -Path $appStageDir -Force | Out-Null
    New-Item -ItemType Directory -Path $serviceStageDir -Force | Out-Null
    New-Item -ItemType Directory -Path $installStageDir -Force | Out-Null
    New-Item -ItemType Directory -Path $configStageDir -Force | Out-Null

    Invoke-DotNet @(
        'publish', $appProject,
        '-c', 'Release',
        '-r', 'win-x64',
        '--self-contained', 'true',
        ('-p:Version=' + $numericPrefix),
        '-p:PublishReadyToRun=true',
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        '-p:NuGetAudit=false',
        '--nologo',
        '-o', $appStageDir
    )

    Invoke-DotNet @(
        'publish', $serviceProject,
        '-c', 'Release',
        '-r', 'win-x64',
        '--self-contained', 'true',
        ('-p:Version=' + $numericPrefix),
        '-p:PublishReadyToRun=true',
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        '-p:NuGetAudit=false',
        '--nologo',
        '-o', $serviceStageDir
    )

    foreach ($scriptName in @('install-service.ps1', 'uninstall-service.ps1', 'service-install-common.ps1')) {
        Copy-Item -LiteralPath (Join-Path $toolsInstallDir $scriptName) -Destination (Join-Path $installStageDir $scriptName) -Force
    }

    Copy-Item -LiteralPath $sampleConfigSource -Destination (Join-Path $configStageDir 'sample.json') -Force
    Copy-Item -LiteralPath (Join-Path $scriptDirectory 'install.ps1') -Destination (Join-Path $stageRoot 'install.ps1') -Force
    Copy-Item -LiteralPath (Join-Path $scriptDirectory 'uninstall.ps1') -Destination (Join-Path $stageRoot 'uninstall.ps1') -Force
    Copy-Item -LiteralPath (Join-Path $scriptDirectory 'README-INSTALL.txt') -Destination (Join-Path $stageRoot 'README-INSTALL.txt') -Force
    Copy-Item -LiteralPath $licenseSource -Destination (Join-Path $stageRoot 'LICENSE') -Force

    $stagedAppExe = Join-Path $appStageDir 'DeviceControl.App.Windows.exe'
    $stagedServiceExe = Join-Path $serviceStageDir 'DeviceControl.Service.Windows.exe'
    if (-not (Test-Path -LiteralPath $stagedAppExe -PathType Leaf)) {
        throw ("Published app binary missing: " + $stagedAppExe)
    }
    if (-not (Test-Path -LiteralPath $stagedServiceExe -PathType Leaf)) {
        throw ("Published service binary missing: " + $stagedServiceExe)
    }

    Compress-Archive -Path $stageRoot -DestinationPath $zipPath -Force
    if (-not (Test-Path -LiteralPath $zipPath -PathType Leaf)) {
        throw ("Failed to create release archive: " + $zipPath)
    }

    $hashTargets = @(
        @{ Path = $zipPath; Relative = ($packageName + '.zip') },
        @{ Path = $stagedAppExe; Relative = ($packageName + '/app/DeviceControl.App.Windows.exe') },
        @{ Path = $stagedServiceExe; Relative = ($packageName + '/service/DeviceControl.Service.Windows.exe') }
    )

    $checksumLines = New-Object System.Collections.Generic.List[string]
    foreach ($target in $hashTargets) {
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $target.Path).Hash.ToLowerInvariant()
        $checksumLines.Add($hash + '  ' + $target.Relative)
    }

    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllLines($checksumsPath, $checksumLines, $utf8NoBom)

    Write-Host ''
    Write-Host 'Release package complete.'
    Write-Host ('Stage folder : ' + $stageRoot)
    Write-Host ('Archive      : ' + $zipPath)
    Write-Host ('Checksums    : ' + $checksumsPath)
    exit 0
}
catch {
    Write-Host ''
    Write-Host ('ERROR: ' + $_.Exception.Message)
    exit 1
}
