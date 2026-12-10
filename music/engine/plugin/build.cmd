@echo off
rem junimo-vst3.exe, the VST3 host (DESIGN.md), for Windows; for Macs see the Makefile. Needs the C++ tools of Visual Studio
rem (or its Build Tools) and the SDK: run fetch_sdk.sh in Git's bash first.
rem   build             -^> ..\..\out\junimo-vst3.exe
setlocal
cd /d "%~dp0"
rem (Visual Studio's usual command prompt is set up for 32-bit programs, and those can't load 64-bit plug-ins)
if "%VSCMD_ARG_TGT_ARCH%"=="x64" goto compile
set "WHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq delims=" %%v in (`"%WHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do call "%%v\VC\Auxiliary\Build\vcvars64.bat" >nul
if not "%VSCMD_ARG_TGT_ARCH%"=="x64" echo Visual Studio's 64-bit C++ tools aren't installed & exit /b 1

:compile
set FLAGS=/nologo /c /MP /O2 /MT /EHsc /std:c++17 /utf-8 /DRELEASE=1 /DNDEBUG=1 /DUNICODE /D_UNICODE /DNOMINMAX /D_CRT_SECURE_NO_WARNINGS /Isdk
set LIBS=user32.lib gdi32.lib ole32.lib shell32.lib uuid.lib avrt.lib winmm.lib
set OUT=..\..\out
if exist build-win rd /s /q build-win
md build-win\host build-win\test
if not exist %OUT% md %OUT%
cl %FLAGS% /Fobuild-win\host\ @host.txt system_win.cpp @sdk.txt sdk\public.sdk\source\vst\hosting\module_win32.cpp sdk\public.sdk\source\common\threadchecker_win32.cpp || exit /b 1
rc /nologo /fobuild-win\host\system_win.res system_win.rc || exit /b 1
link /nologo /subsystem:windows /entry:mainCRTStartup /manifest:embed /manifestinput:system_win.manifest /out:%OUT%\junimo-vst3.exe build-win\host\*.obj build-win\host\system_win.res %LIBS% || exit /b 1
if "%1"=="test" call tests.cmd
