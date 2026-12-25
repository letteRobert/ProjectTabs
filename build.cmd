@echo off
setlocal
pushd "%~dp0"
set "OUTPUT=dist\v3.5"
set "FLAGS="
if /i "%~1"=="preview" (
    set "OUTPUT=dist\preview"
    set "FLAGS=/define:PROJECT_PREVIEW"
)
if not exist "%OUTPUT%" mkdir "%OUTPUT%"
pushd src
if errorlevel 1 goto failed
set "FX=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%FX%\csc.exe" set "FX=%WINDIR%\Microsoft.NET\Framework\v4.0.30319"
if not exist "%FX%\csc.exe" (
    echo Windows .NET Framework C# compiler was not found.
    popd
    goto failed
)
"%FX%\csc.exe" /nologo %FLAGS% /optimize+ /target:winexe /platform:anycpu /out:..\%OUTPUT%\ProjectTabs.exe /resource:MainWindow.xaml,ProjectTabs.MainWindow.xaml /resource:FileSearchWindow.xaml,ProjectTabs.FileSearchWindow.xaml /reference:"%FX%\WPF\PresentationFramework.dll" /reference:"%FX%\WPF\PresentationCore.dll" /reference:"%FX%\WPF\WindowsBase.dll" /reference:"%FX%\WPF\UIAutomationClient.dll" /reference:"%FX%\WPF\UIAutomationTypes.dll" /reference:"%FX%\System.Xaml.dll" /reference:"%FX%\System.Xml.dll" /reference:"%FX%\System.Windows.Forms.dll" /reference:"%FX%\System.Drawing.dll" /reference:"%FX%\Microsoft.VisualBasic.dll" /reference:"%FX%\Microsoft.CSharp.dll" Program.cs SplitView.cs MainWindow.cs FileSearchWindow.cs SearchIndexCache.cs WindowsAppearance.cs ShellFileCommands.cs ShellPane.cs Settings.cs FolderAssociation.cs FolderDefaults.cs Workspaces.cs SwitcherWindow.cs HotkeyHost.cs WorkspaceWindow.cs ProjectRail.cs ProjectTree.cs FolderPicker.cs
set "BUILD_EXIT=%ERRORLEVEL%"
popd
popd
if %BUILD_EXIT%==0 echo BUILD OK: %OUTPUT%\ProjectTabs.exe
if not %BUILD_EXIT%==0 echo BUILD FAILED, see errors above.
if not defined PROJECTTABS_CI pause
exit /b %BUILD_EXIT%
:failed
popd
echo Build script could not start the compiler.
if not defined PROJECTTABS_CI pause
exit /b 1
