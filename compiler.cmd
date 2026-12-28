@echo off
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ /warn:4 /r:capteurs\LibreHardwareMonitorLib.dll /win32manifest:app.manifest /out:Moniteur.exe Moniteur.cs
