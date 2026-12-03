[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$InnoCompiler,
    [string]$OutputDirectory = 'bin/windows-installer'
)

$ErrorActionPreference = 'Stop'
$InnoCompiler = (Get-Item -LiteralPath $InnoCompiler).FullName
$repoRoot = Split-Path -Parent $PSScriptRoot
$outputDir = if ([IO.Path]::IsPathRooted($OutputDirectory)) {
    [IO.Path]::GetFullPath($OutputDirectory)
} else {
    [IO.Path]::GetFullPath((Join-Path $repoRoot $OutputDirectory))
}
$workDir = Join-Path $outputDir ("build-" + [Guid]::NewGuid().ToString('N'))
$publishDir = Join-Path $workDir 'publish'
$artifactsDir = Join-Path $workDir 'artifacts'
$runtimeVersion = '8.0.34'
$project = Join-Path $repoRoot 'src/ClipboardTranslator/ClipboardTranslator.csproj'

$publishArgs = @(
    'publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '--nologo'
    '--artifacts-path', $artifactsDir, '--output', $publishDir
    "-p:RuntimeFrameworkVersion=$runtimeVersion", '-p:DebugType=None', '-p:DebugSymbols=false'
)
dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

$runtimeConfig = Get-Content -LiteralPath (Join-Path $publishDir 'ClipboardTranslator.runtimeconfig.json') -Raw |
    ConvertFrom-Json
foreach ($framework in 'Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App') {
    if (-not ($runtimeConfig.runtimeOptions.includedFrameworks |
        Where-Object { $_.name -eq $framework -and $_.version -eq $runtimeVersion })) {
        throw "The published app must include $framework $runtimeVersion."
    }
}

$assetsPath = Join-Path $artifactsDir 'obj/ClipboardTranslator/project.assets.json'
$assets = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json
$packagesPath = $assets.project.restore.packagesPath
$corePack = Join-Path $packagesPath "microsoft.netcore.app.runtime.win-x64/$runtimeVersion"
$desktopPack = Join-Path $packagesPath "microsoft.windowsdesktop.app.runtime.win-x64/$runtimeVersion"
$licenseDir = New-Item -ItemType Directory -Path (Join-Path $publishDir 'licenses')
Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE') -Destination (Join-Path $licenseDir.FullName 'ClipboardTranslator-LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $corePack 'LICENSE.TXT') -Destination (Join-Path $licenseDir.FullName 'dotnet-LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $corePack 'THIRD-PARTY-NOTICES.TXT') -Destination (Join-Path $licenseDir.FullName 'dotnet-THIRD-PARTY-NOTICES.txt')
Copy-Item -LiteralPath (Join-Path $desktopPack 'LICENSE') -Destination (Join-Path $licenseDir.FullName 'dotnet-windowsdesktop-LICENSE.txt')

$distributableData = @(
    'ClipboardTranslator.deps.json'
    'ClipboardTranslator.runtimeconfig.json'
    'licenses\ClipboardTranslator-LICENSE.txt'
    'licenses\dotnet-LICENSE.txt'
    'licenses\dotnet-THIRD-PARTY-NOTICES.txt'
    'licenses\dotnet-windowsdesktop-LICENSE.txt'
)
foreach ($file in Get-ChildItem -LiteralPath $publishDir -Recurse -File -Force) {
    $relativePath = $file.FullName.Substring($publishDir.Length + 1)
    if ($file.Extension -notin '.dll', '.exe' -and $relativePath -notin $distributableData) {
        throw "Unexpected file in the installer payload: $relativePath"
    }
}

$app = Get-Item -LiteralPath (Join-Path $publishDir 'ClipboardTranslator.exe')
$scriptPath = Join-Path $PSScriptRoot 'ClipboardTranslator.iss'
& $InnoCompiler "/DPublishDir=$publishDir" "/DAppVersion=$($app.VersionInfo.ProductVersion)" "/O$outputDir" $scriptPath
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup compilation failed with exit code $LASTEXITCODE."
}
Get-Item -LiteralPath (Join-Path $outputDir 'ClipboardTranslator-Setup-win-x64.exe')
