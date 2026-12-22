@rem Licensed under GPL-v3.0
@echo off

setlocal

set "ROOT=%~dp0.."
set "SRC=%ROOT%\Source"
set "BUILD=%SRC%\build"
set "SLINT=C:\Users\ayden\slint-cpp-1.19.1"

set "CMAKE=cmake"
where cmake >nul 2>nul
if errorlevel 1 set "CMAKE=C:\Program Files\CMake\bin\cmake.exe"

if not exist "%BUILD%\CMakeCache.txt" (
    echo [run] first time, configuring...
    "%CMAKE%" -S "%SRC%" -B "%BUILD%" -G "Visual Studio 17 2022" -A x64 -DCMAKE_PREFIX_PATH="%SLINT%"
    if errorlevel 1 (
        echo [run] configure failed
        exit /b 1
    )
)

echo [run] building...
"%CMAKE%" --build "%BUILD%" --config Debug
if errorlevel 1 (
    echo [run] build failed
    exit /b 1
)

echo [run] starting kodo
"%BUILD%\Debug\kodo.exe" %*
