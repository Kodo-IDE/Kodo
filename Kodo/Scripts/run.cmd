@rem Licensed under GPL-v3.0
@echo off
setlocal

for %%I in ("%~dp0..") do set "ROOT=%%~fI"
set "SRC=%ROOT%\Source"
set "BUILD=%SRC%\build"

rem Default install locations, so freshly installed tools work without reopening the terminal
set "PATH=%PATH%;%ProgramFiles%\CMake\bin"

call :need cmake Kitware.CMake || exit /b 1
call :msvc || exit /b 1

call :slint || exit /b 1

rem Always configure: it is quick once cached, and recovers from a failed first run.
echo [run] configuring...
cmake -S "%SRC%" -B "%BUILD%" -G "%MSVC_GENERATOR%" %MSVC_CONFIGURE_ARGS% -DCMAKE_BUILD_TYPE=Debug -DCMAKE_PREFIX_PATH="%SLINT%"
if errorlevel 1 (
    echo [run] configure failed
    exit /b 1
)

echo [run] building...
cmake --build "%BUILD%" %MSVC_BUILD_ARGS%
if errorlevel 1 (
    echo [run] build failed
    exit /b 1
)

echo [run] starting kodo
"%MSVC_EXE%" %*
exit /b %errorlevel%


rem ---- install a tool with winget if it is missing: %1=command %2=package id
:need
where %1 >nul 2>nul
if not errorlevel 1 exit /b 0
call :winget %2 || exit /b 1
where %1 >nul 2>nul
if not errorlevel 1 exit /b 0
echo [run] %1 still not found. Open a new terminal and run this again.
exit /b 1

:winget
where winget >nul 2>nul
if errorlevel 1 (
    echo [run] winget not found. Install "App Installer" from the Microsoft Store.
    exit /b 1
)
echo [run] installing %1...
winget install --id %1 -e --source winget --accept-package-agreements --accept-source-agreements %~2
exit /b %errorlevel%


rem ---- make sure Visual Studio 2022 C++ tools or a portable MSVC toolchain are available
:msvc
set "MSVC_GENERATOR=Visual Studio 17 2022"
set "MSVC_CONFIGURE_ARGS=-A x64"
set "MSVC_BUILD_ARGS=--config Debug --parallel"
set "MSVC_EXE=%BUILD%\Debug\kodo.exe"
set "PMVC_DIR="
set "VSDIR=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer"
call :findvs -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64
if defined VSPATH exit /b 0

for /d %%D in ("%LOCALAPPDATA%\portable\msvc\msvc-*") do (
    if exist "%%~fD\activate.cmd" if exist "%%~fD\VC\Tools\MSVC" if exist "%%~fD\Windows Kits\10\Include" set "PMVC_DIR=%%~fD"
)
if defined PMVC_DIR (
    echo [run] using portable MSVC from %PMVC_DIR%
    call "%PMVC_DIR%\activate.cmd"
    set "MSVC_GENERATOR=NMake Makefiles"
    set "MSVC_CONFIGURE_ARGS="
    set "MSVC_BUILD_ARGS="
    set "MSVC_EXE=%BUILD%\kodo.exe"
    exit /b 0
)

rem VS 2022 present but without C++: add the workload. Otherwise install Build Tools.
call :findvs
if defined VSPATH goto :addcpp

echo [run] installing Visual Studio 2022 Build Tools (several GB)...
winget install --id Microsoft.VisualStudio.2022.BuildTools -e --source winget --accept-package-agreements --accept-source-agreements --override "--wait --passive --norestart --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended"
goto :checkvs

:addcpp
echo [run] adding C++ tools to Visual Studio...
powershell -NoProfile -Command "Start-Process -Wait -Verb RunAs -FilePath (Join-Path $env:VSDIR 'setup.exe') -ArgumentList ('modify --installPath \"' + $env:VSPATH + '\" --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended --passive --norestart')"

:checkvs
call :findvs -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64
if defined VSPATH exit /b 0
echo [run] C++ tools still missing. A reboot may be needed, then run this again.
exit /b 1

:findvs
set "VSPATH="
if not exist "%VSDIR%\vswhere.exe" exit /b 0
"%VSDIR%\vswhere.exe" -latest -products * -version "[17.0,18.0)" %* -property installationPath > "%TEMP%\kodo_vs.txt"
set /p VSPATH=<"%TEMP%\kodo_vs.txt"
del "%TEMP%\kodo_vs.txt"
exit /b 0


rem ---- find Slint, and install the prebuilt release only if there is none
:slint
set "SLINT=%CMAKE_PREFIX_PATH%"
if defined SLINT exit /b 0
set "SLINT_VERSION=1.19.1"

rem Look for an existing copy first. The last match wins, so your own folder is preferred.
for /d %%D in ("%LOCALAPPDATA%\Kodo\slint-cpp-1.19*" "%ProgramFiles%\Slint-cpp*1.19*" "%USERPROFILE%\slint-cpp-1.19*") do (
    if exist "%%~fD\lib\cmake\Slint\SlintConfig.cmake" set "SLINT=%%~fD"
)
if defined SLINT (
    echo [run] using existing Slint
    exit /b 0
)
set "SLINT=%LOCALAPPDATA%\Kodo\slint-cpp-%SLINT_VERSION%"

echo [run] downloading Slint %SLINT_VERSION%...
set "SLINT_SETUP=%TEMP%\Slint-cpp-%SLINT_VERSION%-win64-MSVC-AMD64.exe"
curl.exe -fL -o "%SLINT_SETUP%" https://github.com/slint-ui/slint/releases/download/v%SLINT_VERSION%/Slint-cpp-%SLINT_VERSION%-win64-MSVC-AMD64.exe
if errorlevel 1 (
    echo [run] Slint download failed
    exit /b 1
)
rem NSIS installer: /S is silent, /D must come last and stay unquoted
powershell -NoProfile -Command "Start-Process -Wait -Verb RunAs -FilePath $env:SLINT_SETUP -ArgumentList ('/S /D=' + $env:SLINT)"
del "%SLINT_SETUP%"
if exist "%SLINT%\lib\cmake\Slint\SlintConfig.cmake" exit /b 0
echo [run] Slint install failed
exit /b 1