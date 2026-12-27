; Windows Setup (.exe) for rvt-mcp. Build it with scripts/package-windows-setup.ps1.
;
; The wizard is a front end for the files of the client setup ZIP: install.ps1
; does every install step and uninstall-all.ps1 every removal step
; (BW-INSTALL-001). Inno Setup itself owns only {app} (the removal scripts and
; its uninstaller) and the Installed apps entry, so deleting the downloaded
; .exe never removes the way to uninstall.

#ifndef Stage
  #error Build with scripts/package-windows-setup.ps1
#endif
#if Ver < EncodeVer(6, 5, 2)
  #error Inno Setup 6.5.2 or later is needed for the .png images
#endif
#define Product "rvt-mcp"
#define Repo "https://github.com/bimwright/rvt-mcp"

[Setup]
AppId={#AppId}
AppName={#Product}
AppVersion={#Version}
AppVerName={#Product} {#Version}
AppPublisher=BIMwright
AppPublisherURL=https://bimwright.dev
AppSupportURL={#Repo}/issues
VersionInfoVersion={#NumericVersion}
VersionInfoProductTextVersion={#Version}
; Same root as install.ps1, which reads LOCALAPPDATA.
DefaultDirName={code:GetSetupDir}
UsePreviousAppDir=no
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=no
AlwaysShowDirOnReadyPage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
; Never close or restart the user's programs.
CloseApplications=no
RestartApplications=no
UninstallDisplayName={#Product} (Revit MCP gateway)
UninstallDisplayIcon={app}\rvt-mcp.ico
SetupLogging=yes
UninstallLogging=yes
WizardStyle=modern
WizardImageFile=welcome.png
WizardSmallImageFile=rvt-mcp.png
SetupIconFile=rvt-mcp.ico
Compression=lzma2/max
SolidCompression=yes
OutputDir={#OutputDir}
OutputBaseFilename={#OutputName}

[Files]
Source: "{#Stage}\*"; DestDir: "{tmp}\payload"; Flags: dontcopy recursesubdirs createallsubdirs
Source: "setup-bridge.ps1"; Flags: dontcopy
Source: "{#Stage}\install.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Stage}\install-contract.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Stage}\uninstall-all.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "setup-bridge.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "rvt-mcp.ico"; DestDir: "{app}"; Flags: ignoreversion

[UninstallDelete]
; Empty only after "delete my data as well", or when there was no data.
Type: dirifempty; Name: "{app}"
Type: dirifempty; Name: "{app}\.."

[Messages]
WelcomeLabel1=Connect your AI app to Revit
WelcomeLabel2=This installs [name/ver] for your Windows account. It needs no administrator rights.%n%nSave your work and close Revit before you continue. AI apps can stay open; restart them afterwards.%n%nNext, Setup checks which Revit versions and AI apps this PC has. Nothing changes until you click Install.%n%nPrivacy: rvt-mcp runs locally with no telemetry. It checks GitHub for updates unless disabled (BIMWRIGHT_DISABLE_UPDATE_CHECK=1 or disableUpdateCheck in rvtmcp.config.json). Model data shared with AI depends on the AI app you connect.
ReadyLabel1=Check the plan below. Nothing has changed on this PC yet.
ConfirmUninstall=Remove %1?%n%nThis removes the add-in from every Revit version, the server, and the rvt-mcp entry in your AI apps. Close Revit first.
; Also shown after "Leave them and finish", so it does not claim that everything is gone.
UninstalledAll=The uninstaller has finished. Restart the AI apps that used rvt-mcp.

[Code]
var
  YearsPage, ClientsPage: TInputOptionWizardPage;
  BusyPage: TOutputMarqueeProgressWizardPage;
  Years, Clients, ClientNames: TArrayOfString;
  Facts: String;
  Counter: Integer;
  Extracted, DesktopFound: Boolean;

function GetSetupDir(Param: String): String;
begin
  Result := GetEnv('LOCALAPPDATA');
  if Result = '' then
    Result := ExpandConstant('{localappdata}');
  Result := Result + '\Bimwright\rvt-mcp\setup';
end;

{ --- setup-bridge.ps1 ------------------------------------------------------ }

function Fact(const Section, Key: String): String;
begin
  Result := GetIniString(Section, Key, '', Facts);
end;

function FactCount(const Section: String): Integer;
begin
  Result := StrToIntDef(Fact(Section, 'count'), 0);
end;

function FactList(const Section, Key: String): String;
var
  I: Integer;
begin
  Result := '';
  for I := 0 to FactCount(Section) - 1 do
    Result := Result + '- ' + Fact(Section, Key + IntToStr(I)) + #13#10;
end;

{ Returns the exit code of install.ps1 / uninstall-all.ps1; 1 when PowerShell gave no result. }
function RunBridge(const Bridge, Engine, Action, Extra: String): Integer;
var
  Args: String;
begin
  Counter := Counter + 1;
  Facts := ExpandConstant('{tmp}\answer-') + IntToStr(Counter) + '.ini';
  Args := '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + Bridge + '"' +
    ' -Action ' + Action + ' -Engine "' + Engine + '" -Answer "' + Facts + '"' + Extra;
  Log('Engine: ' + Args);
  if not ExecAndLogOutput(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Args,
      ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, Result, nil) or not FileExists(Facts) then
    Result := 1;
  Log('Engine result: ' + IntToStr(Result) + ' ' + Fact('result', 'outcome'));
end;

function ErrorText(Code: Integer): String;
begin
  Result := Fact('result', 'message');
  if Result = '' then
    Result := 'Windows PowerShell did not finish the step. A security policy may block it.';
  case Code of
    20: Result := 'This Setup file is damaged. Download it again.' + #13#10#13#10 + Result;
    50: Result := 'The installation failed, and Setup put everything back as it was.' + #13#10#13#10 + Result;
    60: Result := 'The installation failed, and Setup could not put everything back.' + #13#10#13#10 + Result;
  end;
  Result := Result + #13#10#13#10 + 'Log: ' + ExpandConstant('{log}');
end;

{ --- install --------------------------------------------------------------- }

function RunInstaller(const Action, Extra, Status: String): Integer;
begin
  BusyPage.SetText(Status, '');
  BusyPage.Show;
  try
    if not Extracted then begin
      ExtractTemporaryFile('setup-bridge.ps1');
      ExtractTemporaryFiles('{tmp}\payload\*');
      Extracted := True;
    end;
    Result := RunBridge(ExpandConstant('{tmp}\setup-bridge.ps1'), ExpandConstant('{tmp}\payload'), Action, Extra);
  finally
    BusyPage.Hide;
  end;
end;

function Ticked(Page: TInputOptionWizardPage; const Ids: TArrayOfString; OnlyEnabled: Boolean): String;
var
  I: Integer;
begin
  Result := '';
  for I := 0 to GetArrayLength(Ids) - 1 do
    if Page.Values[I] and (Page.CheckListBox.ItemEnabled[I] or not OnlyEnabled) then begin
      if Result <> '' then
        Result := Result + ',';
      Result := Result + Ids[I];
    end;
end;

{ /YEARS= and /CLIENTS= make the choices of a silent install. }
function ChosenYears: String;
begin
  Result := Ticked(YearsPage, Years, False);
end;

function ChosenClients: String;
begin
  if WizardSilent then
    Result := ExpandConstant('{param:CLIENTS}')
  else
    Result := Ticked(ClientsPage, Clients, True);
end;

function Choices: String;
begin
  Result := ' -Years "' + ChosenYears + '"';
  if ChosenClients <> '' then
    Result := Result + ' -Client "' + ChosenClients + '"';
end;

{ The intro above a list can take more than one line; the list gets the rest of the page. }
procedure SetIntro(Page: TInputOptionWizardPage; const Text: String);
begin
  Page.SubCaptionLabel.Caption := Text;
  WizardForm.AdjustLabelHeight(Page.SubCaptionLabel);
  Page.CheckListBox.Top := Page.SubCaptionLabel.Top + Page.SubCaptionLabel.Height + ScaleY(8);
  Page.CheckListBox.Height := Page.SurfaceHeight - Page.CheckListBox.Top;
end;

procedure FillYears;
var
  I: Integer;
  Action, Text: String;
begin
  YearsPage.CheckListBox.Items.Clear;
  SetArrayLength(Years, FactCount('years'));
  for I := 0 to GetArrayLength(Years) - 1 do begin
    Years[I] := Fact('years', 'year' + IntToStr(I));
    Action := Fact('years', 'action' + IntToStr(I));
    Text := 'Revit ' + Years[I];
    if (Action = 'updated') or (Action = 'refreshed') or (Action = 'unchanged') then
      Text := Text + '  (has rvt-mcp; tick to update)'
    else if Action = 'dropped' then
      Text := Text + '  (not in this release, stays as it is)'
    else if Action = 'blocked' then
      Text := Text + '  (not in this release)';
    YearsPage.Add(Text);
    { A blocked year was asked for with /YEARS=; left ticked, install.ps1 refuses it by name. }
    YearsPage.Values[I] := (Action <> 'dropped') and (Action <> 'unchanged');
    YearsPage.CheckListBox.ItemEnabled[I] := Action <> 'dropped';
  end;
  if GetArrayLength(Years) = 0 then
    SetIntro(YearsPage, 'Setup found no Revit 2022-2027 on this PC. Install Revit, then click Back and Next to check again.')
  else
    SetIntro(YearsPage, 'Choose where to add or update rvt-mcp, then click Next. A version you leave unticked stays as it is.');
end;

procedure FillClients;
var
  I, N: Integer;
  Id, State, Text: String;
begin
  ClientsPage.CheckListBox.Items.Clear;
  SetArrayLength(Clients, 0);
  SetArrayLength(ClientNames, 0);
  DesktopFound := False;
  for I := 0 to FactCount('clients') - 1 do begin
    Id := Fact('clients', 'id' + IntToStr(I));
    State := Fact('clients', 'state' + IntToStr(I));
    if Id = 'claude-desktop' then begin
      DesktopFound := True;
      continue;
    end;
    N := GetArrayLength(Clients);
    SetArrayLength(Clients, N + 1);
    Clients[N] := Id;
    Text := Fact('clients', 'name' + IntToStr(I));
    SetArrayLength(ClientNames, N + 1);
    ClientNames[N] := Text;
    if State = 'connected' then
      Text := Text + '  (already connected)'
    else if State = 'old' then
      Text := Text + '  (starts an older rvt-mcp; tick to update)'
    else if State = 'link' then
      Text := Text + '  (you finish this one with a link on the last page)'
    else if State = 'custom' then
      Text := Text + '  (has its own rvt-mcp setting; Setup leaves it as it is)'
    else if State = 'unusable' then
      Text := Text + '  (' + Fact('clients', 'reason' + IntToStr(I)) + ')';
    ClientsPage.Add(Text);
    ClientsPage.Values[N] := State = 'connected';
    ClientsPage.CheckListBox.ItemEnabled[N] := (State = 'new') or (State = 'old') or (State = 'link');
  end;
  if GetArrayLength(Clients) = 0 then
    Text := 'Setup found no AI app it can connect. You can connect one later.'
  else
    Text := 'Tick the apps to connect. Setup backs up their settings file and adds one entry to it. You can also do this later.';
  if DesktopFound then
    Text := Text + #13#10 + 'Claude Desktop uses its own extension file; the last page links to it.';
  SetIntro(ClientsPage, Text);
end;

procedure InitializeWizard;
begin
  YearsPage := CreateInputOptionPage(wpWelcome, 'Revit versions', 'Setup checked this PC for Revit 2022-2027.', ' ', False, True);
  ClientsPage := CreateInputOptionPage(YearsPage.ID, 'AI apps', 'Choose which AI apps may start rvt-mcp.', ' ', False, True);
  BusyPage := CreateOutputMarqueeProgressPage('Please wait', 'This can take a minute.');
end;

function CheckPc: Boolean;
var
  Code: Integer;
  Extra: String;
begin
  Extra := ExpandConstant('{param:YEARS}');
  if Extra <> '' then
    Extra := ' -Years "' + Extra + '"';
  Code := RunInstaller('Inspect', Extra, 'Checking this PC...');
  Result := Code = 0;
  if Result then begin
    FillYears;
    FillClients;
  end else
    SuppressibleMsgBox(ErrorText(Code), mbError, MB_OK, IDOK);
end;

{ The same checks as the install, without changes: a problem shows here instead of after Install. }
function PreviewPlan: Boolean;
var
  Code: Integer;
begin
  Code := RunInstaller('Preview', Choices, 'Checking the plan...');
  Result := Code = 0;
  if not Result then
    SuppressibleMsgBox(ErrorText(Code), mbError, MB_OK, IDOK);
end;

function InstallNow: Boolean;
var
  Code: Integer;
begin
  repeat
    Code := RunInstaller('Install', Choices, 'Installing rvt-mcp {#Version}...');
    { 40: installed, but an AI app could not be connected; the last page names it. }
    Result := (Code = 0) or (Code = 40);
    if Code <> 10 then
      break;
  until SuppressibleMsgBox('Revit is running. Save your work, close every Revit window, then click Retry.',
    mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY;
  if not Result and (Code <> 10) then
    SuppressibleMsgBox(ErrorText(Code), mbError, MB_OK, IDOK);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID = wpWelcome then
    Result := CheckPc
  else if (CurPageID = YearsPage.ID) and (ChosenYears = '') then begin
    SuppressibleMsgBox('Tick at least one Revit version.', mbError, MB_OK, IDOK);
    Result := False;
  end else if CurPageID = ClientsPage.ID then
    Result := PreviewPlan
  else if CurPageID = wpReady then
    Result := InstallNow;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo,
  MemoGroupInfo, MemoTasksInfo: String): String;
var
  I: Integer;
  Text: String;
begin
  if Fact('result', 'running') = '1' then
    Result := 'Revit is running. Close it before you click Install.' + NewLine + NewLine;
  Text := FactList('warnings', 'text');
  if Text <> '' then
    Result := Result + 'Please note:' + NewLine + Text + NewLine;
  Text := Fact('result', 'installed');
  if Text <> '' then
    Result := Result + 'Update rvt-mcp ' + Text + ' to {#Version}' + NewLine
  else
    Result := Result + 'Install rvt-mcp {#Version}' + NewLine;
  Result := Result + NewLine + 'Revit add-in:' + NewLine;
  { From the preview, so the page shows what install.ps1 will do with each version. }
  for I := 0 to FactCount('years') - 1 do begin
    Text := Fact('years', 'action' + IntToStr(I));
    Result := Result + Space + 'Revit ' + Fact('years', 'year' + IntToStr(I));
    if Text = 'unchanged' then
      Result := Result + ' (stays as it is)'
    else if Text = 'dropped' then
      Result := Result + ' (will be removed)';
    Result := Result + NewLine;
  end;
  Result := Result + NewLine + 'Server:' + NewLine + Space + Fact('result', 'server') + NewLine;
  Result := Result + NewLine + 'AI apps to connect:' + NewLine;
  Text := '';
  for I := 0 to GetArrayLength(Clients) - 1 do
    if ClientsPage.Values[I] and ClientsPage.CheckListBox.ItemEnabled[I] then
      Text := Text + Space + ClientNames[I] + NewLine;
  if Text = '' then
    Text := Space + 'None; no AI app setting changes' + NewLine;
  Result := Result + Text + NewLine + 'Your rvt-mcp settings and history are kept.';
end;

procedure OpenLink(Sender: TObject);
var
  Code: Integer;
begin
  ShellExecAsOriginalUser('open', TNewStaticText(Sender).Hint, '', '', SW_SHOWNORMAL, ewNoWait, Code);
end;

procedure AddLink(const Text, Url: String; var Top: Integer);
var
  Link: TNewStaticText;
begin
  Link := TNewStaticText.Create(WizardForm);
  Link.Parent := WizardForm.FinishedPage;
  Link.Left := WizardForm.FinishedLabel.Left;
  Link.Top := Top;
  Link.Caption := Text;
  Link.Hint := Url;
  Link.Cursor := crHand;
  Link.Font.Style := [fsUnderline];
  Link.Font.Color := $00A8500B;
  Link.OnClick := @OpenLink;
  Top := Top + Link.Height + ScaleY(8);
end;

procedure CurPageChanged(CurPageID: Integer);
var
  I, Top: Integer;
  Text, Notes, Link: String;
begin
  if CurPageID <> wpFinished then
    exit;
  { "Installed" is all Setup can vouch for; the steps below are what is left. }
  WizardForm.FinishedHeadingLabel.Caption := 'rvt-mcp {#Version} is installed';
  Text := '';
  for I := 0 to FactCount('clients') - 1 do
    if Fact('clients', 'action' + IntToStr(I)) = 'failed' then
      Text := Text + '- ' + Fact('clients', 'name' + IntToStr(I)) + ': ' + Fact('clients', 'reason' + IntToStr(I)) + #13#10;
  if Text <> '' then
    Text := 'These AI apps could not be connected:' + #13#10 + Text + #13#10;
  Text := Text + 'What is left to do:' + #13#10 + FactList('steps', 'text');
  Notes := FactList('warnings', 'text');
  if Notes <> '' then
    Text := Text + #13#10 + 'Please note:' + #13#10 + Notes;
  WizardForm.FinishedLabel.Caption := Text;
  WizardForm.FinishedLabel.AutoSize := True;
  WizardForm.AdjustLabelHeight(WizardForm.FinishedLabel);
  Top := WizardForm.FinishedLabel.Top + WizardForm.FinishedLabel.Height + ScaleY(8);
  for I := 0 to FactCount('clients') - 1 do begin
    Link := Fact('clients', 'link' + IntToStr(I));
    if Link <> '' then
      AddLink('Finish connecting ' + Fact('clients', 'name' + IntToStr(I)), Link, Top);
  end;
  AddLink('How to connect an AI app', '{#Repo}/blob/master/docs/mcp-client-wiring.md', Top);
  AddLink('Privacy and local data notice', '{#Repo}/blob/master/PRIVACY.md', Top);
  if DesktopFound then
    AddLink('Claude Desktop extension (.mcpb) for this version', '{#Repo}/releases/tag/v{#Version}', Top);
end;

{ --- uninstall ------------------------------------------------------------- }

function HasParam(const Name: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Name) = 0 then
      Result := True;
end;

function AskDeleteData: Boolean;
begin
  if UninstallSilent then begin
    Result := HasParam('/PURGE');
    exit;
  end;
  Result := False;
  case TaskDialogMsgBox('Keep your rvt-mcp settings and history?',
    'Keep them if you may install rvt-mcp again. They include your settings, change history, reports and baked tools.',
    mbConfirmation, MB_YESNOCANCEL, ['Keep them', 'Delete them as well'], 0) of
    IDNO:
      if MsgBox('Delete your rvt-mcp settings, change history, reports and baked tools for good? Your Revit models are not touched.',
          mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        Result := True
      else
        Abort;
    IDCANCEL:
      Abort;
  end;
end;

procedure RemoveProduct;
var
  Name, Engine, Extra, Kept: String;
  Names: TArrayOfString;
  Code, I: Integer;
begin
  if AskDeleteData then
    Extra := ' -Purge';
  { Run from a copy: Windows cannot delete a folder that a script runs in. }
  Engine := ExpandConstant('{tmp}\engine');
  ForceDirectories(Engine);
  Names := ['install.ps1', 'install-contract.ps1', 'uninstall-all.ps1', 'setup-bridge.ps1'];
  for I := 0 to GetArrayLength(Names) - 1 do begin
    Name := Names[I];
    if not CopyFile(ExpandConstant('{app}\') + Name, Engine + '\' + Name, False) then
      RaiseException('Cannot read ' + ExpandConstant('{app}\') + Name + '. Run the rvt-mcp Setup again, then uninstall.');
  end;
  while True do begin
    Code := RunBridge(Engine + '\setup-bridge.ps1', Engine, 'Uninstall', Extra);
    if Code = 0 then
      exit;
    if Code = 10 then begin
      if SuppressibleMsgBox('Revit is running. Save your work, close every Revit window, then click Retry.' + #13#10#13#10 +
          'Nothing has been removed yet.', mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
        Abort;
    end else if Code = 40 then begin
      Kept := FactList('kept', 'text');
      if Kept = '' then
        Kept := Fact('result', 'message') + #13#10 + 'Log: ' + ExpandConstant('{log}');
      case SuppressibleTaskDialogMsgBox('Some parts could not be removed',
        'Close the programs that use them, such as your AI apps, then click Try again.' + #13#10#13#10 + Kept,
        mbError, MB_YESNOCANCEL, ['Try again', 'Leave them and finish' + #13#10 +
        'They stay on this PC, and rvt-mcp is no longer listed in Installed apps.'], 0, IDCANCEL) of
        IDNO: exit;
        IDCANCEL: Abort;
      end;
    end else if SuppressibleMsgBox(ErrorText(Code), mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
      Abort;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    RemoveProduct;
end;
