@echo off
rem Build "Eazy Relay.exe" (C# / .NET Framework 4.x, no external dependencies)
setlocal
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [build] csc.exe not found. .NET Framework 4.x is required.
  exit /b 1
)

"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 ^
  /win32icon:"assets\eazy.ico" ^
  /win32manifest:"src\app.manifest" ^
  /resource:assets\eazy.ico,eazy.ico ^
  /resource:assets\eazy-off.ico,eazy-off.ico ^
  /resource:assets\eazy-logo.png,eazy-logo.png ^
  /r:System.Windows.Forms.dll ^
  /r:System.Drawing.dll ^
  /r:System.Net.Http.dll ^
  /r:System.Web.Extensions.dll ^
  /out:"Eazy Relay.exe" ^
  src\*.cs

if errorlevel 1 (
  echo [build] failed.
  exit /b 1
)
echo [build] ok: Eazy Relay.exe
