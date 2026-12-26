@echo off
rem Baut CursorWechsler.exe mit dem in Windows enthaltenen Compiler (.NET Framework 4.x).
setlocal
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /codepage:65001 /win32icon:src\app.ico /win32manifest:src\app.manifest /out:CursorWechsler.exe /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Core.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll src\CursorWechsler.cs
set RESULT=%ERRORLEVEL%
if not "%RESULT%"=="0" (echo Fehler beim Bauen.) else (echo Fertig: CursorWechsler.exe)
if not defined CI pause
exit /b %RESULT%
