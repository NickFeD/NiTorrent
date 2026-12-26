#define MyAppName "NiTorrent"
#define MyAppPublisher "NickFeD"
#define MyAppExeName "NiTorrent.App.exe"
#define PublishDir GetEnv("PUBLISH_DIR")
#define InstallerDir GetEnv("INSTALLER_OUTPUT_DIR")
#define MySourceDir (PublishDir != "" ? PublishDir : AddBackslash(SourcePath) + "..\publish\win-x64")
#define MyOutputDir (InstallerDir != "" ? InstallerDir : AddBackslash(SourcePath) + "..\installer-output")
#define MyAppExe AddBackslash(MySourceDir) + MyAppExeName
#if !FileExists(MyAppExe) || !FileExists(AddBackslash(MySourceDir) + "coreclr.dll") || !FileExists(AddBackslash(MySourceDir) + "Microsoft.UI.Xaml.dll") || !FileExists(AddBackslash(MySourceDir) + "NiTorrent.App.pri") || !FileExists(AddBackslash(MySourceDir) + "nitorrent_libtorrent.dll")
  #error "The complete self-contained win-x64 publish output is required. Run installer\Build-Installer.ps1."
#endif
#define MyAppVersion GetStringFileInfo(MyAppExe, "ProductVersion")
#if MyAppVersion == ""
  #error "The published app executable does not contain a product version."
#endif
#if GetEnv("APP_VERSION") != "" && GetEnv("APP_VERSION") != MyAppVersion
  #error "APP_VERSION does not match the published executable. Rebuild the application."
#endif

[Setup]
; ВАЖНО: AppId не менять после первого релиза.
; По нему Windows/Inno понимают, что это то же самое приложение при обновлении/удалении.
AppId={{9A89E2C6-684A-4A37-9F8B-7D2F6B39C411}

AppName={#MyAppName}
AppVersion={#MyAppVersion}
VersionInfoVersion={#GetVersionNumbersString(MyAppExe)}
VersionInfoProductTextVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}

AppPublisherURL=https://github.com/NickFeD/NiTorrent
AppSupportURL=https://github.com/NickFeD/NiTorrent/issues
AppUpdatesURL=https://github.com/NickFeD/NiTorrent/releases

; Установка без прав администратора.
; Приложение ставится только для текущего пользователя.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}

; Имя итогового установщика.
OutputDir={#MyOutputDir}
OutputBaseFilename=NiTorrent-Setup-v{#MyAppVersion}-x64

Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\src\NiTorrent.App\Assets\AppIcon.ico

ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

; Иконка в списке установленных приложений Windows.
UninstallDisplayIcon={app}\{#MyAppExeName}

; Сообщает Windows, что установщик меняет ассоциации файлов/протоколов.
ChangesAssociations=yes

; Лучше оставить включенным: Inno попытается закрыть приложение при uninstall/update.
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopShortcut}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[CustomMessages]
russian.DesktopShortcut=Создать ярлык на рабочем столе
english.DesktopShortcut=Create a desktop shortcut
russian.ChooseDefault=Открыть настройки Windows для выбора NiTorrent по умолчанию для .torrent
english.ChooseDefault=Open Windows Settings to choose NiTorrent as the default for .torrent files

[Files]
; Кладём весь publish output внутрь {app}.
Source: "{#MySourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\NiTorrent"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\NiTorrent"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; ============================================================
; Регистрация NiTorrent в Windows Default Apps
; ============================================================

Root: HKCU; Subkey: "Software\NiTorrent\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "NiTorrent"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\NiTorrent\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "Torrent client for .torrent files and magnet links"; Flags: uninsdeletekey

Root: HKCU; Subkey: "Software\NiTorrent\Capabilities\FileAssociations"; ValueType: string; ValueName: ".torrent"; ValueData: "NiTorrent.TorrentFile"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\NiTorrent\Capabilities\UrlAssociations"; ValueType: string; ValueName: "magnet"; ValueData: "NiTorrent.Magnet"; Flags: uninsdeletekey

Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "NiTorrent"; ValueData: "Software\NiTorrent\Capabilities"; Flags: uninsdeletevalue

; ============================================================
; .torrent file association
; ============================================================

Root: HKCU; Subkey: "Software\Classes\.torrent\OpenWithProgids"; ValueType: none; ValueName: "NiTorrent.TorrentFile"; Flags: uninsdeletevalue

Root: HKCU; Subkey: "Software\Classes\NiTorrent.TorrentFile"; ValueType: string; ValueName: ""; ValueData: "Torrent file"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\NiTorrent.TorrentFile\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\NiTorrent.TorrentFile\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Flags: uninsdeletekey

; ============================================================
; magnet: URL protocol association
; ============================================================

Root: HKCU; Subkey: "Software\Classes\NiTorrent.Magnet"; ValueType: string; ValueName: ""; ValueData: "URL:Magnet Protocol"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\NiTorrent.Magnet"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\NiTorrent.Magnet\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"
Root: HKCU; Subkey: "Software\Classes\NiTorrent.Magnet\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent
Filename: "ms-settings:defaultapps?registeredAppUser={#MyAppName}"; Description: "{cm:ChooseDefault}"; Flags: shellexec nowait postinstall skipifsilent unchecked
