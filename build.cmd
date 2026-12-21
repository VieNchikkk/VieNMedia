@echo off
rem Build Media Viewer with the built-in .NET Framework compiler (no Visual Studio needed).
cd /d "%~dp0"

set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo ERROR: csc.exe not found. Open MediaViewer.sln in Visual Studio and build it.
    pause
    exit /b 1
)

rem WPF / WinForms reference assemblies
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\WPF
set FWR=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
rem if Framework64 is missing (32-bit Windows), take references from 32-bit Framework
if not exist "%FWR%\System.Windows.Forms.dll" set FWR=%WINDIR%\Microsoft.NET\Framework\v4.0.30319
if not exist "%FW%\PresentationCore.dll" set FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\WPF

set ICO=
if exist app.ico set ICO=/win32icon:app.ico

"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 %ICO% ^
    /win32manifest:app.manifest ^
    /out:VieNMedia.exe ^
    /r:"%FW%\PresentationFramework.dll" ^
    /r:"%FW%\PresentationCore.dll" ^
    /r:"%FW%\WindowsBase.dll" ^
    /r:"%FWR%\System.Windows.Forms.dll" ^
    /r:"%FWR%\System.Xaml.dll" ^
    /r:"%FWR%\System.dll" ^
    /r:"%FWR%\System.Core.dll" ^
    MediaViewer.cs Theme.cs Properties\AssemblyInfo.cs

if errorlevel 1 (
    echo.
    echo BUILD ERROR. You can also open MediaViewer.sln in Visual Studio.
    pause
    exit /b 1
)

echo.
echo BUILD OK: %CD%\VieNMedia.exe
pause
