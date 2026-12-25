; Builds CloudiveSetup.exe with Inno Setup 6. The release workflow runs it like this:
;   dotnet publish src/Cloudive -c Release -p:SelfContained=true -o dist/app
;   iscc /DVersion=0.1.0 installer/cloudive.iss

#ifndef Version
  #error Pass the version with /DVersion=
#endif

[Setup]
AppId={{6E0B7C52-3D0F-4B7B-9C59-5F0E1C0C1D1E}
AppName=Cloudive
AppVersion={#Version}
AppVerName=Cloudive {#Version}
AppPublisherURL=https://github.com/bigboom137/cloudive
AppUpdatesURL=https://github.com/bigboom137/cloudive/releases
VersionInfoVersion={#Version}
; Installs for the current user only, so there's no administrator prompt.
PrivilegesRequired=lowest
DefaultDirName={autopf}\Cloudive
DisableProgramGroupPage=yes
DisableDirPage=auto
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
; Cloudive holds this while it runs, so Setup can ask for it to be closed first.
AppMutex=Cloudive.SingleInstance
SetupIconFile=..\src\Cloudive\Assets\cloudive.ico
UninstallDisplayIcon={app}\Cloudive.exe
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
OutputDir=..\dist
OutputBaseFilename=CloudiveSetup

[Messages]
; Cloudive has no window to close, so say where to quit it. Setup is what shows these, also for uninstalling.
SetupAppRunningError=Cloudive is running.%n%nRight-click its cloud icon next to the clock and choose Quit. The icon may be behind the small arrow there. Then click OK to continue, or Cancel to exit.
UninstallAppRunningError=Cloudive is running.%n%nRight-click its cloud icon next to the clock and choose Quit. The icon may be behind the small arrow there. Then click OK to continue, or Cancel to exit.

[Tasks]
Name: startup; Description: "Start Cloudive when I sign in to Windows (Ctrl+Space only works while it's running)"; Flags: unchecked
Name: desktopicon; Description: "Add a desktop shortcut"; Flags: unchecked

[Files]
Source: "..\dist\app\*"; DestDir: "{app}"; Excludes: "*.pdb,\runtimes\win-arm64\*,\runtimes\win-x86\*"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\dist\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Cloudive"; Filename: "{app}\Cloudive.exe"
Name: "{autodesktop}\Cloudive"; Filename: "{app}\Cloudive.exe"; Tasks: desktopicon
Name: "{userstartup}\Cloudive"; Filename: "{app}\Cloudive.exe"; Tasks: startup

[Run]
Filename: "{app}\Cloudive.exe"; Description: "Open Cloudive"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; The downloaded speech model. Settings are kept, in case Cloudive is installed again.
Type: filesandordirs; Name: "{localappdata}\Cloudive"
