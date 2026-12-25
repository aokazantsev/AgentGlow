@echo off
setlocal
set OUT=%~f1
if "%~1"=="" set OUT=%~dp0..\..\docs
cd /d "%~dp0..\.."
set WORK=%TEMP%\AgentGlowShotsBuild
if not exist "%WORK%" mkdir "%WORK%"
set SRCLIST=%WORK%\src.rsp
if exist "%SRCLIST%" del /f /q "%SRCLIST%"
for /r "%CD%\src" %%F in (*.cs) do if /i not "%%~nxF"=="AssemblyInfo.cs" echo "%%~fF">>"%SRCLIST%"
for %%F in ("%CD%\installer\setup\*.cs") do if /i not "%%~nxF"=="AssemblyInfo.cs" echo "%%~fF">>"%SRCLIST%"
set REFS=/r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.ServiceProcess.dll /r:System.Management.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:exe /platform:x64 /nowarn:0649 /main:AgentGlow.Screenshots /out:"%WORK%\AgentGlowShots.exe" /win32icon:src\app.ico %REFS% /resource:plugin\agentglow.js,AgentGlow.Plugin.js installer\common\*.cs tools\screenshots\*.cs @"%SRCLIST%"
if errorlevel 1 exit /b 1
copy /y src\app.config "%WORK%\AgentGlowShots.exe.config" >nul
"%WORK%\AgentGlowShots.exe" "%OUT%\."
exit /b %errorlevel%
