@echo off
rem Builds bin\HpScan3770.exe (scanner app (Scan and Config tabs), button handler, WIA registration) with the Windows C# compiler.
cd /d "%~dp0\..\.."
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist bin mkdir bin
"%CSC%" /nologo /optimize /target:winexe /platform:anycpu /out:bin\HpScan3770.exe /doc:bin\HpScan3770.xml ^
  /r:System.dll /r:System.Xaml.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll ^
  /r:Microsoft.CSharp.dll /r:Microsoft.VisualBasic.dll /r:%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\WPF\PresentationCore.dll /r:%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\WPF\WindowsBase.dll ^
  src\app\*.cs src\common\*.cs || exit /b 1
echo Built bin\HpScan3770.exe
