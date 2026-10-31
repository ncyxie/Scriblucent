[CmdletBinding()]
param([Parameter(Mandatory)][string]$CompilerPath, [Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$output = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $output -Force | Out-Null
$include = Join-Path $PSScriptRoot 'WebViewRuntime.iss'
$source = @'
#define RecoveryTests
[Setup]
AppName=Runtime prerequisite check
AppVersion=1
DefaultDirName={tmp}\Scriblucent-runtime-check
CreateAppDir=no
Uninstallable=no
PrivilegesRequired=lowest
OutputBaseFilename=RuntimeTest
[CustomMessages]
WebViewRuntimeFailed=Runtime installation failed
[Code]
#include "RUNTIME_INCLUDE"
function InitializeSetup(): Boolean;
var Error: String; ExpectedFailure, ExpectedInvocation: Boolean;
begin
  Result := False;
  Error := EnsureWebViewRuntime();
  ExpectedFailure := ExpandConstant('{param:ExpectFailure|no}') = 'yes';
  ExpectedInvocation := ExpandConstant('{param:RuntimeTest}') <> 'present';
  if ((Error <> '') = ExpectedFailure) and (RuntimeTestInvoked = ExpectedInvocation) then
    SaveStringToFile(ExpandConstant('{param:ResultFile}'), 'passed', False);
end;
'@
$source = $source.Replace('RUNTIME_INCLUDE', $include)
$script = Join-Path $output 'RuntimeTest.iss'
[IO.File]::WriteAllText($script, $source, [Text.UTF8Encoding]::new($true))
& $CompilerPath '/Q' "/O$output" $script
if ($LASTEXITCODE -ne 0) { throw 'Runtime prerequisite fixture failed to compile.' }
$cases = @(
    @{name='present'; scenario='present'; code=0; verify='yes'; failure='no'},
    @{name='missing'; scenario='missing'; code=0; verify='yes'; failure='no'},
    @{name='failed'; scenario='missing'; code=1; verify='yes'; failure='yes'},
    @{name='not-detected'; scenario='missing'; code=0; verify='no'; failure='yes'}
)
foreach ($case in $cases) {
    $resultFile = Join-Path $output ($case.name + '.txt')
    if (Test-Path -LiteralPath $resultFile) { Remove-Item -LiteralPath $resultFile }
    $arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RuntimeTest=$($case.scenario) /RuntimeTestExit=$($case.code) /RuntimeTestVerify=$($case.verify) /ExpectFailure=$($case.failure) /ResultFile=`"$resultFile`""
    $process = Start-Process -FilePath (Join-Path $output 'RuntimeTest.exe') -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
    if (!(Test-Path -LiteralPath $resultFile) -or [IO.File]::ReadAllText($resultFile) -cne 'passed') { throw "Runtime prerequisite case failed: $($case.name) (exit $($process.ExitCode))" }
}
Write-Host 'Passed runtime prerequisite checks: existing runtime, installation, installer failure, and post-install detection failure. Shared runtimes were not changed.'
