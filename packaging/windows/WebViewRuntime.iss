const
  WebViewRuntimeKey = 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';

#ifdef RecoveryTests
var RuntimeTestInstalled, RuntimeTestInvoked: Boolean;
#endif

function HasMachineWebViewRuntime(): Boolean;
var Version: String;
begin
#ifdef RecoveryTests
  if ExpandConstant('{param:RuntimeTest|}') <> '' then begin
    Result := (ExpandConstant('{param:RuntimeTest}') = 'present') or RuntimeTestInstalled;
    exit;
  end;
#endif
  Result := RegQueryStringValue(HKLM32, WebViewRuntimeKey, 'pv', Version) and
    (Version <> '') and (Version <> '0.0.0.0');
end;

function EnsureWebViewRuntime(): String;
var Code: Integer;
begin
  Result := '';
#ifdef RecoveryTests
  { Recovery fixtures never install or remove shared machine dependencies. }
  if ExpandConstant('{param:RuntimeTest|}') = '' then exit;
#endif
  if HasMachineWebViewRuntime() then exit;
#ifdef RecoveryTests
  RuntimeTestInvoked := True;
  Code := StrToIntDef(ExpandConstant('{param:RuntimeTestExit|0}'), 1);
  RuntimeTestInstalled := (Code = 0) and (ExpandConstant('{param:RuntimeTestVerify|yes}') = 'yes');
#else
  WizardForm.StatusLabel.Caption := CustomMessage('WebViewRuntimeInstalling');
  ExtractTemporaryFile('MicrosoftEdgeWebview2Setup.exe');
  if not Exec(ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe'), '/silent /install', '', SW_HIDE, ewWaitUntilTerminated, Code) then begin
    Result := CustomMessage('WebViewRuntimeFailed'); exit;
  end;
#endif
  if (Code <> 0) or not HasMachineWebViewRuntime() then Result := CustomMessage('WebViewRuntimeFailed');
end;
