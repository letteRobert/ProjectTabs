@echo off
setlocal
pushd "%~dp0"
call build.cmd
if errorlevel 1 goto failed
set "FX=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%FX%\csc.exe" set "FX=%WINDIR%\Microsoft.NET\Framework\v4.0.30319"
"%FX%\csc.exe" /nologo /optimize+ /target:winexe /out:dist\v3.5\ProjectTabs-Setup-v3.5.exe /resource:dist\v3.5\ProjectTabs.exe,ProjectTabs.exe /reference:"%FX%\System.Windows.Forms.dll" /reference:"%FX%\Microsoft.CSharp.dll" installer\Setup.cs src\FolderDefaults.cs
if errorlevel 1 goto failed
popd
exit /b 0
:failed
popd
exit /b 1
