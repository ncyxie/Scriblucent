[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][ValidateSet('x64','arm64')][string]$Architecture
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# Lifecycle tests run only on disposable CI users; never replace a developer's installation or library.
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Run installer lifecycle tests on a disposable GitHub Actions runner.' }
$data = Join-Path $env:LOCALAPPDATA 'Scriblucent'
$uninstallKey = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{2768A225-1F0D-43A6-9AF9-C6A8F8CAAA72}_is1'
if ((Test-Path $data) -or (Test-Path $uninstallKey)) { throw 'The runner already contains Scriblucent user data or an installation.' }
$installer = (Resolve-Path "artifacts/installers/$Version/win-$Architecture/setup/*-Setup.exe").Path
$destination = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Scriblucent'
$logs = Join-Path $env:RUNNER_TEMP 'Scriblucent-setup-tests'
New-Item -ItemType Directory -Path $logs -Force | Out-Null
$script:sequence = 0

function Invoke-Setup([string]$File, [string]$Options = '', [bool]$ExpectSuccess = $true) {
    $script:sequence++
    $log = Join-Path $logs "setup-$script:sequence.log"
    $process = Start-Process -FilePath $File -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=`"$log`" $Options" -WindowStyle Hidden -PassThru
    if (!$process.WaitForExit(120000)) {
        Stop-Process -Id $process.Id -Force
        throw "Setup did not complete within two minutes: $File"
    }
    if (($process.ExitCode -eq 0) -ne $ExpectSuccess) {
        Get-Content $log
        throw "Unexpected setup exit code $($process.ExitCode) for $File"
    }
}

function Assert-Condition([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}

function Wait-For([scriptblock]$Condition, [string]$Description) {
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    while ([DateTime]::UtcNow -lt $deadline) {
        try { if (& $Condition) { return } }
        catch [IO.IOException] { }
        Start-Sleep -Milliseconds 200
    }
    throw "Timed out waiting for $Description"
}

function Assert-DataPreserved {
    foreach ($entry in $script:dataHashes.GetEnumerator()) {
        Assert-Condition ((Get-FileHash -LiteralPath $entry.Key -Algorithm SHA256).Hash -eq $entry.Value) "User data changed: $($entry.Key)"
    }
}

Invoke-Setup $installer '/TASKS="" /LANG=english'
$startMenu = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Scriblucent.lnk'
$desktop = Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'Scriblucent.lnk'
Assert-Condition ((Get-ItemProperty $uninstallKey).InstallLocation.TrimEnd('\') -eq $destination.TrimEnd('\')) 'Fresh install did not use Program Files.'
Assert-Condition (Test-Path $startMenu) 'Start menu shortcut is missing.'
Assert-Condition (!(Test-Path $desktop)) 'Desktop shortcut should be opt-in.'
Assert-Condition (!(Test-Path 'HKLM:\Software\Classes\Scriblucent.Note')) 'File associations should be opt-in.'
$env:DOTNET_ROOT = Join-Path $env:RUNNER_TEMP 'no-global-dotnet'
& "$destination/Scriblucent.AI.Worker.exe" --self-test --backend cpu
if ($LASTEXITCODE -ne 0) { throw 'Installed CPU native backend failed.' }

# Exercise shell import at startup, then hand off a different format to the running instance.
$noteFile = Join-Path $logs 'Import Žinios.scribnote'
$mapFile = Join-Path $logs 'Import mind map.scribmap'
$flashFile = Join-Path $logs 'Import flashcards.scribflash'
$quizFile = Join-Path $logs 'Import quiz.scribquiz'
@{ FormatVersion=1; Document=@{Id=[guid]::NewGuid().ToString();Title='Installer import note';Content=[Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes('{\rtf1\ansi Installer test note}'))} } | ConvertTo-Json -Depth 5 | Set-Content $noteFile -Encoding utf8
@{ FormatVersion=1; Document=@{Id=[guid]::NewGuid().ToString();Title='Installer import map';Root=@{Id=[guid]::NewGuid().ToString();Text='Planning';Children=@()}} } | ConvertTo-Json -Depth 6 | Set-Content $mapFile -Encoding utf8
$flashManifest = @{ FormatVersion=1; Document=@{Id=[guid]::NewGuid().ToString();Title='Installer import flashcards';Cards=@(@{Id=[guid]::NewGuid().ToString();Question='Question';Answer='Answer'})} } | ConvertTo-Json -Depth 8
$archive = [IO.Compression.ZipFile]::Open($flashFile, [IO.Compression.ZipArchiveMode]::Create)
try {
    $writer = [IO.StreamWriter]::new($archive.CreateEntry('manifest.json').Open())
    try { $writer.Write($flashManifest) } finally { $writer.Dispose() }
} finally { $archive.Dispose() }
@{ FormatVersion=1; Document=@{Id=[guid]::NewGuid().ToString();Title='Installer import quiz';Questions=@(@{Id=[guid]::NewGuid().ToString();Type=3;Question='Question';PlainTextAnswer='Answer'})} } | ConvertTo-Json -Depth 8 | Set-Content $quizFile -Encoding utf8
$sourceHashes = @{}
foreach ($file in @($noteFile,$mapFile,$flashFile,$quizFile)) { $sourceHashes[$file] = (Get-FileHash $file).Hash }
$app = Start-Process -FilePath "$destination/Scriblucent.exe" -ArgumentList "--import `"$noteFile`"" -WindowStyle Hidden -PassThru
try {
    Assert-Condition ($app.WaitForInputIdle(30000) -and !$app.HasExited) 'Installed application failed to start.'
    Wait-For { (Test-Path "$data/notes.json") -and ([IO.File]::ReadAllText("$data/notes.json").Contains('Installer import note')) } 'startup note import'
    $handoff = Start-Process -FilePath "$destination/Scriblucent.exe" -ArgumentList "--import `"$mapFile`" `"$flashFile`" `"$quizFile`"" -WindowStyle Hidden -PassThru
    Assert-Condition ($handoff.WaitForExit(20000) -and $handoff.ExitCode -eq 0) 'Second launch did not hand off to the library owner.'
    Wait-For { (Test-Path "$data/mind-maps.json") -and ([IO.File]::ReadAllText("$data/mind-maps.json").Contains('Installer import map')) } 'running-instance mind map import'
    Wait-For { (Test-Path "$data/flashcard-sets.json") -and ([IO.File]::ReadAllText("$data/flashcard-sets.json").Contains('Installer import flashcards')) } 'queued flashcard import'
    Wait-For { (Test-Path "$data/quizzes.json") -and ([IO.File]::ReadAllText("$data/quizzes.json").Contains('Installer import quiz')) } 'queued quiz import'
    Invoke-Setup $installer '' $false
    Invoke-Setup "$destination/unins000.exe" '' $false
    Assert-Condition (!$app.HasExited) 'Setup terminated the running application.'
    # Process.MainWindowHandle can select an editor or helper window. Close the named dashboard instead.
    Add-Type @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class InstallerAppWindows {
    public delegate bool EnumProc(IntPtr handle, IntPtr parameter);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc callback, IntPtr parameter);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr handle, StringBuilder text, int capacity);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);
}
'@
    $script:dashboardHandle = [IntPtr]::Zero
    [InstallerAppWindows+EnumProc]$findDashboard = {
        param($handle, $parameter)
        [uint32]$windowProcess = 0
        [void][InstallerAppWindows]::GetWindowThreadProcessId($handle, [ref]$windowProcess)
        if ($windowProcess -eq $app.Id) {
            $title = [Text.StringBuilder]::new(512)
            [void][InstallerAppWindows]::GetWindowText($handle, $title, $title.Capacity)
            Write-Host "Application window: $title"
            if ($title.ToString() -ceq 'Scriblucent') { $script:dashboardHandle = $handle }
        }
        return $true
    }
    [void][InstallerAppWindows]::EnumWindows($findDashboard, [IntPtr]::Zero)
    Assert-Condition ($script:dashboardHandle -ne [IntPtr]::Zero) 'Could not locate the dashboard window.'
    [void][InstallerAppWindows]::PostMessage($script:dashboardHandle, 0x10, [IntPtr]::Zero, [IntPtr]::Zero)
    if (!$app.WaitForExit(20000)) {
        # Capture only this disposable test application's controls, never the runner desktop.
        $captureScript = Join-Path $logs 'Capture-AppControls.ps1'
        @'
param([int]$ApplicationProcessId, [string]$OutputFile)
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $ApplicationProcessId)
$controls = [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Descendants, $condition)
$lines = foreach ($control in $controls) {
    try {
        $state = $control.Current
        if ($state.Name) { "$($state.ControlType.ProgrammaticName): $($state.Name)" }
    } catch { }
}
[IO.File]::WriteAllLines($OutputFile, [string[]]$lines, [Text.UTF8Encoding]::new($false))
'@ | Set-Content -LiteralPath $captureScript -Encoding utf8
        $output = Join-Path $logs 'application-controls.log'
        $capture = Start-Process -FilePath "$env:WINDIR/System32/WindowsPowerShell/v1.0/powershell.exe" `
            -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$captureScript`" -ApplicationProcessId $($app.Id) -OutputFile `"$output`"" -WindowStyle Hidden -PassThru
        if ($capture.WaitForExit(15000) -and (Test-Path $output)) { Get-Content $output }
        throw 'Application did not close gracefully.'
    }
} finally {
    if (!$app.HasExited) { Stop-Process -Id $app.Id -Force }
}
foreach ($entry in $sourceHashes.GetEnumerator()) { Assert-Condition ((Get-FileHash $entry.Key).Hash -eq $entry.Value) 'Shell import modified an exported source file.' }

# Representative persistent media and model data must survive every subsequent installer operation.
New-Item -ItemType Directory -Path "$data/Models", "$data/NotesMedia", "$data/FlashcardMedia" -Force | Out-Null
[IO.File]::WriteAllBytes("$data/NotesMedia/test.png", [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a+1cAAAAASUVORK5CYII='))
[IO.File]::WriteAllBytes("$data/FlashcardMedia/test.wav", [Text.Encoding]::ASCII.GetBytes('RIFF-preservation-fixture'))
[IO.File]::WriteAllText("$data/Models/test.gguf", 'Model preservation fixture; not an inference model.')
# The browser behind the note editor keeps its own files here and may still write them after the app has closed.
$script:dataHashes = @{}
Get-ChildItem $data -Recurse -File | Where-Object { !$_.FullName.StartsWith("$data\WebView2\") } | ForEach-Object { $script:dataHashes[$_.FullName] = (Get-FileHash $_.FullName -Algorithm SHA256).Hash }

# Reinstall with optional integrations, preserving a different application's existing default.
New-Item 'HKLM:\Software\Classes\.scribnote' -Force | Out-Null
Set-Item 'HKLM:\Software\Classes\.scribnote' -Value 'AnotherApplication.Note'
Invoke-Setup $installer '/TASKS="desktopicon,fileassociations"'
Assert-Condition (Test-Path $desktop) 'Requested desktop shortcut is missing.'
$associationCommand = (Get-Item 'HKLM:\Software\Classes\Scriblucent.Note\shell\open\command').GetValue('')
Assert-Condition ($associationCommand -ceq "`"$destination\Scriblucent.exe`" --import `"%1`"") 'Association command is not correctly quoted.'
Assert-Condition ((Get-Item 'HKLM:\Software\Classes\.scribnote').GetValue('') -eq 'AnotherApplication.Note') 'Setup replaced another application default.'
foreach ($type in @('Flashcards','MindMap','Quiz')) { Assert-Condition (Test-Path "HKLM:\Software\Classes\Scriblucent.$type\shell\open\command") "Missing association: $type" }
Assert-DataPreserved

# Simulate an installed stable version to exercise the new installer's semantic downgrade guard.
Set-ItemProperty $uninstallKey -Name DisplayVersion -Value '99.0.0'
try { Invoke-Setup $installer '' $false }
finally { Set-ItemProperty $uninstallKey -Name DisplayVersion -Value $Version }
Invoke-Setup $installer
Assert-Condition (Test-Path $desktop) 'Upgrade did not retain the desktop shortcut choice.'
Assert-Condition (Test-Path 'HKLM:\Software\Classes\Scriblucent.Note') 'Upgrade did not retain association choice.'
Invoke-Setup $installer '/TASKS=""'
Assert-Condition (!(Test-Path 'HKLM:\Software\Classes\Scriblucent.Note')) 'Disabling associations did not remove owned registrations.'
Assert-Condition (!(Test-Path $desktop)) 'Disabling the desktop shortcut did not remove it.'

# Exercise real replacement, cancellation and abrupt termination with a non-distributable test installer.
$recoveryInstaller = (Resolve-Path "artifacts/installers/$Version/win-$Architecture/recovery-tests/RecoveryTestSetup.exe").Path
$sentinel = Join-Path $destination 'setup-recovery-fixture.txt'
[IO.File]::WriteAllText($sentinel, 'Preserve files that were present before an upgrade.')
$programHashes = @{}
Get-ChildItem $destination -Recurse -File | ForEach-Object { $programHashes[$_.FullName] = (Get-FileHash $_.FullName).Hash }
function Assert-ProgramRestored {
    foreach ($entry in $programHashes.GetEnumerator()) {
        Assert-Condition ((Test-Path -LiteralPath $entry.Key) -and (Get-FileHash -LiteralPath $entry.Key).Hash -eq $entry.Value) "Failed to restore program file: $($entry.Key)"
    }
    Assert-Condition ((Get-ItemProperty $uninstallKey).DisplayVersion -eq $Version) 'Failed to restore installed version.'
    Assert-Condition ((Get-Item 'HKLM:\Software\Classes\.scribnote').GetValue('') -eq 'AnotherApplication.Note') 'Rollback changed another file handler.'
    Assert-DataPreserved
}
foreach ($fault in @('cancel','failure')) {
    Invoke-Setup $recoveryInstaller "/RecoveryTestFault=$fault /TASKS=`"desktopicon,fileassociations`"" $false
    Assert-ProgramRestored
}
Invoke-Setup $recoveryInstaller '/RecoveryTestFault=crash' $false
Assert-Condition (Test-Path "$env:ProgramData/Scriblucent/InstallerRecovery/state.ini") 'Interrupted setup did not retain its recovery journal.'
Invoke-Setup $recoveryInstaller '/RecoveryTestFault=after-recovery' $false
Assert-ProgramRestored
Assert-Condition (!(Test-Path "$env:ProgramData/Scriblucent/InstallerRecovery")) 'Recovered setup retained its backup.'
Remove-Item -LiteralPath $sentinel

& (Join-Path $PSScriptRoot 'Test-StandardUser.ps1') -InstallationDirectory $destination -OutputDirectory (Join-Path $logs 'standard-user')
Assert-DataPreserved
Invoke-Setup "$destination/unins000.exe"
Assert-Condition (!(Test-Path $startMenu)) 'Uninstall retained its Start menu shortcut.'
Assert-Condition ((Get-Item 'HKLM:\Software\Classes\.scribnote').GetValue('') -eq 'AnotherApplication.Note') 'Uninstall removed another application registration.'
Assert-DataPreserved

# Update the published beta.4 in place, as people will: its choices stay and none of its files are left over.
$beta4 = Join-Path $logs 'beta4'
& gh release download v1.0.0-beta.4 --repo ncyxie/Scriblucent --pattern "*-win-$Architecture-Setup.exe" --dir $beta4
if ($LASTEXITCODE -ne 0) { throw 'Could not download beta.4.' }
Invoke-Setup (Get-ChildItem $beta4 -Filter '*-Setup.exe').FullName '/TASKS="desktopicon,fileassociations"'
Invoke-Setup $installer
Assert-Condition ((Get-ItemProperty $uninstallKey).DisplayVersion -eq $Version) 'The update from beta.4 did not register its version.'
Assert-Condition ((Test-Path $desktop) -and (Test-Path 'HKLM:\Software\Classes\Scriblucent.Note')) 'The update from beta.4 lost the chosen shortcut or file types.'
$shipped = @(Get-Content "$destination/InstallManifest.sha256" -Encoding utf8 | ForEach-Object { $_.Substring(65) })
$left = @(Get-ChildItem $destination -Recurse -File | ForEach-Object { $_.FullName.Substring($destination.Length + 1) } |
    Where-Object { $_ -notin $shipped -and $_ -notmatch '^(unins\d{3}\.(exe|dat|msg)|InstallManifest\.sha256)$' })
Assert-Condition ($left.Count -eq 0) "Files of beta.4 were left behind: $($left -join ', ')"
Assert-DataPreserved
Invoke-Setup "$destination/unins000.exe"
Assert-DataPreserved

# Convert the actual beta.2 and the pinned previous beta.3 per-user installer.
$previous = Join-Path $logs 'previous'
New-Item -ItemType Directory -Path $previous | Out-Null
& gh release download v1.0.0-beta.2 --repo ncyxie/Scriblucent --pattern "*-win-$Architecture-Setup.exe*" --dir $previous
if ($LASTEXITCODE -ne 0) { throw 'Could not download the published upgrade baseline.' }
$oldInstaller = (Get-ChildItem $previous -Filter '*-Setup.exe').FullName
$expected = ([IO.File]::ReadAllText("$oldInstaller.sha256")).Split(' ')[0]
Assert-Condition ((Get-FileHash $oldInstaller -Algorithm SHA256).Hash.ToLowerInvariant() -eq $expected) 'Baseline checksum failed.'
$legacyBeta3 = (Get-ChildItem "artifacts/installers/$Version/win-$Architecture/legacy-tests" -Filter '*-Setup.exe').FullName
$legacyKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{2768A225-1F0D-43A6-9AF9-C6A8F8CAAA72}_is1'
$legacyIndex = 0
foreach ($baseline in @($oldInstaller, $legacyBeta3)) {
    $legacyIndex++
    $legacyDestination = Join-Path $env:LOCALAPPDATA "Programs/Scriblucent legacy Žinių biblioteka $legacyIndex"
    Invoke-Setup $baseline "/DIR=`"$legacyDestination`" /TASKS=`"desktopicon,fileassociations`""
    Assert-Condition (Test-Path $legacyKey) 'Legacy fixture did not create a per-user installation.'
    Invoke-Setup $installer '/LANG=lithuanian'
    Assert-Condition ((Get-ItemProperty $uninstallKey).InstallLocation.TrimEnd('\') -eq $destination.TrimEnd('\')) 'Conversion did not use Program Files.'
    Assert-Condition (!(Test-Path $legacyKey)) 'Conversion retained the per-user uninstall registration.'
    Wait-For { !(Test-Path "$legacyDestination/Scriblucent.exe") } 'legacy binary removal'
    Assert-Condition (!(Test-Path (Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Scriblucent.lnk'))) 'Conversion retained the personal desktop shortcut.'
    Assert-Condition (Test-Path $desktop) 'Conversion did not preserve the selected desktop shortcut option.'
    foreach ($type in @('Note','Flashcards','MindMap','Quiz')) {
        Assert-Condition (!(Test-Path "HKCU:\Software\Classes\Scriblucent.$type")) 'Conversion retained a per-user file handler.'
    }
    Assert-DataPreserved
    Invoke-Setup "$destination/unins000.exe"
    Assert-DataPreserved
}
Write-Host 'Passed: all-users install, native CPU loading, shell imports, instance handoff, running-app guards, reinstall, update from beta.4, rollback, interrupted-upgrade recovery, per-user conversion, downgrade rejection, optional integrations, and user-data preservation.'
Write-Host 'These are hosted-runner checks, not a clean-Windows virtual machine certification.'
