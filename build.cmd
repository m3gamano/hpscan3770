@echo off
rem Builds everything with the C# compiler (and ilasm) that ship with Windows (.NET Framework 4.x). No SDK needed.
rem   bin\hpscan.exe          command-line scanner (HP's engine directly)
rem   src\twain\build.cmd     TWAIN data source  -> bin\twain\
rem   src\app\build.cmd       scanner app (HpScan3770.exe: scan, copy, buttons) -> bin\
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set ILASM=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\ilasm.exe
if not exist bin mkdir bin
"%CSC%" /nologo /optimize /platform:x64 /out:bin\hpscan.exe /doc:bin\hpscan.xml src\hpscan.cs || exit /b 1
echo Built bin\hpscan.exe
if exist src\twain\build.cmd ( call src\twain\build.cmd || exit /b 1 )
if exist src\app\build.cmd ( call src\app\build.cmd || exit /b 1 )
if exist src\msi\build.cmd ( call src\msi\build.cmd || exit /b 1 )
exit /b 0