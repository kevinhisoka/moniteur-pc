@echo off
setlocal enabledelayedexpansion
cd /d "%~dp0"
set "DLL="
for %%f in (capteurs\*.dll) do set "DLL=!DLL! /resource:%%f,%%~nxf"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ /warn:4 /r:capteurs\LibreHardwareMonitorLib.dll!DLL! /win32manifest:app.manifest /out:Moniteur.exe Moniteur.cs
