; Instalator Explorer3000 (Inno Setup 6)
; Kompilacja: ISCC.exe /DAppVersion=0.1.0 installer\Explorer3000.iss
; Wcześniej: dotnet publish do folderu publish\ (robi to build-installer.ps1 albo GitHub Actions).

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif

#define AppName "Explorer3000"
#define AppExe "Explorer3000.exe"
#define AppPublisher "Dominik Piórkowski"
#define AppUrl "https://github.com/dpiorkowski-cyber/Explorer3000"

[Setup]
; Stały identyfikator aplikacji - nie zmieniać, inaczej aktualizacje zainstalują się obok starej wersji.
AppId={{54B1CC9C-C5A4-4368-AFC2-55FEA986179B}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Domyślnie instalacja dla bieżącego użytkownika, bez uprawnień administratora.
; Użytkownik może wybrać instalację dla wszystkich (wtedy Windows zapyta o admina).
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\dist
OutputBaseFilename=Explorer3000-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#AppExe}
SetupIconFile=..\Assets\app.ico
UninstallDisplayName={#AppName}
LicenseFile=..\LICENSE
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "polish"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "defaultexplorer"; Description: "Ustaw Explorer3000 jako domyślny eksplorator (foldery i Win+E)"; GroupDescription: "Integracja z Windows:"; Flags: unchecked
Name: "recommended"; Description: "Pokaż polecane programy po uruchomieniu (Everything, 7-Zip, Notepad++, Sysinternals...)"; GroupDescription: "Po instalacji:"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "przywroc-explorer.cmd"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon
Name: "{autoprograms}\Przywróć Eksplorator Windows"; Filename: "{app}\przywroc-explorer.cmd"; Comment: "Przywraca Eksplorator Windows jako domyślny, gdyby Explorer3000 nie działał"

[Run]
; runasoriginaluser: przy instalacji dla wszystkich UAC może podać inne konto (np. "admin") - wpis rejestru
; musi trafić do HKCU użytkownika, który uruchomił instalator. Ciche aktualizacje pomijają ten krok,
; żeby nie nadpisać wyboru zmienionego później w ustawieniach aplikacji.
Filename: "{app}\{#AppExe}"; Parameters: "--ustaw-domyslny"; Flags: runhidden waituntilterminated runasoriginaluser; Tasks: defaultexplorer; Check: not WizardSilent
Filename: "{app}\{#AppExe}"; Parameters: "--polecane"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent; Tasks: recommended
Filename: "{app}\{#AppExe}"; Parameters: "--bez-polecanych"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent; Tasks: not recommended
; Aktualizacja z poziomu aplikacji (/SILENT /RESTARTAPP=1): po instalacji uruchom nową wersję.
Filename: "{app}\{#AppExe}"; Parameters: "--bez-polecanych"; Flags: nowait runasoriginaluser; Check: ShouldRestartApp

; Konfiguracja użytkownika (%APPDATA%\Explorer3000) celowo zostaje po deinstalacji,
; żeby po ponownej instalacji obszary robocze były na miejscu.

[Code]
function ShouldRestartApp: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:RESTARTAPP|0}') = '1');
end;

{ Deinstalator działa często jako inne konto (admin z UAC), więc HKCU to nie ten użytkownik,
  który ustawił Explorer3000 jako domyślny. Czyścimy wszystkie wczytane profile w HKEY_USERS,
  do których mamy dostęp - inaczej foldery wskazywałyby na usunięty program. }
procedure CleanUserHive(const Sid: String);
var
  Shell, Value: String;
  Classes: array[0..1] of String;
  i: Integer;
begin
  Classes[0] := 'Directory';
  Classes[1] := 'Drive';
  for i := 0 to 1 do
  begin
    Shell := Sid + '\Software\Classes\' + Classes[i] + '\shell';
    if RegQueryStringValue(HKU, Shell, '', Value) and (CompareText(Value, 'explorer3000') = 0) then
      RegDeleteValue(HKU, Shell, '');
    RegDeleteKeyIncludingSubkeys(HKU, Shell + '\explorer3000');
  end;
  Shell := Sid + '\Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}';
  if RegQueryStringValue(HKU, Shell + '\shell\opennewwindow\command', '', Value) and
     (Pos('explorer3000', Lowercase(Value)) > 0) then
    RegDeleteKeyIncludingSubkeys(HKU, Shell);
  { Start z Windows ("Działaj w tle"). }
  RegDeleteValue(HKU, Sid + '\Software\Microsoft\Windows\CurrentVersion\Run', 'Explorer3000');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Sids: TArrayOfString;
  i: Integer;
begin
  if CurUninstallStep <> usUninstall then Exit;
  if RegGetSubkeyNames(HKU, '', Sids) then
    for i := 0 to GetArrayLength(Sids) - 1 do
      if Pos('_Classes', Sids[i]) = 0 then
        CleanUserHive(Sids[i]);
end;

[UninstallRun]
; Deinstalacja zawsze przywraca Eksplorator Windows (dla konta deinstalatora; pozostałe profile czyści [Code]).
Filename: "{app}\przywroc-explorer.cmd"; Parameters: "/quiet"; Flags: runhidden waituntilterminated; RunOnceId: "RestoreExplorer"
