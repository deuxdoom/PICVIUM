; Built only through scripts/Build-Installer.ps1. PackageFiles is a verified publish-manifest allow-list.
#ifndef AppVersion
  #error Run scripts/Build-Installer.ps1
#endif
#define UninstallKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\" + InstallerAppId + "_is1"
#ifndef WizardScale
  #define WizardScale 100
#endif

[Setup]
AppId={#InstallerAppId}
AppName=PICVIUM
AppVersion={#AppVersion}
AppPublisher=deuxdoom
AppPublisherURL=https://github.com/deuxdoom/PICVIUM
AppSupportURL=https://github.com/deuxdoom/PICVIUM/issues
AppUpdatesURL=https://github.com/deuxdoom/PICVIUM/releases
#ifdef VerificationRoot
; Only isolated test builds bypass elevation and use redirected shortcuts/profile folders.
DefaultDirName={commonpf64}\PICVIUM
#else
DefaultDirName={autopf}\PICVIUM
#endif
DefaultGroupName=Picvium
AllowNoIcons=yes
#ifdef VerificationRoot
PrivilegesRequired=lowest
#else
PrivilegesRequired=admin
#endif
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern light windows11 hidebevels
WizardBackColor=#F7F8FA
WizardSizePercent={#WizardScale},{#WizardScale}
DisableWelcomePage=no
DisableReadyPage=yes
ShowLanguageDialog=no
LanguageDetectionMethod=uilanguage
UsePreviousLanguage=no
WizardImageFile={#WizardImage}
WizardSmallImageFile=..\..\design\branding\exports\png\light\picvium-icon-128.png
SetupIconFile=..\..\design\branding\exports\platform\picvium.ico
UninstallDisplayIcon={app}\Picvium.exe
UninstallDisplayName=Picvium
DisableDirPage=no
DisableProgramGroupPage=yes
CloseApplications=no
RestartApplications=no
RestartIfNeededByRun=no
AppMutex={#InstallerAppId}.Running
SetupMutex={#InstallerAppId}.Setup
ChangesAssociations=yes
OutputDir={#OutputDirectory}
OutputBaseFilename=PICVIUM_v{#VersionDigits}_Setup
VersionInfoVersion={#AppVersion}.0
Compression=lzma2/normal
SolidCompression=yes
LZMANumBlockThreads=2

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[Messages]
korean.WelcomeLabel1=PICVIUM 설치
korean.WelcomeLabel2=Image Viewer & Editor%n%n사진을 비우다, 기억을 남기다.
english.WelcomeLabel1=Welcome to PICVIUM
english.WelcomeLabel2=Image Viewer & Editor%n%nClear the clutter. Keep the moments.
korean.SelectDirDesc=프로그램을 설치할 폴더를 선택하세요.
english.SelectDirDesc=Choose a folder for the program files.
korean.SelectTasksDesc=필요한 추가 옵션을 선택하세요.
english.SelectTasksDesc=Select the options you need.
korean.InstallingLabel=PICVIUM을 설치하고 있습니다.
english.InstallingLabel=Installing PICVIUM. Please wait.
korean.SelectDirLabel3=PICVIUM 설치 위치를 선택하세요.
english.SelectDirLabel3=Choose where to install PICVIUM.
korean.SelectTasksLabel2=추가 설치 옵션을 선택하세요.
english.SelectTasksLabel2=Choose additional installation options.
korean.FinishedHeadingLabel=PICVIUM 설치 완료
english.FinishedHeadingLabel=PICVIUM is ready
korean.FinishedLabel=PICVIUM 설치가 완료되었습니다.
korean.FinishedLabelNoIcons=PICVIUM 설치가 완료되었습니다.
english.FinishedLabel=PICVIUM has been installed.
english.FinishedLabelNoIcons=PICVIUM has been installed.
korean.UninstallStatusLabel=PICVIUM을 제거하고 있습니다.
english.UninstallStatusLabel=Removing PICVIUM. Please wait.
korean.StatusUninstalling=PICVIUM을 제거하는 중...
english.StatusUninstalling=Removing PICVIUM...

[CustomMessages]
korean.StartMenuIcon=시작 메뉴에 바로가기 만들기
english.StartMenuIcon=Create a Start menu shortcut
korean.FileAssociations=이미지 파일의 연결 프로그램 목록에 PICVIUM 추가 (기본 앱은 변경하지 않음)
english.FileAssociations=Add PICVIUM to Open with for images (keep current defaults)
korean.DeleteUserData=PICVIUM 사용자 설정과 데이터를 함께 삭제하시겠습니까?%n%n설치형과 포터블이 같은 설정을 사용합니다. 삭제하면 이 PC의 포터블 PICVIUM에서도 설정이 사라집니다.%n%n아니요를 선택하면 설정을 보존합니다. 사진과 편집 파일은 삭제하지 않습니다.
english.DeleteUserData=Also remove PICVIUM user settings and data?%n%nSetup and Portable share these settings. Removing them also resets Portable PICVIUM on this PC.%n%nChoose No to keep settings. Photos and edited files will be kept.
korean.DataKept=사용자 설정과 데이터는 보존했습니다. 현재 사용자를 안전하게 확인하지 못했거나 파일이 사용 중일 수 있습니다.
english.DataKept=User settings and data were kept. The interactive user could not be verified safely, or files may be in use.
korean.DesktopIcon=바탕 화면에 바로가기 만들기
english.DesktopIcon=Create a desktop shortcut
korean.RunApp=Picvium 실행
english.RunApp=Launch Picvium
korean.CloseApp=Picvium을 정상적으로 종료한 뒤 다시 시도하세요. 저장하지 않은 편집 내용이 있는지 확인하세요.
english.CloseApp=Close Picvium normally and try again. Check for unsaved edits first.
korean.KeepLocation=업그레이드는 기존 설치 위치에서 진행하세요.
english.KeepLocation=Upgrade Picvium in its existing installation folder.
korean.NoDowngrade=더 최신 버전이 설치되어 있습니다. 이전 버전으로 덮어쓸 수 없습니다.
english.NoDowngrade=A newer version is installed. Downgrading is not supported.
korean.RegisterFailed=Windows 앱 등록을 완료하지 못했습니다. Picvium의 도구 메뉴에서 파일 연결을 다시 등록할 수 있습니다.
english.RegisterFailed=Windows app registration could not be completed. Retry file associations from Picvium's Tools menu.
korean.PreserveFailed=사용자 파일 보존을 완료하지 못해 작업을 중단했습니다. 보존 폴더가 있으면 삭제하지 마세요: %1
english.PreserveFailed=The operation stopped because user files could not be preserved. Keep any preservation folder: %1

[Tasks]
Name: "startmenuicon"; Description: "{cm:StartMenuIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "fileassociations"; Description: "{cm:FileAssociations}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
#include PackageFiles

[Icons]
#ifdef VerificationRoot
Name: "{#VerificationRoot}\start-menu\Picvium"; Filename: "{app}\Picvium.exe"; WorkingDir: "{app}"; Tasks: startmenuicon; Check: not WizardNoIcons
Name: "{#VerificationRoot}\desktop\Picvium"; Filename: "{app}\Picvium.exe"; WorkingDir: "{app}"; Tasks: desktopicon; Check: not WizardNoIcons
#else
Name: "{autoprograms}\Picvium\Picvium"; Filename: "{app}\Picvium.exe"; WorkingDir: "{app}"; Tasks: startmenuicon; Check: not WizardNoIcons
Name: "{autodesktop}\Picvium"; Filename: "{app}\Picvium.exe"; WorkingDir: "{app}"; Tasks: desktopicon; Check: not WizardNoIcons
#endif

[Run]
Filename: "{app}\Picvium.exe"; Description: "{cm:RunApp}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
var
  PreviousManifest, PreviousManifestHash, PreservedFiles, UninstallBackup: String;
  UninstallPreserved: TArrayOfString;
  DeleteUserData: Boolean;

procedure InitializeWizard();
begin
  WizardForm.WelcomeLabel1.Font.Color := $003C3127;
  WizardForm.WelcomeLabel2.Font.Color := $003C3127;
  WizardForm.PageNameLabel.Font.Color := $003C3127;
  WizardForm.PageDescriptionLabel.Font.Color := $0080726B;
  WizardForm.FinishedHeadingLabel.Font.Color := $003C3127;
  WizardForm.FinishedLabel.Font.Color := $003C3127;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpSelectTasks then WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall)
  else if CurPageID = wpFinished then WizardForm.NextButton.Caption := SetupMessage(msgButtonFinish)
  else WizardForm.NextButton.Caption := SetupMessage(msgButtonNext);
end;

function FileAttributes(const FileName: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function PreservedPath(const Relative: String): String;
var Parent, Root: String; Attr: Cardinal;
begin
  { Reuse for existing-folder installation and uninstall preservation. Never follow links. }
  if (Relative = '') or (Length(Relative) > 240) or (Pos('..', Relative) > 0) or
     (Pos(':', Relative) > 0) or (Pos('\', Relative) > 0) or (Relative[1] = '/') then
    RaiseException(FmtMessage(CustomMessage('PreserveFailed'), [Relative]));
  Root := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  Result := AddBackslash(Root) + Relative;
  StringChangeEx(Result, '/', '\', True);
  Parent := Result;
  while Parent <> '' do begin
    Attr := FileAttributes(Parent);
    if (Attr <> $FFFFFFFF) and ((Attr and $400) <> 0) then
      RaiseException(FmtMessage(CustomMessage('PreserveFailed'), [Parent]));
    if CompareText(ExtractFileDir(Parent), Parent) = 0 then Break;
    Parent := ExtractFileDir(Parent);
  end;
end;

procedure CheckPackageDestination(const Relative: String);
var Checked: String;
begin
  Checked := PreservedPath(Relative);
end;

procedure PreserveBeforeUninstall();
var List: TStringList; I: Integer; Source, Target: String;
begin
  RegQueryStringValue(HKA, '{#UninstallKey}', 'PicviumPreservedFiles', PreservedFiles);
  if PreservedFiles = '' then Exit;
  UninstallBackup := ExpandConstant('{app}\.picvium-preserved-uninstall');
  if FileExists(UninstallBackup) or DirExists(UninstallBackup) then
    RaiseException(FmtMessage(CustomMessage('PreserveFailed'), [UninstallBackup]));
  List := TStringList.Create;
  try
    List.Text := PreservedFiles;
    if List.Count > 4096 then RaiseException(CustomMessage('RegisterFailed'));
    for I := 0 to List.Count - 1 do begin
      if Trim(List[I]) = '' then Continue;
      Source := PreservedPath(List[I]);
      if FileExists(Source) then begin
        Target := AddBackslash(UninstallBackup) + List[I];
        StringChangeEx(Target, '/', '\', True);
        if not ForceDirectories(ExtractFileDir(Target)) or not CopyFile(Source, Target, True) or
           (GetSHA256OfFile(Source) <> GetSHA256OfFile(Target)) then
          RaiseException(FmtMessage(CustomMessage('PreserveFailed'), [UninstallBackup]));
        SetArrayLength(UninstallPreserved, GetArrayLength(UninstallPreserved) + 1);
        UninstallPreserved[GetArrayLength(UninstallPreserved) - 1] := List[I];
      end;
    end;
  finally List.Free; end;
end;

procedure RestoreAfterUninstall();
var I: Integer; Source, Target, Parent: String;
begin
  { Inno may still own these filenames in an older appended uninstall record. Leave those records intact. }
  for I := 0 to GetArrayLength(UninstallPreserved) - 1 do begin
    Source := AddBackslash(UninstallBackup) + UninstallPreserved[I];
    StringChangeEx(Source, '/', '\', True);
    Target := PreservedPath(UninstallPreserved[I]);
    if not FileExists(Target) then
      if not ForceDirectories(ExtractFileDir(Target)) or not CopyFile(Source, Target, True) then
        RaiseException(FmtMessage(CustomMessage('PreserveFailed'), [UninstallBackup]));
    if GetSHA256OfFile(Source) <> GetSHA256OfFile(Target) then
      RaiseException(FmtMessage(CustomMessage('PreserveFailed'), [UninstallBackup]));
  end;
  for I := 0 to GetArrayLength(UninstallPreserved) - 1 do begin
    Source := AddBackslash(UninstallBackup) + UninstallPreserved[I];
    StringChangeEx(Source, '/', '\', True);
    DeleteFile(Source); Parent := ExtractFileDir(Source);
    while Length(Parent) > Length(UninstallBackup) do begin
      RemoveDir(Parent); Parent := ExtractFileDir(Parent);
    end;
  end;
  if UninstallBackup <> '' then RemoveDir(UninstallBackup);
end;

function RegisteredRoot(): String;
var Id, Executable: String;
begin
  if not RegQueryStringValue(HKA, '{#UninstallKey}', 'InstallLocation', Result) then Result := '';
  Result := RemoveBackslashUnlessRoot(Result);
  if not RegQueryStringValue(HKA, '{#UninstallKey}', 'PicviumAppId', Id) or (Id <> '{#InstallerAppId}') or
     not RegQueryStringValue(HKA, '{#UninstallKey}', 'PicviumExecutable', Executable) or
     (CompareText(Executable, AddBackslash(Result) + 'Picvium.exe') <> 0) then Result := '';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var OldRoot, Target: String; MS, LS: Cardinal;
begin
  Result := '';
  Target := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  OldRoot := RegisteredRoot();
  if CheckForMutexes('{#InstallerAppId}.Running') then Result := CustomMessage('CloseApp')
  else if (OldRoot <> '') and (CompareText(OldRoot, Target) <> 0) then Result := CustomMessage('KeepLocation')
  else if GetVersionNumbers(AddBackslash(Target) + 'Picvium.exe', MS, LS) then begin
    if ComparePackedVersion(PackVersionNumbers(MS, LS), PackVersionComponents({#VersionMajor}, {#VersionMinor}, {#VersionBuild}, 0)) > 0 then
      Result := CustomMessage('NoDowngrade');
  end;
  if (Result = '') and (OldRoot <> '') then begin
    RegQueryStringValue(HKA, '{#UninstallKey}', 'PicviumPreservedFiles', PreservedFiles);
    if FileExists(AddBackslash(OldRoot) + 'lib\update-manifest.json') then begin
      if not RegQueryStringValue(HKA, '{#UninstallKey}', 'PicviumManifestSHA256', PreviousManifestHash) or
         (CompareText(GetSHA256OfFile(AddBackslash(OldRoot) + 'lib\update-manifest.json'), PreviousManifestHash) <> 0) then begin
        PreviousManifestHash := '-';
        Log('No unchanged installer-recorded ownership manifest; retain all obsolete files, including at uninstall.');
      end;
      PreviousManifest := ExpandConstant('{tmp}\previous-update-manifest.json');
      if not CopyFile(AddBackslash(OldRoot) + 'lib\update-manifest.json', PreviousManifest, False) then
        Result := FmtMessage(CustomMessage('PreserveFailed'), [PreviousManifest]);
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var Code, I: Integer; Kept: TArrayOfString; List: TStringList; KeptFile: String;
begin
  if CurStep = ssPostInstall then begin
    { Inno recreates the uninstall key after [Registry] processing. Write identity only after that step. }
    if not RegWriteStringValue(HKA, '{#UninstallKey}', 'PicviumAppId', '{#InstallerAppId}') or
       not RegWriteStringValue(HKA, '{#UninstallKey}', 'PicviumExecutable', ExpandConstant('{app}\Picvium.exe')) then
      RaiseException(CustomMessage('RegisterFailed'));
    if PreviousManifest <> '' then begin
      KeptFile := ExpandConstant('{tmp}\preserved-package-files.txt');
      if not Exec(ExpandConstant('{app}\Picvium.exe'), '--prune-installed-package ' + AddQuotes(PreviousManifest) + ' ' + AddQuotes(KeptFile) + ' ' + PreviousManifestHash,
          ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) or not LoadStringsFromFile(KeptFile, Kept) then
        RaiseException(FmtMessage(CustomMessage('PreserveFailed'), [PreviousManifest]));
      List := TStringList.Create;
      try
        List.Text := PreservedFiles;
        for I := List.Count - 1 downto 0 do
          if Trim(List[I]) = '' then List.Delete(I);
        for I := 0 to GetArrayLength(Kept) - 1 do
          if (Trim(Kept[I]) <> '') and (List.IndexOf(Kept[I]) < 0) then List.Add(Kept[I]);
        PreservedFiles := List.Text;
      finally List.Free; end;
    end;
    if not RegWriteStringValue(HKA, '{#UninstallKey}', 'PicviumPreservedFiles', PreservedFiles) then
      RaiseException(CustomMessage('RegisterFailed'));
    if not RegWriteStringValue(HKA, '{#UninstallKey}', 'PicviumManifestSHA256', GetSHA256OfFile(ExpandConstant('{app}\lib\update-manifest.json'))) then
      RaiseException(CustomMessage('RegisterFailed'));
    if WizardIsTaskSelected('fileassociations') and
       (not Exec(ExpandConstant('{app}\Picvium.exe'), '--register-installation', ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0)) then begin
      Log(CustomMessage('RegisterFailed'));
      if not WizardSilent then MsgBox(CustomMessage('RegisterFailed'), mbError, MB_OK);
    end;
  end;
end;

function InitializeUninstall(): Boolean;
begin
  Result := not CheckForMutexes('{#InstallerAppId}.Running');
  if not Result and not UninstallSilent then MsgBox(CustomMessage('CloseApp'), mbError, MB_OK);
  DeleteUserData := False;
  if Result and not UninstallSilent then
    DeleteUserData := MsgBox(CustomMessage('DeleteUserData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var Code: Integer;
begin
  if CurUninstallStep = usUninstall then begin
    PreserveBeforeUninstall();
    if DeleteUserData then
      if not Exec(ExpandConstant('{app}\Picvium.exe'), '--remove-user-data', ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
        MsgBox(CustomMessage('DataKept'), mbInformation, MB_OK);
    if not Exec(ExpandConstant('{app}\Picvium.exe'), '--unregister-installation', ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
      RaiseException(CustomMessage('RegisterFailed'));
  end;
  if CurUninstallStep = usPostUninstall then RestoreAfterUninstall();
end;
