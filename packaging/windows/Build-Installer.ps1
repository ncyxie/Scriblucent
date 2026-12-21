[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('x64', 'arm64')][string]$Architecture,
    [Parameter(Mandatory)][string]$Version,
    [string]$CompilerPath,
    [string]$VcRedistPath
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Keep tags, assembly versions, installer metadata and filenames in agreement.
if ($Version -cnotmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-((?:[0-9A-Za-z-]+\.)*[0-9A-Za-z-]+))?$') {
    throw 'Use a version such as 1.0.0 or 1.0.0-beta.2, without a v prefix.'
}
$versionParts = $Version.Split('-')[0].Split('.')
if (@($versionParts | Where-Object { [long]$_ -gt 65534 }).Count) {
    throw 'Version components must be at most 65534 for Windows version resources.'
}
if ($Version.Contains('-')) {
    foreach ($identifier in $Version.Substring($Version.IndexOf('-') + 1).Split('.')) {
        if ($identifier -match '^0[0-9]+$') { throw 'Numeric prerelease identifiers cannot have leading zeroes.' }
    }
}

$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$buildRoot = Join-Path $repository "artifacts/installers/$Version/win-$Architecture"
$publishDir = Join-Path $buildRoot 'app'
$outputDir = Join-Path $buildRoot 'setup'

# Clean only this architecture's generated staging directory.
if (Test-Path -LiteralPath $buildRoot) {
    $resolved = (Resolve-Path -LiteralPath $buildRoot).Path
    $allowed = [IO.Path]::GetFullPath((Join-Path $repository 'artifacts/installers')) + [IO.Path]::DirectorySeparatorChar
    if (!$resolved.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid installer staging path.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
New-Item -ItemType Directory -Path $publishDir, $outputDir -Force | Out-Null

if (!$CompilerPath) {
    $compiler = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($compiler) { $CompilerPath = $compiler.Source }
    else { $CompilerPath = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe' }
}
if (!(Test-Path -LiteralPath $CompilerPath -PathType Leaf)) { throw 'Install Inno Setup 6 or pass -CompilerPath.' }
$controlStyles = Join-Path $buildRoot 'control-styles'
& (Join-Path $PSScriptRoot 'Build-ControlStyles.ps1') -CompilerPath $CompilerPath -OutputDirectory $controlStyles
& (Join-Path $PSScriptRoot 'Test-InstallerLanguages.ps1') -EnglishCatalog (Join-Path (Split-Path $CompilerPath) 'Default.isl')
& (Join-Path $PSScriptRoot 'Test-WebViewRuntime.ps1') -CompilerPath $CompilerPath -OutputDirectory (Join-Path $buildRoot 'runtime-tests')
if ($env:GITHUB_ACTIONS -eq 'true') { & (Join-Path $PSScriptRoot 'Test-StandardUser.ps1') -ProfileOnly -OutputDirectory (Join-Path $buildRoot 'profile-tests') }
& (Join-Path $PSScriptRoot 'Build-SetupHelper.ps1') -Architecture $Architecture -OutputDirectory (Join-Path $buildRoot 'helper')
$helperPath = Join-Path $buildRoot 'helper/SetupHelper.exe'
& (Join-Path $PSScriptRoot 'Test-SetupHelper.ps1') -HelperPath $helperPath -OutputDirectory (Join-Path $buildRoot 'helper-tests')
if ($env:GITHUB_ACTIONS -eq 'true') { & (Join-Path $PSScriptRoot 'Test-OriginalUser.ps1') -HelperPath $helperPath }
& (Join-Path $PSScriptRoot 'Build-RecoveryTest.ps1') -CompilerPath $CompilerPath -HelperPath $helperPath -Architecture $Architecture -Version $Version -ControlStyleDirectory $controlStyles -OutputDirectory (Join-Path $buildRoot 'recovery-tests')
if ($env:GITHUB_ACTIONS -eq 'true') {
    $probeKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{2768A225-1F0D-43A6-9AF9-C6A8F8CAAA72}_is1'
    if (Test-Path $probeKey) { throw 'The runner already has a per-user installation.' }
    foreach ($scenario in 'fresh','legacy','override') {
        try {
            if ($scenario -ne 'fresh') {
                New-Item -Path $probeKey -Force | Out-Null
                New-ItemProperty $probeKey -Name InstallLocation -Value "$env:LOCALAPPDATA\Programs\Scriblucent Žinių biblioteka" | Out-Null
                New-ItemProperty $probeKey -Name DisplayVersion -Value '1.0.0-beta.2' | Out-Null
                New-ItemProperty $probeKey -Name 'Inno Setup: Selected Tasks' -Value 'desktopicon,fileassociations' | Out-Null
            }
            $contextResult = Join-Path $buildRoot "recovery-tests/context-$scenario.txt"
            $contextLog = Join-Path $buildRoot "recovery-tests/context-$scenario.log"
            $contextOptions = if ($scenario -eq 'override') { '/TASKS=""' } else { '' }
            $expectedTasks = if ($scenario -eq 'legacy') { 'selected' } else { 'none' }
            $contextTest = Start-Process -FilePath (Join-Path $buildRoot 'recovery-tests/RecoveryTestSetup.exe') -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LANG=lithuanian /ContextTestTasks=$expectedTasks /ContextTestResult=`"$contextResult`" /LOG=`"$contextLog`" $contextOptions" -WindowStyle Hidden -PassThru
            if (!$contextTest.WaitForExit(150000)) { Stop-Process -Id $contextTest.Id -Force; throw 'Installer user-context verification timed out.' }
            if ($contextTest.ExitCode -eq 0 -or !(Test-Path $contextResult) -or [IO.File]::ReadAllText($contextResult) -cne 'passed') {
                Get-Content $contextLog
                throw "Installer original-user handoff failed ($scenario)."
            }
        } finally { if ($scenario -ne 'fresh') { Remove-Item -LiteralPath $probeKey -Recurse -Force } }
    }
}

if (!$VcRedistPath) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    if (!(Test-Path -LiteralPath $vswhere)) { throw 'Visual Studio C++ redistributable files are required.' }
    $installations = @(& $vswhere -products '*' -property installationPath)
    foreach ($installation in $installations) {
        $redistRoot = Join-Path $installation 'VC/Redist/MSVC'
        if (!(Test-Path -LiteralPath $redistRoot)) { continue }
        $candidates = Get-ChildItem -LiteralPath $redistRoot -Directory |
            Where-Object Name -Match '^\d+\.\d+\.\d+$' |
            Sort-Object { [version]$_.Name } -Descending
        foreach ($candidate in $candidates) {
            $archRoot = Join-Path $candidate.FullName $Architecture
            if (!(Test-Path -LiteralPath $archRoot)) { continue }
            if (@(Get-ChildItem -LiteralPath $archRoot -Directory -Filter '*.CRT').Count -and
                @(Get-ChildItem -LiteralPath $archRoot -Directory -Filter '*.OpenMP').Count) {
                $VcRedistPath = $archRoot
                break
            }
        }
        if ($VcRedistPath) { break }
    }
}
if (!$VcRedistPath) { throw "Install the Visual Studio C++ $Architecture redistributable components, or pass -VcRedistPath." }

& $CompilerPath '/Qp' "/DOutputDir=$buildRoot/version-tests" (Join-Path $PSScriptRoot 'Test-VersionComparison.iss')
if ($LASTEXITCODE -ne 0) { throw 'Installer version tests did not compile.' }
$versionResult = Join-Path $buildRoot 'version-tests/result.txt'
$versionTests = Start-Process -FilePath (Join-Path $buildRoot 'version-tests/VersionComparisonTests.exe') `
    -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /ResultFile=`"$versionResult`"" -WindowStyle Hidden -Wait -PassThru
if (!(Test-Path -LiteralPath $versionResult) -or [IO.File]::ReadAllText($versionResult) -cne 'passed') {
    throw 'Installer semantic-version tests failed.'
}

& $CompilerPath '/Qp' "/DOutputDir=$buildRoot/shortcut-tests" (Join-Path $PSScriptRoot 'Test-ShortcutCleanup.iss')
if ($LASTEXITCODE -ne 0) { throw 'Installer shortcut tests did not compile.' }
$shortcutResult = Join-Path $buildRoot 'shortcut-tests/result.txt'
$shortcutLog = Join-Path $buildRoot 'shortcut-tests/setup.log'
$shortcutTests = Start-Process -FilePath (Join-Path $buildRoot 'shortcut-tests/ShortcutCleanupTests.exe') `
    -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /ResultFile=`"$shortcutResult`" /LOG=`"$shortcutLog`"" -WindowStyle Hidden -Wait -PassThru
if (!(Test-Path -LiteralPath $shortcutResult) -or [IO.File]::ReadAllText($shortcutResult) -cne 'passed') {
    if (Test-Path -LiteralPath $shortcutLog) { Get-Content -LiteralPath $shortcutLog }
    throw 'Installer Unicode shortcut cleanup tests failed.'
}

& dotnet publish (Join-Path $repository 'Scriblucent/Scriblucent.csproj') -c Release -r "win-$Architecture" `
    --self-contained true -p:PublishSingleFile=false -p:PublishTrimmed=false "-p:Version=$Version" -o $publishDir
if ($LASTEXITCODE -ne 0) { throw 'Application publish failed.' }
& (Join-Path $PSScriptRoot 'Build-LegacyTest.ps1') -CompilerPath $CompilerPath -Architecture $Architecture -PublishedApp (Join-Path $publishDir 'Scriblucent.exe') -OutputDirectory (Join-Path $buildRoot 'legacy-tests')

# App-local runtimes keep setup offline, including the worker's OpenMP dependency.
$crt = @(Get-ChildItem -LiteralPath $VcRedistPath -Directory -Filter '*.CRT')
$openMp = @(Get-ChildItem -LiteralPath $VcRedistPath -Directory -Filter '*.OpenMP')
if ($crt.Count -ne 1 -or $openMp.Count -ne 1) { throw 'Expected one CRT and one OpenMP redistributable directory.' }
foreach ($destination in @($publishDir, (Join-Path $publishDir 'AIWorker'))) {
    Get-ChildItem -LiteralPath $crt[0].FullName -Filter '*.dll' | Copy-Item -Destination $destination -Force
    Get-ChildItem -LiteralPath $openMp[0].FullName -Filter '*.dll' | Copy-Item -Destination $destination -Force
}

$required = @(
    'Scriblucent.exe', 'Scriblucent.dll', 'Scriblucent.deps.json', 'Scriblucent.runtimeconfig.json',
    'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'PresentationFramework.dll',
    'libSkiaSharp.dll', 'libHarfBuzzSharp.dll', 'e_sqlite3.dll', 'msvcp140.dll', 'vcruntime140.dll',
    'LICENSE', 'LICENSE-VirtualizingWrapPanel', 'THIRD-PARTY-NOTICES.md', 'Licenses/ThirdPartyNotices.txt',
    'EditorWeb/index.html', 'EditorWeb/editor.js', 'EditorWeb/editor.css', 'EditorWeb/THIRD-PARTY-LICENSES.txt',
    'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.Wpf.dll', 'WebView2Loader.dll',
    'AIWorker/Scriblucent.AI.Worker.exe', 'AIWorker/Scriblucent.AI.Worker.dll',
    'AIWorker/Scriblucent.AI.Worker.deps.json', 'AIWorker/Scriblucent.AI.Worker.runtimeconfig.json',
    'AIWorker/coreclr.dll', 'AIWorker/hostfxr.dll', 'AIWorker/hostpolicy.dll',
    'AIWorker/msvcp140.dll', 'AIWorker/vcruntime140.dll', 'AIWorker/vcomp140.dll'
)
if ($Architecture -eq 'x64') {
    $required += 'AIWorker/vcruntime140_1.dll', 'AIWorker/runtimes/win-x64/native/vulkan/llama.dll'
} else {
    $required += 'AIWorker/runtimes/win-arm64/native/llama.dll'
    if (Test-Path (Join-Path $publishDir 'AIWorker/runtimes/win-x64')) { throw 'ARM64 package contains x64 worker natives.' }
}
foreach ($relative in $required) {
    if (!(Test-Path -LiteralPath (Join-Path $publishDir $relative) -PathType Leaf)) { throw "Missing packaged dependency: $relative" }
}
foreach ($relative in @('Scriblucent.runtimeconfig.json', 'AIWorker/Scriblucent.AI.Worker.runtimeconfig.json')) {
    $config = Get-Content -LiteralPath (Join-Path $publishDir $relative) -Raw | ConvertFrom-Json
    if (!$config.runtimeOptions.PSObject.Properties['includedFrameworks'] -or
        $config.runtimeOptions.PSObject.Properties['framework'] -or $config.runtimeOptions.PSObject.Properties['frameworks']) {
        throw "Package is not self-contained: $relative"
    }
}

$packageRootOutput = & dotnet nuget locals global-packages --list --force-english-output
if ($LASTEXITCODE -ne 0) { throw 'Cannot locate runtime license files.' }
$packageRoot = ($packageRootOutput -replace '^global-packages:\s*', '').Trim()
$appRuntime = Get-Content -LiteralPath (Join-Path $publishDir 'Scriblucent.runtimeconfig.json') -Raw | ConvertFrom-Json
$licensesDir = Join-Path $publishDir 'Licenses'
New-Item -ItemType Directory -Path $licensesDir -Force | Out-Null
foreach ($framework in $appRuntime.runtimeOptions.includedFrameworks) {
    $package = Join-Path $packageRoot "$($framework.name.ToLowerInvariant()).runtime.win-$Architecture/$($framework.version)"
    $license = @(Get-ChildItem -LiteralPath $package -File | Where-Object Name -Match '^LICENSE(?:\.TXT)?$')
    if ($license.Count -ne 1) { throw "Missing runtime license: $($framework.name)" }
    Copy-Item -LiteralPath $license[0].FullName -Destination (Join-Path $licensesDir "$($framework.name)-LICENSE.txt")
    $notice = Join-Path $package 'THIRD-PARTY-NOTICES.TXT'
    if (Test-Path -LiteralPath $notice) {
        Copy-Item -LiteralPath $notice -Destination (Join-Path $licensesDir "$($framework.name)-THIRD-PARTY-NOTICES.txt")
    }
}

# Verify native architecture, including redistributables, before creating a distributable installer.
$expectedMachine = if ($Architecture -eq 'x64') { 0x8664 } else { 0xAA64 }
foreach ($relative in @('Scriblucent.exe', 'coreclr.dll', 'libSkiaSharp.dll', 'e_sqlite3.dll', 'AIWorker/Scriblucent.AI.Worker.exe', 'AIWorker/coreclr.dll', 'AIWorker/msvcp140.dll', 'AIWorker/vcomp140.dll')) {
    $bytes = [IO.File]::ReadAllBytes((Join-Path $publishDir $relative))
    $peOffset = [BitConverter]::ToInt32($bytes, 0x3c)
    if ([BitConverter]::ToUInt16($bytes, $peOffset + 4) -ne $expectedMachine) { throw "Incorrect architecture: $relative" }
}
$appInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $publishDir 'Scriblucent.dll'))
$actualVersion = $appInfo.ProductVersion.Split('+')[0]
if ($actualVersion -cne $Version) { throw "Packaged app version $actualVersion does not match $Version." }
if ($appInfo.CompanyName -cne 'ncyxie') { throw 'The packaged app has incorrect publisher metadata.' }
$unwanted = @(Get-ChildItem -LiteralPath $publishDir -Recurse -File | Where-Object {
    $_.Extension -in '.pdb', '.gguf', '.db', '.ps1', '.cs', '.csproj' -or
    $_.Name -match '^(settings\.json|appsettings\.json|\.env)$'
})
if ($unwanted.Count) { throw "Unexpected files in installer: $($unwanted.Name -join ', ')" }

& (Join-Path $PSScriptRoot 'Test-PublishedDependencies.ps1') -PublishDirectory $publishDir -Architecture $Architecture -PruneUnusedRedistributables
if ($Architecture -eq [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant()) {
    & (Join-Path $publishDir 'AIWorker/Scriblucent.AI.Worker.exe') --self-test --backend cpu
    if ($LASTEXITCODE -ne 0) { throw 'The packaged CPU backend failed its native self-test.' }
}

$payloadFiles = @(Get-ChildItem -LiteralPath $publishDir -Recurse -File)
$webViewBootstrapper = & (Join-Path $PSScriptRoot 'Get-WebView2Bootstrapper.ps1') -Destination (Join-Path $buildRoot 'prerequisites')
$manifest = Join-Path $buildRoot 'payload.sha256'
$manifestLines = @($payloadFiles | Sort-Object FullName | ForEach-Object {
    $relative = $_.FullName.Substring($publishDir.Length + 1)
    (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + '|' + $relative
})
[IO.File]::WriteAllLines($manifest, $manifestLines, [Text.UTF8Encoding]::new($false))
$payloadBytes = ($payloadFiles | Measure-Object Length -Sum).Sum
$inventory = [ordered]@{ version=$Version; architecture=$Architecture; files=$payloadFiles.Count; bytes=$payloadBytes }
$inventory | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $buildRoot 'package-inventory.json') -Encoding utf8
Write-Host "Payload: $($payloadFiles.Count) files, $([Math]::Round($payloadBytes / 1MB, 1)) MiB."

& $CompilerPath "/DAppVersion=$Version" "/DNumericVersion=$($versionParts -join '.').0" `
    "/DTargetArch=$Architecture" "/DPublishDir=$publishDir" "/DOutputDir=$outputDir" "/DHelperPath=$helperPath" "/DManifestPath=$manifest" "/DControlStyleDir=$controlStyles" "/DWebView2BootstrapperPath=$webViewBootstrapper" (Join-Path $PSScriptRoot 'Scriblucent.iss')
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
$installer = Join-Path $outputDir "Scriblucent-$Version-win-$Architecture-Setup.exe"
if (!(Test-Path -LiteralPath $installer)) { throw 'Installer output is missing.' }
$setupInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo($installer)
# Inno Setup reserves 60 characters for this resource and pads the value with spaces.
if ($setupInfo.CompanyName.Trim() -cne 'ncyxie') { throw 'The installer has incorrect publisher metadata.' }
$hash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $([IO.Path]::GetFileName($installer))" | Set-Content -LiteralPath "$installer.sha256" -Encoding ascii
Write-Host "Installer ready: $installer"
