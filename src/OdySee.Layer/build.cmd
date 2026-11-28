@echo off
rem Builds the OdySee in-game layer (bin\x64\dxgi.dll). Needs only the Visual Studio C++ build tools: no Leia SDK.
rem At run time it uses the LeiaSR runtime installed by the Samsung Odyssey 3D Hub (C:\Program Files\LeiaSR\Platform\bin).
setlocal
set "HERE=%~dp0"
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq delims=" %%i in (`call "%VSWHERE%" -latest -products * -property installationPath`) do set "VS=%%i"
if not defined VS (echo Visual Studio C++ build tools not found & exit /b 1)
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
set "OUT=%HERE%bin\x64"
set "OBJ=%HERE%obj\x64"
if not exist "%OUT%" mkdir "%OUT%"
if not exist "%OBJ%" mkdir "%OBJ%"
ml64 /nologo /c /Fo"%OBJ%\Forward.obj" "%HERE%Forward.asm" || exit /b 1
cl /nologo /LD /O2 /EHsc /MT /std:c++17 /W3 /DNOMINMAX /DUNICODE /D_UNICODE ^
  "%HERE%Layer.cpp" "%HERE%SrRuntime.cpp" "%HERE%Weave11.cpp" "%HERE%Weave12.cpp" "%HERE%Bridges.cpp" "%OBJ%\Forward.obj" ^
  /Fo"%OBJ%\\" /Fe"%OUT%\dxgi.dll" /link /DEF:"%HERE%dxgi.def" /NODEFAULTLIB:dxgi.lib user32.lib kernel32.lib || exit /b 1
echo built %OUT%\dxgi.dll
