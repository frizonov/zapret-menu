@echo off
setlocal
set CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set WPF=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\WPF
if not exist "%CSC%" (
    echo .NET Framework 4.x csc.exe not found at %CSC%
    exit /b 1
)
"%CSC%" /nologo /target:winexe /optimize+ ^
  /win32icon:assets\zapret.ico ^
  /r:System.Drawing.dll ^
  /r:System.Windows.Forms.dll ^
  /r:System.Xaml.dll ^
  /r:"%WPF%\PresentationFramework.dll" ^
  /r:"%WPF%\PresentationCore.dll" ^
  /r:"%WPF%\WindowsBase.dll" ^
  /out:ZapretMenu.exe ^
  ZapretMenu.cs

if %errorlevel% neq 0 exit /b %errorlevel%
echo Built ZapretMenu.exe successfully.
