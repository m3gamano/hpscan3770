@echo off
rem Builds bin\msi\makemsi.exe (writes the MSI through msi.dll) and runs it: bin\HpScan3770.msi. The version comes from src\version.txt.
cd /d "%~dp0\..\.."
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist bin\msi mkdir bin\msi
"%CSC%" /nologo /optimize /platform:x64 /out:bin\msi\makemsi.exe /doc:bin\msi\makemsi.xml src\msi\*.cs || exit /b 1
bin\msi\makemsi.exe bin\HpScan3770.msi bin src\version.txt || exit /b 1
