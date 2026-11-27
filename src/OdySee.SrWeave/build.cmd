@echo off
rem Builds OdySeeSrWeave.dll. Needs only the Visual Studio C++ build tools: no Leia SDK, headers or import libraries.
rem At run time the shim uses the LeiaSR runtime installed by the Samsung Odyssey 3D Hub (C:\Program Files\LeiaSR\Platform\bin).
setlocal
set "HERE=%~dp0"
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
rem (the message "vswhere.exe not found" printed by this line is harmless: cmd retries the call and VS is still found)
for /f "usebackq delims=" %%i in (`call "%VSWHERE%" -latest -products * -property installationPath`) do set "VS=%%i"
if not defined VS (echo Visual Studio C++ build tools not found & exit /b 1)
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
if not exist "%HERE%bin" mkdir "%HERE%bin"
cl /nologo /LD /O2 /EHsc /MD /std:c++17 /DNOMINMAX "%HERE%OdySeeSrWeave.cpp" /Fo"%HERE%bin\\" /Fe"%HERE%bin\OdySeeSrWeave.dll" /link d3d11.lib || exit /b 1
echo built %HERE%bin\OdySeeSrWeave.dll
