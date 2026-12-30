@echo off
rem Builds "Folder Atlas.exe" with the C# compiler that comes with Windows. Nothing to install.
setlocal
cd /d "%~dp0"
set FX=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
"%FX%\csc.exe" /nologo /optimize /target:winexe /platform:x64 /main:FolderAtlas.App ^
  /win32manifest:src\app.manifest /resource:src\MainWindow.xaml,MainWindow.xaml ^
  /r:"%FX%\WPF\WindowsBase.dll" /r:"%FX%\WPF\PresentationCore.dll" /r:"%FX%\WPF\PresentationFramework.dll" ^
  /r:System.Xaml.dll /r:System.Windows.Forms.dll /r:System.Security.dll /r:System.Runtime.Serialization.dll ^
  /r:System.IO.Compression.dll /r:System.DirectoryServices.dll ^
  "/out:Folder Atlas.exe" src\Core.cs src\Reports.cs src\Snapshots.cs src\Export.cs ^
  src\Schedule.cs src\Network.cs src\Theme.cs src\TreemapView.cs src\Charts.cs src\App.cs src\Pages.cs
if errorlevel 1 exit /b 1
echo Built "%~dp0Folder Atlas.exe"
