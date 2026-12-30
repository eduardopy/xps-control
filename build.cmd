@echo off
rem Builds XpsControl.exe with the C# compiler that Windows includes. Downloads nothing, needs no admin rights.
setlocal
pushd "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo The Windows C# compiler was not found at %CSC%
  goto end
)
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /win32manifest:app.manifest /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Management.dll /r:System.Xml.dll /r:Microsoft.CSharp.dll /out:XpsControl.exe Hardware.cs Settings.cs Extras.cs Updates.cs Automation.cs Battery.cs Controls.cs Ui.cs Restore.cs Admin.cs SelfTest.cs
if errorlevel 1 (echo Build failed. See the text above.) else (echo Built XpsControl.exe in this folder.)
:end
popd
pause
