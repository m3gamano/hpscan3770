@echo off
rem Builds everything with the C# compiler that ships with Windows (.NET Framework 4.x). No SDK needed.
rem   bin\hpscan.exe          command-line scanner (HP's engine directly)
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist bin mkdir bin
"%CSC%" /nologo /optimize /platform:x64 /out:bin\hpscan.exe /doc:bin\hpscan.xml src\hpscan.cs || exit /b 1
echo Built bin\hpscan.exe
exit /b 0