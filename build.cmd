@echo off
cd /d "%~dp0"
set CSC="%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /optimize+ /warnaserror+ /win32icon:rzmouse.ico
%CSC% /out:rzmouse.exe rzmouse.cs mouse.cs version.cs || exit /b 1
rem The tray app contains rzmouse.exe so it can update an older copy in its folder.
%CSC% /target:winexe /resource:rzmouse.ico /resource:rzmouse.exe /out:rzmouse-tray.exe tray.cs controls.cs install.cs update.cs mouse.cs razer.cs version.cs || exit /b 1
