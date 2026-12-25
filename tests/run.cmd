@echo off
setlocal
cd /d "%~dp0.."
if not exist tests\obj mkdir tests\obj
set SRCLIST=%~dp0obj\src.rsp
if exist "%SRCLIST%" del /f /q "%SRCLIST%"
for /r "%~dp0..\src" %%F in (*.cs) do if /i not "%%~nxF"=="AssemblyInfo.cs" echo "%%~fF">>"%SRCLIST%"
for %%F in ("%~dp0..\installer\setup\*.cs") do if /i not "%%~nxF"=="AssemblyInfo.cs" echo "%%~fF">>"%SRCLIST%"
set REFS=/r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.ServiceProcess.dll /r:System.Management.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:exe /platform:x64 /nowarn:0649 /main:AgentGlow.Tests /out:tests\obj\AgentGlowTests.exe %REFS% /resource:plugin\agentglow.js,AgentGlow.Plugin.js installer\common\*.cs tests\*.cs @"%SRCLIST%"
if errorlevel 1 exit /b 1
tests\obj\AgentGlowTests.exe "%~dp0records"
