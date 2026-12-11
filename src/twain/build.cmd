@echo off
setlocal
cd /d "%~dp0\..\.."
if not defined CSC set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not defined ILASM set "ILASM=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\ilasm.exe"
if not exist bin\twain mkdir bin\twain
"%CSC%" /nologo /target:library /platform:x64 /optimize+ /out:bin\twain\HpScan3770.Core.dll /doc:bin\twain\HpScan3770.Core.xml /r:System.Windows.Forms.dll /r:System.Drawing.dll src\common\*.cs src\twain\Ds.cs src\twain\UiForm.cs src\twain\Preview.cs
if errorlevel 1 exit /b 1
"%ILASM%" /nologo /quiet /DLL /X64 /PE64 /output=bin\twain\HpScan3770.ds src\twain\stub.il
if errorlevel 1 exit /b 1
"%CSC%" /nologo /target:exe /platform:x64 /out:bin\twain\twain-harness.exe src\twain\test\Harness.cs
if errorlevel 1 exit /b 1
"%CSC%" /nologo /target:exe /platform:x64 /out:bin\twain\fake-hpscan.exe src\twain\test\FakeScan.cs
if errorlevel 1 exit /b 1
if exist bin\hpscan.exe copy /y bin\hpscan.exe bin\twain\hpscan.exe >nul
echo TWAIN data source built: bin\twain\HpScan3770.ds
exit /b 0
