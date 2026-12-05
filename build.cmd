@echo off
rem Builds Win7Tablet.exe with the C# compiler that ships with the .NET Framework 4.x.
rem Every file in assets\ is embedded into the exe; assets\app.ico is also the exe icon.
setlocal
cd /d "%~dp0"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
if not exist "%FW%\csc.exe" set FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319
if not exist bin mkdir bin
if not exist obj mkdir obj

rem One /resource line per asset, named by file name (e.g. TipRes_50590.png).
(for %%f in (assets\*.png assets\*.ico) do @echo /resource:"%%f",%%~nxf) > obj\resources.rsp

"%FW%\csc.exe" /nologo /target:winexe /platform:anycpu /optimize+ /out:bin\Win7Tablet.exe ^
  /win32icon:assets\app.ico ^
  /lib:"%FW%\WPF" ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  /r:UIAutomationClient.dll /r:UIAutomationTypes.dll /r:WindowsBase.dll ^
  @obj\resources.rsp src\*.cs
if errorlevel 1 exit /b 1
echo Built bin\Win7Tablet.exe
