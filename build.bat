@echo off
set CSC="C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set WPF=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF
set SRC=%~dp0BreakRoomBrawl.cs
if not exist "%SRC%" set SRC=C:\Users\Admin\.gemini\antigravity\scratch\page-brawl-desktop\BreakRoomBrawl.cs
if not exist "%SRC%" (
  echo Could not find BreakRoomBrawl.cs.
  pause
  exit /b 1
)
taskkill /f /im BreakRoomBrawl.exe >nul 2>&1
ping -n 2 127.0.0.1 >nul
%CSC% /nologo /target:winexe /optimize+ /out:"%~dp0BreakRoomBrawl.exe" /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:"%WPF%\UIAutomationClient.dll" /r:"%WPF%\UIAutomationTypes.dll" /r:"%WPF%\WindowsBase.dll" "%SRC%"
if errorlevel 1 (
  echo Build failed.
  pause
  exit /b 1
)
echo Built %~dp0BreakRoomBrawl.exe
start "" "%~dp0BreakRoomBrawl.exe"
