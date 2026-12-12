#define MyAppName "Vivid Pulse"
#define MyAppVersion "3.6.1"
#define MyAppPublisher "Vivid Pulse — Brand. Strategy. Digital."
#define MyAppURL "https://vivid-pulsee.netlify.app"
#define MyAppExeName "AgencyManager.Desktop.exe"

[Setup]
AppId={{9E8B2D41-7C1A-4A56-B231-5B90A1C8E402}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
AppMutex=Global\VividPulse.AgencyManager.SingleInstance
CloseApplications=yes
DefaultDirName={localappdata}\Programs\VividPulse
DefaultGroupName={#MyAppName}
PrivilegesRequired=lowest
DisableProgramGroupPage=yes
InfoBeforeFile=README_INSTALL.txt
OutputDir=..\release
OutputBaseFilename=VividPulse-Setup-v3.6.1
SetupIconFile=..\src\AgencyManager.Desktop\Assets\vivid-pulse.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
WizardStyle=modern
WizardImageFile=wizard-large.bmp
WizardSmallImageFile=wizard-small.bmp
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "cleanreset"; Description: "تصفير البيانات المحلية السابقة والبدء من الصفر (للتجربة أو إعادة التهيئة فقط)"; GroupDescription: "خيارات متقدمة:"; Flags: unchecked

[InstallDelete]
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.deps.json"
Type: files; Name: "{app}\*.runtimeconfig.json"
Type: filesandordirs; Name: "{app}\wwwroot"
Type: filesandordirs; Name: "{localappdata}\VividPulse"; Tasks: cleanreset
Type: filesandordirs; Name: "{userappdata}\VividPulse"; Tasks: cleanreset
Type: filesandordirs; Name: "{localappdata}\AgencyManager"; Tasks: cleanreset

[Files]
Source: "..\release\desktop-win64\*"; DestDir: "{app}"; Excludes: "*.pdb,agency_system.db*,backups\*,Documents\*,*.WebView2\*,logs\*"; Flags: ignoreversion recursesubdirs createallsubdirs

[UninstallDelete]
Type: filesandordirs; Name: "{app}\logs"

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\vivid-pulse.ico"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\vivid-pulse.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
function IsWebView2Installed(): Boolean;
var
  Ver: String;
begin
  Result :=
    RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Ver) or
    RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Ver) or
    RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Ver);
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
  if not IsWebView2Installed() then
  begin
    MsgBox('تنبيه: بيئة التشغيل Microsoft Edge WebView2 Runtime غير مكتشفة على هذا الجهاز. إذا لم يعمل البرنامج بعد التثبيت، يرجى تثبيتها مجاناً من موقع Microsoft.', mbInformation, MB_OK);
  end;
end;
