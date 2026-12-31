#ifndef AppRoot
  #error AppRoot must point to the prepared ArtemisOS 2 application.
#endif
#ifndef PayloadRoot
  #error PayloadRoot must point to the extracted Android 17 preview payload.
#endif
#ifndef PreviewAppId
  #define PreviewAppId "ArtemisOS2-Release"
#endif
#ifndef PreviewName
  #define PreviewName "ArtemisOS 2"
#endif
#ifndef PreviewDefaultDir
  #define PreviewDefaultDir "ArtemisOS2"
#endif
#ifdef PreviewFixture
  #define PreviewDesktop "{app}\fixture-desktop"
  #define PreviewGroup "{app}\fixture-menu"
#else
  #define PreviewDesktop "{userdesktop}"
  #define PreviewGroup "{group}"
#endif
#define WorkspaceName "ArtemisOS 17 多开工作台"
#define PreviewVersion ReadIni(AddBackslash(AppRoot) + "version.ini", "ArtemisOS-20-Preview", "Version", "")
#if PreviewVersion == ""
  #error The application root must contain a preview version.ini.
#endif
#define ImageDir "sdk\system-images\android-37.0\google_apis\x86_64"

[Setup]
AppId={#PreviewAppId}
SetupMutex=ArtemisOS.Setup.{#PreviewAppId}
AppName={#PreviewName}
AppVersion={#PreviewVersion}
AppPublisher=ArtemisOS
DefaultDirName={localappdata}\Programs\{#PreviewDefaultDir}
DefaultGroupName={#PreviewName}
UsePreviousAppDir=yes
AppendDefaultDirName=no
DisableDirPage=no
DisableProgramGroupPage=yes
DisableWelcomePage=yes
DisableReadyPage=yes
DisableStartupPrompt=yes
DirExistsWarning=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.17134
SetupIconFile=desktop\frontend\assets\ArtemisOS17.ico
UninstallDisplayIcon={app}\ArtemisOS.exe
UninstallLogMode=append
OutputDir=dist
#ifdef InstallerRevision
OutputBaseFilename=ArtemisOS-Offline-Installer-{#PreviewVersion}-{#InstallerRevision}
#else
OutputBaseFilename=ArtemisOS-Offline-Installer-{#PreviewVersion}
#endif
Compression=lzma2/fast
#ifdef IndexedPayload
SolidCompression=no
#else
SolidCompression=yes
#ifdef FastStart
; Keep the wizard small. Inno still verifies each file against the metadata in Setup.
DiskSpanning=yes
DiskSliceSize=max
SlicesPerDisk=1
#endif
#endif
WizardStyle=modern
CloseApplications=no
RestartApplications=no

[Languages]
Name: "chinesesimp"; MessagesFile: "ChineseSimplified.isl"

[Files]
#ifdef IndexedPayload
Source: "{#FileWorker}"; DestDir: "{tmp}"; DestName: "artemis-files.exe"; Flags: dontcopy
#include IndexedRemoval
#else
Source: "{#PayloadRoot}\preview\emulator\*"; DestDir: "{app}\preview\emulator"; Excludes: ".artemis-preview-payload"; Flags: ignoreversion recursesubdirs createallsubdirs
#ifdef EmbeddedEngine
Source: "{#PayloadRoot}\preview\engine\*"; DestDir: "{app}\preview\engine"; Flags: ignoreversion recursesubdirs createallsubdirs
#endif
Source: "{#PayloadRoot}\sdk\platform-tools\*"; DestDir: "{app}\sdk\platform-tools"; Excludes: ".artemis-preview-payload"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadRoot}\{#ImageDir}\*"; DestDir: "{app}\{#ImageDir}"; Excludes: ".artemis-preview-payload"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadRoot}\licenses\Android-SDK-License.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "{#PayloadRoot}\licenses\Android-Emulator-Preview-License.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "{#AppRoot}\update\frontend\*"; DestDir: "{app}\update\frontend"; Excludes: "*.pdb,\guest\Gallery.apk"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#AppRoot}\update\core.ps1"; DestDir: "{app}\update"; Flags: ignoreversion
Source: "{#AppRoot}\update\apply.ps1"; DestDir: "{app}\update"; Flags: ignoreversion
Source: "{#AppRoot}\update\recovery.ps1"; DestDir: "{app}\update"; Flags: ignoreversion
Source: "{#AppRoot}\update\windows-update.ps1"; DestDir: "{app}\update"; Flags: ignoreversion
Source: "{#AppRoot}\update\Check-Update.cmd"; DestDir: "{app}\update"; Flags: ignoreversion
Source: "{#AppRoot}\update\trusted-key.xml"; DestDir: "{app}\update"; Flags: ignoreversion
Source: "{#AppRoot}\update\server.txt"; DestDir: "{app}\update"; Flags: ignoreversion
#ifdef GuestUpdate
Source: "{#AppRoot}\update\bridge.ps1"; DestDir: "{app}\update"; Flags: ignoreversion
Source: "{#AppRoot}\update\ArtemisUpdate.apk"; DestDir: "{app}\update"; Flags: ignoreversion
#endif
#ifdef GalleryApk
Source: "{#GalleryApk}"; DestDir: "{app}\update\frontend\guest"; DestName: "Gallery.apk"; Flags: ignoreversion
#endif
Source: "{#AppRoot}\ArtemisOS.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#AppRoot}\version.ini"; DestDir: "{app}"; Flags: ignoreversion
#endif

[Icons]
Name: "{#PreviewGroup}\{#PreviewName}"; Filename: "{app}\ArtemisOS.exe"; WorkingDir: "{app}"
Name: "{#PreviewGroup}\{#PreviewName} 设置"; Filename: "{app}\ArtemisOS.exe"; Parameters: "--configure"; WorkingDir: "{app}"
Name: "{#PreviewGroup}\{#WorkspaceName}"; Filename: "{app}\ArtemisOS.exe"; Parameters: "--manager"; WorkingDir: "{app}"
#ifdef GpuiWizard
Name: "{#PreviewGroup}\{#PreviewName} 检查更新"; Filename: "{app}\ArtemisOS.exe"; Parameters: "--check-update"; WorkingDir: "{app}"
; Recovery stays available even if an interrupted update left a damaged UI.
Name: "{#PreviewGroup}\{#PreviewName} 恢复中断的更新"; Filename: "{app}\update\Check-Update.cmd"; WorkingDir: "{app}\update"; IconFilename: "{app}\ArtemisOS.exe"
#else
Name: "{#PreviewGroup}\{#PreviewName} 检查更新"; Filename: "{app}\update\Check-Update.cmd"; WorkingDir: "{app}\update"; IconFilename: "{app}\ArtemisOS.exe"
#endif
Name: "{#PreviewDesktop}\{#PreviewName}"; Filename: "{app}\ArtemisOS.exe"; WorkingDir: "{app}"
Name: "{#PreviewDesktop}\{#WorkspaceName}"; Filename: "{app}\ArtemisOS.exe"; Parameters: "--manager"; WorkingDir: "{app}"
#ifdef GpuiWizard
Name: "{#PreviewGroup}\卸载 ArtemisOS 17"; Filename: "{uninstallexe}"; Parameters: "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /ARTEMISUX=1"; WorkingDir: "{app}"
#endif

[Run]
Filename: "{app}\ArtemisOS.exe"; Parameters: "--manager"; WorkingDir: "{app}"; Description: "启动 {#WorkspaceName}"; Flags: nowait postinstall skipifsilent

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#PreviewAppId}_is1';
  UnsafePathMessage = '安装路径含有链接、重解析点或无法访问的文件。请选择可直接访问的安装目录。';
  RunningMessage = '请先停止所有实例，再退出多开工作台、旧版多开管理器和单机窗口。若仍有提示，请检查此安装目录下的 adb.exe 是否在使用中。';

var
  FrontendLock, UpdateLock: THandle;
  InstanceLocks: array[2..16] of THandle;
#ifdef IndexedPayload
  PendingFiles, FilesExtracted: Boolean;
#endif
#ifdef GpuiWizard
  LastPercent: Integer;
  RemovalUI: THandle;
  RemovalFolder: String;
  RemovalStarted, RemovalFinished: Boolean;
#endif

function GetPathAttributes(const Path: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';
function LastWindowsError: LongWord;
  external 'GetLastError@kernel32.dll stdcall';
function CreateSetupMutex(Security: Integer; Owner: Boolean; Name: String): THandle;
  external 'CreateMutexW@kernel32.dll stdcall';
function WaitForHandle(Handle: THandle; Timeout: LongWord): LongWord;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function ReleaseSetupMutex(Handle: THandle): Boolean;
  external 'ReleaseMutex@kernel32.dll stdcall';
function CloseSetupHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';
function OpenAdbProcess(Access: LongWord; Inherit: Boolean; Id: LongWord): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
#ifdef GpuiWizard
function SetupProcessId: LongWord;
  external 'GetCurrentProcessId@kernel32.dll stdcall';
#endif
function TerminateAdbProcess(Handle: THandle; ExitCode: LongWord): Boolean;
  external 'TerminateProcess@kernel32.dll stdcall';

function NormalizePath(const Path: String): String;
begin
  Result := RemoveBackslashUnlessRoot(ExpandFileName(Path));
end;

procedure RequireSafePath(const Path: String);
var Attributes, ErrorCode: LongWord;
begin
  Attributes := GetPathAttributes(Path);
  if Attributes = $FFFFFFFF then begin
    ErrorCode := LastWindowsError;
    if (ErrorCode <> 2) and (ErrorCode <> 3) then RaiseException(UnsafePathMessage);
  end else if (Attributes and FILE_ATTRIBUTE_REPARSE_POINT) <> 0 then
    RaiseException(UnsafePathMessage);
end;

function IsLegacyRoot(const Root: String): Boolean;
begin
  Result := (GetIniString('ArtemisOS', 'Version', '', AddBackslash(Root) + 'version.ini') <> '') or
    (FileExists(AddBackslash(Root) + 'launch.ps1') and
     FileExists(AddBackslash(Root) + 'sdk\emulator\emulator.exe'));
end;

function CheckDirectory(const Path: String; Recurse: Boolean): Boolean;
var Entry: TFindRec; Child: String;
begin
  Result := False;
  RequireSafePath(Path);
  if not FindFirst(AddBackslash(Path) + '*', Entry) then Exit;
  try
    repeat
      if (Entry.Name <> '.') and (Entry.Name <> '..') then begin
        Result := True;
        if Recurse then begin
          Child := AddBackslash(Path) + Entry.Name;
          if (Entry.Attributes and FILE_ATTRIBUTE_REPARSE_POINT) <> 0 then
            RaiseException(UnsafePathMessage);
          if (Entry.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
            CheckDirectory(Child, True);
        end;
      end;
    until not FindNext(Entry);
  finally
    FindClose(Entry);
  end;
end;

procedure CheckProgramPaths(const Root: String);
var Path, Parent: String;
begin
  Path := Root;
  while Path <> '' do begin
    RequireSafePath(Path);
    Parent := ExtractFileDir(Path);
    if CompareText(Parent, Path) = 0 then Break;
    Path := Parent;
  end;
  RequireSafePath(AddBackslash(Root) + 'ArtemisOS.exe');
  RequireSafePath(AddBackslash(Root) + 'version.ini');
  CheckDirectory(AddBackslash(Root) + 'preview', True);
  CheckDirectory(AddBackslash(Root) + 'sdk', True);
  CheckDirectory(AddBackslash(Root) + 'update', True);
  CheckDirectory(AddBackslash(Root) + 'licenses', True);
end;

procedure ValidateTarget(const Root: String);
var Path, Parent, Version, RegisteredRoot: String; Installed, Target: Int64;
begin
  Path := Root;
  while Path <> '' do begin
    RequireSafePath(Path);
    RequireSafePath(AddBackslash(Path) + 'version.ini');
    if IsLegacyRoot(Path) then RaiseException('请选择独立目录。ArtemisOS 2 无法安装到 ArtemisOS 1.x 目录中。');
    Parent := ExtractFileDir(Path);
    if CompareText(Parent, Path) = 0 then Break;
    Path := Parent;
  end;

  if RegQueryStringValue(HKCU64, UninstallKey, 'InstallLocation', RegisteredRoot) and
    (RegisteredRoot <> '') and DirExists(RegisteredRoot) and
    (CompareText(Root, NormalizePath(RegisteredRoot)) <> 0) then
    RaiseException('检测到已有 ArtemisOS 2 安装。请选择原安装目录：' + RegisteredRoot);

  Version := GetIniString('ArtemisOS-20-Preview', 'Version', '', AddBackslash(Root) + 'version.ini');
  if CheckDirectory(Root, False) then begin
    if (Copy(Version, 1, 2) <> '2.') or not StrToVersion(Version, Installed) then
      RaiseException('请选择空目录或已有的 ArtemisOS 2 目录。');
    if StrToVersion('{#PreviewVersion}', Target) and (ComparePackedVersion(Installed, Target) > 0) then
      RaiseException('安装包版本低于目录中的 ArtemisOS 版本。');
  end;

  CheckProgramPaths(Root);
end;

procedure AcquireLock(const Name, FailureMessage: String; var Handle: THandle);
var Status: LongWord;
begin
  Handle := CreateSetupMutex(0, False, Name);
  if Handle = 0 then RaiseException(FailureMessage);
  Status := WaitForHandle(Handle, 0);
  if (Status <> 0) and (Status <> $80) then begin
    CloseSetupHandle(Handle);
    Handle := 0;
    RaiseException(FailureMessage);
  end;
end;

procedure Unlock(var Handle: THandle);
begin
  if Handle = 0 then Exit;
  ReleaseSetupMutex(Handle);
  CloseSetupHandle(Handle);
  Handle := 0;
end;

function OwnsPreviewAdb(const Process: Variant; const AdbPath: String): Boolean;
var Command, Arguments, Executable: String; I: Integer;
begin
  Result := False;
  if VarIsNull(Process.ExecutablePath) or VarIsNull(Process.CommandLine) then Exit;
  if CompareText(String(Process.ExecutablePath), AdbPath) <> 0 then Exit;
  Command := Lowercase(Trim(String(Process.CommandLine)));
  Executable := '"' + Lowercase(AdbPath) + '" ';
  if Pos(Executable, Command) = 1 then
    Command := 'adb ' + Copy(Command, Length(Executable) + 1, Length(Command));
  Arguments := 'adb -l tcp:5043 fork-server server --reply-fd ';
  if Pos(Arguments, Command) <> 1 then
    Arguments := 'adb -l tcp:127.0.0.1:5043 fork-server server --reply-fd ';
  if Pos(Arguments, Command) <> 1 then Exit;
  Command := Copy(Command, Length(Arguments) + 1, Length(Command));
  if Command = '' then Exit;
  for I := 1 to Length(Command) do
    if (Command[I] < '0') or (Command[I] > '9') then Exit;
  Result := True;
end;

function FindPreviewAdb(const Service: Variant; const Root, AdbPath: String): LongWord;
var Processes, Process: Variant; I: Integer; Prefix: String;
begin
  Result := 0;
  Prefix := Lowercase(AddBackslash(Root));
  Processes := Service.ExecQuery('SELECT ProcessId, ExecutablePath, CommandLine FROM Win32_Process WHERE ' +
    'Name="ArtemisOS.exe" OR Name="ArtemisOS.Multi.exe" OR Name="ArtemisOS.Workspace.exe" OR ' +
    'Name="ArtemisFrontend.exe" OR Name="emulator.exe" OR ' +
    'Name="qemu-system-x86_64.exe" OR Name="qemu-system-x86_64-headless.exe" OR ' +
    'Name="scrcpy.exe" OR Name="adb.exe"');
  for I := 0 to Processes.Count - 1 do begin
    Process := Processes.ItemIndex(I);
    if not VarIsNull(Process.ExecutablePath) then
      if Pos(Prefix, Lowercase(String(Process.ExecutablePath))) = 1 then begin
        if (Result <> 0) or not OwnsPreviewAdb(Process, AdbPath) then
          RaiseException(RunningMessage);
        Result := Process.ProcessId;
      end;
  end;
end;

procedure RequireClosedProcesses(const Root: String);
var Locator, Service, Process: Variant; AdbPath: String; Id: LongWord; Handle: THandle;
begin
  Locator := CreateOleObject('WbemScripting.SWbemLocator');
  Service := Locator.ConnectServer('', 'root\CIMV2');
  AdbPath := AddBackslash(Root) + 'sdk\platform-tools\adb.exe';
  Id := FindPreviewAdb(Service, Root, AdbPath);
  if Id = 0 then Exit;

  { Stop the exact process, never a port-addressed server which may have changed owners. }
  Handle := OpenAdbProcess($00100001, False, Id); { SYNCHRONIZE | PROCESS_TERMINATE }
  if Handle <> 0 then try
    if WaitForHandle(Handle, 0) <> 0 then begin
      Process := Service.Get('Win32_Process.Handle="' + IntToStr(Id) + '"');
      if not OwnsPreviewAdb(Process, AdbPath) then RaiseException(RunningMessage);
      Log('Stopping this installation''s dedicated ADB service on port 5043.');
      if not TerminateAdbProcess(Handle, 0) and (WaitForHandle(Handle, 0) <> 0) then
        RaiseException(RunningMessage);
      if WaitForHandle(Handle, 5000) <> 0 then RaiseException(RunningMessage);
    end;
  finally
    CloseSetupHandle(Handle);
  end;
  if FindPreviewAdb(Service, Root, AdbPath) <> 0 then RaiseException(RunningMessage);
end;

procedure LockInstallation(const Root: String);
var UpdateHash, InstancePath: String; I: Integer;
begin
  AcquireLock('Local\ArtemisOS-Frontend-' + Lowercase(GetSHA256OfString(Uppercase(Root))),
    RunningMessage, FrontendLock);
  { Hold the same per-home mutexes as InstanceHost until the payload is complete. }
  for I := 2 to 16 do begin
    InstancePath := AddBackslash(Root) + 'instances\' + Format('%.2d', [I]);
    AcquireLock('Local\ArtemisOS-Frontend-' + Lowercase(GetSHA256OfString(Uppercase(InstancePath))),
      RunningMessage, InstanceLocks[I]);
  end;
  UpdateHash := Copy(Uppercase(GetSHA256OfString(Lowercase(Root))), 1, 24);
  AcquireLock('Local\ArtemisOS-Update-' + UpdateHash, '请等待 ArtemisOS 更新完成后重试。', UpdateLock);
  if DirExists(Root) then RequireClosedProcesses(Root);
end;

procedure UnlockInstallation;
var I: Integer;
begin
  Unlock(UpdateLock);
  for I := 16 downto 2 do Unlock(InstanceLocks[I]);
  Unlock(FrontendLock);
end;

#ifdef IndexedPayload
function TransferFiles(const Action: String): Integer;
var Args: String; Code: Integer;
begin
  Args := Action + ' "' + ChangeFileExt(ExpandConstant('{srcexe}'), '-1.bin') +
    '" {#IndexHash} "' + NormalizePath(WizardDirValue) + '"';
  if not ExecAndLogOutput(ExpandConstant('{tmp}\artemis-files.exe'), Args,
      ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, Code, nil) then
    RaiseException('无法运行文件安装组件。');
  Result := Code;
end;
#endif

function PrepareToInstall(var NeedsRestart: Boolean): String;
var Root: String;
begin
  Result := '';
#ifdef FastStart
  { A user may have copied just the EXE or opened it inside an archive. }
  if not FileExists(ChangeFileExt(ExpandConstant('{srcexe}'), '-1.bin')) then begin
    Result := '缺少安装数据文件。请将安装程序和 ' +
      ExtractFileName(ChangeFileExt(ExpandConstant('{srcexe}'), '-1.bin')) +
      ' 完整解压到同一目录，保留原文件名后重试。';
    Log(Result);
    Exit;
  end;
#endif
  Root := NormalizePath(WizardDirValue);
  try
    ValidateTarget(Root);
    LockInstallation(Root);
#ifdef IndexedPayload
    if not FilesExtracted then begin
      ExtractTemporaryFile('artemis-files.exe');
      FilesExtracted := True;
    end;
    case TransferFiles('apply') of
      0: PendingFiles := True;
      112: RaiseException('安装盘空间不足。请释放空间后再试。');
    else
      RaiseException('文件校验或更新失败。请检查安装日志、文件占用和可用空间。');
    end;
#endif
  except
    Result := GetExceptionMessage;
    UnlockInstallation;
    Log('ArtemisFailure=' + Result);
  end;
end;

#ifdef GpuiWizard
procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
var Percent: Integer;
begin
  if MaxProgress < 1 then Exit;
  { Inno bounds the progress gauge below 1500. Pascal Script can truncate
    the ratio to zero when both operands of / are integers. }
  Percent := (CurProgress * 100) div MaxProgress;
  if Percent > LastPercent then begin
    Log('ArtemisProgress=' + IntToStr(Percent));
    LastPercent := Percent;
  end;
end;

procedure RemovalStatus(const Value: String);
begin
  if RemovalUI <> 0 then
    SaveStringToFile(RemovalFolder + 'state', Value, False);
end;

function ConfirmRemoval: Boolean;
var UIPath, Root, PidPath: String; Data: AnsiString; RC, I: Integer;
begin
  Result := False;
  Root := NormalizePath(ExpandConstant('{app}'));
  RemovalFolder := AddBackslash(ExpandConstant('{tmp}'));
  UIPath := RemovalFolder + 'ArtemisOS-Remove.exe';
  PidPath := RemovalFolder + 'window.pid';
  RequireSafePath(Root);
  RequireSafePath(AddBackslash(Root) + 'ArtemisOS.exe');
  if not FileCopy(AddBackslash(Root) + 'ArtemisOS.exe', UIPath, False) then
    RaiseException('无法启动卸载界面。请先运行安装包修复程序文件。');
  if not Exec(UIPath, '--uninstall-ui "' + Root + '" ' + IntToStr(SetupProcessId), RemovalFolder, SW_SHOW, ewNoWait, RC) then
    RaiseException('卸载界面启动失败。');
  for I := 1 to 450 do begin
    if LoadStringFromFile(PidPath, Data) and (StrToIntDef(String(Data),0) > 0) then begin
      RemovalUI := OpenAdbProcess($00100000, False, StrToInt(String(Data)));
      if RemovalUI = 0 then Exit;
      Break;
    end;
    Sleep(100);
  end;
  if RemovalUI = 0 then RaiseException('卸载界面启动超时，已取消卸载。');
  { Only a positive confirmation made by the running temporary UI proceeds. }
  while WaitForHandle(RemovalUI,100) = $102 do begin
    if FileExists(RemovalFolder + 'confirm') then begin
      Result := True;
      RemovalStarted := True;
      RemovalStatus('checking');
      Exit;
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var Root: String;
begin
  case CurUninstallStep of
    usUninstall: RemovalStatus('removing');
    usPostUninstall: begin
      RemovalStatus('finishing');
      { Keep a small product marker beside surviving user data so that a
        subsequent offline install can recognize its own non-empty directory. }
      Root := AddBackslash(ExpandConstant('{app}'));
      if (DirExists(Root + 'data') or DirExists(Root + 'avd') or DirExists(Root + 'instances')) and
        not FileExists(Root + 'version.ini') then begin
        RequireSafePath(ExpandConstant('{app}'));
        RequireSafePath(Root + 'version.ini');
        SetIniString('ArtemisOS-20-Preview', 'Version', '{#PreviewVersion}', Root + 'version.ini');
      end;
    end;
    usDone: begin
      RemovalFinished := True;
      if FileExists(ExpandConstant('{app}\ArtemisOS.exe')) then RemovalStatus('incomplete')
      else RemovalStatus('done');
    end;
  end;
end;
#endif

function InitializeUninstall: Boolean;
var ErrorMessage: String;
#ifdef GpuiWizard
    RC: Integer;
#endif
begin
  Result := False;
  try
#ifdef IndexedPayload
    CheckProgramPaths(NormalizePath(ExpandConstant('{app}')));
#endif
#ifdef GpuiWizard
    if not UninstallSilent then begin
      if not Exec(ExpandConstant('{uninstallexe}'),
        '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /ARTEMISUX=1', '', SW_SHOW, ewNoWait, RC) then
        RaiseException('无法启动卸载程序。');
      Exit;
    end;
    if ExpandConstant('{param:ARTEMISUX|}') = '1' then
      if not ConfirmRemoval() then Exit;
#endif
    LockInstallation(NormalizePath(ExpandConstant('{app}')));
    Result := True;
  except
    ErrorMessage := GetExceptionMessage;
    UnlockInstallation;
    Log(ErrorMessage);
#ifdef GpuiWizard
    if RemovalUI <> 0 then begin
      RemovalStatus('blocked');
      RemovalFinished := True;
    end else if ExpandConstant('{param:ARTEMISUX|}') = '1' then
      MsgBox(ErrorMessage,mbError,MB_OK);
#endif
    if not UninstallSilent then SuppressibleMsgBox(ErrorMessage, mbError, MB_OK, IDOK);
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpSelectDir then Log('ArtemisOS: installation directory page ready');
  if CurPageID in [wpSelectDir, wpReady] then
    WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall)
  else if CurPageID = wpFinished then
    WizardForm.NextButton.Caption := SetupMessage(msgButtonFinish);
end;

procedure RetireManagerLink(const Folder, OldName, OldExe: String);
var Shell, Link: Variant; Path, Expected: String;
begin
  { Remove only a former standard manager shortcut owned by this installation. }
  try
    Path := AddBackslash(Folder) + OldName + '.lnk';
    if not FileExists(Path) or not FileExists(AddBackslash(Folder) + '{#WorkspaceName}.lnk') then Exit;
    RequireSafePath(Path);
    Expected := ExpandConstant('{app}\') + OldExe;
    Shell := CreateOleObject('WScript.Shell');
    Link := Shell.CreateShortcut(Path);
    if (CompareText(String(Link.TargetPath), Expected) = 0) and
       (Trim(String(Link.Arguments)) = '--manager') then
      if not DeleteFile(Path) then Log('Could not retire old manager shortcut: ' + Path);
  except
    Log('Kept old manager shortcut: ' + GetExceptionMessage);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
#ifdef GpuiWizard
  if CurStep = ssDone then begin
    if not RegWriteStringValue(HKCU64, UninstallKey, 'UninstallString',
      '"' + ExpandConstant('{uninstallexe}') + '" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /ARTEMISUX=1') then
      Log('ArtemisOS uninstall UX registration was not updated.');
  end;
#endif
  if CurStep = ssPostInstall then begin
    RetireManagerLink(ExpandConstant('{#PreviewGroup}'), '{#PreviewName} 多开管理器', 'ArtemisOS.exe');
    RetireManagerLink(ExpandConstant('{#PreviewDesktop}'), '{#PreviewName} 多开管理器', 'ArtemisOS.exe');
    RetireManagerLink(ExpandConstant('{#PreviewDesktop}'), 'ArtemisOS 17 多开管理器', 'ArtemisOS.Multi.exe');
#ifndef IndexedPayload
    UnlockInstallation;
#endif
  end;
#ifdef IndexedPayload
  if (CurStep = ssDone) and PendingFiles then begin
    if TransferFiles('finish') <> 0 then
      RaiseException('无法完成文件更新，请查看安装日志。');
    PendingFiles := False;
  end;
#endif
end;

procedure DeinitializeSetup;
begin
#ifdef IndexedPayload
  if PendingFiles then begin
    Log('ArtemisOS: rolling back pending files');
    if TransferFiles('rollback') <> 0 then Log('ArtemisOS rollback incomplete');
  end;
#endif
  UnlockInstallation;
end;

procedure DeinitializeUninstall;
begin
  UnlockInstallation;
#ifdef GpuiWizard
  if RemovalUI <> 0 then begin
    if RemovalStarted and not RemovalFinished then RemovalStatus('incomplete');
    while WaitForHandle(RemovalUI,200) = $102 do Sleep(50);
    CloseSetupHandle(RemovalUI);
  end;
#endif
end;
