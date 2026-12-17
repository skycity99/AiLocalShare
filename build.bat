@echo off
setlocal EnableExtensions EnableDelayedExpansion
chcp 65001 >nul 2>&1

title AiLocalShare Build Tool

set "ROOT_DIR=%~dp0"
if "%ROOT_DIR:~-1%"=="\" set "ROOT_DIR=%ROOT_DIR:~0,-1%"
set "SLN_PATH=%ROOT_DIR%\AiLocalShare.sln"
set "APP_PROJ=%ROOT_DIR%\src\AiLocalShare.App\AiLocalShare.App.csproj"
set "TEST_PROJ=%ROOT_DIR%\tests\AiLocalShare.Tests\AiLocalShare.Tests.csproj"
set "OUT_DIR=%ROOT_DIR%\dist"

echo ========================================================================
echo   AiLocalShare - Auto Environment Detection ^& Build System
echo ========================================================================
echo.

:: 1. Detect Windows SDK from Registry (KitsRoot10)
set "WINSDK_ROOT="
set "WINSDK_VER="
for %%K in (
    "HKLM\SOFTWARE\Microsoft\Windows Kits\Installed Roots"
    "HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots"
) do (
    if not defined WINSDK_ROOT (
        for /f "tokens=2,*" %%A in ('reg query %%K /v KitsRoot10 2^>nul ^| findstr /i "KitsRoot10"') do (
            set "WINSDK_ROOT=%%B"
        )
    )
)

if defined WINSDK_ROOT (
    if exist "%WINSDK_ROOT%Include" (
        for /f "delims=" %%D in ('dir /b /ad /on "%WINSDK_ROOT%Include\10.*" 2^>nul') do (
            set "WINSDK_VER=%%D"
        )
    )
)

if not defined WINSDK_ROOT (
    for %%P in ("%ProgramFiles(x86)%\Windows Kits\10" "%ProgramFiles%\Windows Kits\10" "D:\Windows Kits\10") do (
        if not defined WINSDK_ROOT if exist "%%~P\Include" (
            set "WINSDK_ROOT=%%~P\"
            for /f "delims=" %%D in ('dir /b /ad /on "%%~P\Include\10.*" 2^>nul') do (
                set "WINSDK_VER=%%D"
            )
        )
    )
)

if defined WINSDK_ROOT (
    echo [OK] Windows SDK Root   : !WINSDK_ROOT!
    if defined WINSDK_VER (
        echo [OK] Windows SDK Ver    : !WINSDK_VER!
        set "WindowsSdkDir=!WINSDK_ROOT!"
        set "WindowsSDKVersion=!WINSDK_VER!\"
    ) else (
        echo [WARN] Windows SDK Include folder empty or no 10.* version found.
    )
) else (
    echo [INFO] Standalone Windows Kits 10 not found; using .NET WPF targeting pack.
)

:: 2. Detect .NET SDK
set "DOTNET_EXE="
for /f "delims=" %%I in ('where dotnet 2^>nul') do (
    if not defined DOTNET_EXE set "DOTNET_EXE=%%I"
)
if not defined DOTNET_EXE if exist "%ProgramFiles%\dotnet\dotnet.exe" set "DOTNET_EXE=%ProgramFiles%\dotnet\dotnet.exe"

set "DOTNET_VER="
if defined DOTNET_EXE (
    for /f "delims=" %%V in ('"!DOTNET_EXE!" --version 2^>nul') do set "DOTNET_VER=%%V"
    echo [OK] .NET CLI           : !DOTNET_EXE! ^(SDK !DOTNET_VER!^)
) else (
    echo [WARN] dotnet.exe not found!
)

:: 3. Detect Visual Studio / MSBuild via vswhere
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
set "VS_PATH="
set "MSBUILD_EXE="
if exist "%VSWHERE%" (
    for /f "delims=" %%P in ('"%VSWHERE%" -latest -products * -requires Microsoft.Component.MSBuild -property installationPath 2^>nul') do (
        set "VS_PATH=%%P"
    )
    for /f "delims=" %%M in ('"%VSWHERE%" -latest -products * -requires Microsoft.Component.MSBuild -find MSBuild\**\Bin\MSBuild.exe 2^>nul') do (
        if not defined MSBUILD_EXE set "MSBUILD_EXE=%%M"
    )
)

if defined VS_PATH echo [OK] Visual Studio      : %VS_PATH%
if defined MSBUILD_EXE echo [OK] MSBuild            : %MSBUILD_EXE%

if not defined DOTNET_EXE if not defined MSBUILD_EXE (
    echo.
    echo [ERROR] Neither .NET SDK nor MSBuild was found on this machine.
    pause
    exit /b 1
)

echo.

:: Support direct CLI argument mode: build.bat debug | release | single | selfcontained | test | clean
if not "%~1"=="" (
    set "CHOICE=%~1"
    goto :dispatch
)

:menu
echo Select build configuration:
echo   [1] Debug              ^(Framework-dependent, PDB symbols^)
echo   [2] Release            ^(Optimized, Framework-dependent^)
echo   [3] Single EXE         ^(Framework-dependent single file, win-x64^)
echo   [4] Single EXE         ^(Self-contained zero-dependency, win-x64^)
echo   [5] Run Unit Tests     ^(AiLocalShare.Tests^)
echo   [6] Build ^& Run App    ^(Debug^)
echo   [7] Clean Outputs      ^(bin / obj / dist^)
echo   [0] Exit
echo.
set /p "CHOICE=Enter choice [0-7]: "

:dispatch
if "%CHOICE%"=="1" goto :build_debug
if /i "%CHOICE%"=="debug" goto :build_debug

if "%CHOICE%"=="2" goto :build_release
if /i "%CHOICE%"=="release" goto :build_release

if "%CHOICE%"=="3" goto :build_single_fd
if /i "%CHOICE%"=="single" goto :build_single_fd

if "%CHOICE%"=="4" goto :build_single_sc
if /i "%CHOICE%"=="selfcontained" goto :build_single_sc
if /i "%CHOICE%"=="release-single" goto :build_single_sc

if "%CHOICE%"=="5" goto :run_tests
if /i "%CHOICE%"=="test" goto :run_tests

if "%CHOICE%"=="6" goto :build_and_run
if /i "%CHOICE%"=="run" goto :build_and_run

if "%CHOICE%"=="7" goto :clean
if /i "%CHOICE%"=="clean" goto :clean

if "%CHOICE%"=="0" exit /b 0
echo Invalid selection: %CHOICE%
echo.
if not "%~1"=="" exit /b 1
goto :menu

:build_debug
echo.
echo [BUILD] Building Debug...
"%DOTNET_EXE%" build "%APP_PROJ%" -c Debug -o "%OUT_DIR%\debug"
if errorlevel 1 goto :fail
echo [SUCCESS] Debug output: %OUT_DIR%\debug\AiLocalShare.exe
goto :done

:build_release
echo.
echo [BUILD] Building Release...
"%DOTNET_EXE%" build "%APP_PROJ%" -c Release -o "%OUT_DIR%\release"
if errorlevel 1 goto :fail
echo [SUCCESS] Release output: %OUT_DIR%\release\AiLocalShare.exe
goto :done

:build_single_fd
echo.
echo [BUILD] Publishing Single EXE (Framework-Dependent, win-x64)...
"%DOTNET_EXE%" publish "%APP_PROJ%" -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o "%OUT_DIR%\single-fd"
if errorlevel 1 goto :fail
echo [SUCCESS] Output: %OUT_DIR%\single-fd\AiLocalShare.exe
goto :done

:build_single_sc
echo.
echo [BUILD] Publishing Single EXE (Self-Contained, win-x64)...
"%DOTNET_EXE%" publish "%APP_PROJ%" -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o "%OUT_DIR%\single-selfcontained"
if errorlevel 1 goto :fail
echo [SUCCESS] Output: %OUT_DIR%\single-selfcontained\AiLocalShare.exe
goto :done

:run_tests
echo.
echo [TEST] Running AiLocalShare.Tests...
"%DOTNET_EXE%" run --project "%TEST_PROJ%" -c Debug
if errorlevel 1 goto :fail
goto :done

:build_and_run
echo.
echo [BUILD] Building Debug...
"%DOTNET_EXE%" build "%APP_PROJ%" -c Debug -o "%OUT_DIR%\debug"
if errorlevel 1 goto :fail
echo [RUN] Starting AiLocalShare.exe...
start "" "%OUT_DIR%\debug\AiLocalShare.exe"
goto :done

:clean
echo.
echo [CLEAN] Cleaning solution and dist folder...
"%DOTNET_EXE%" clean "%SLN_PATH%" -c Debug
"%DOTNET_EXE%" clean "%SLN_PATH%" -c Release
if exist "%OUT_DIR%" rmdir /s /q "%OUT_DIR%"
for /d /r "%ROOT_DIR%\src" %%D in (bin obj) do if exist "%%D" rmdir /s /q "%%D"
for /d /r "%ROOT_DIR%\tests" %%D in (bin obj) do if exist "%%D" rmdir /s /q "%%D"
echo [SUCCESS] Clean complete.
goto :done

:fail
echo.
echo [FAILED] Build/Test failed with error code %ERRORLEVEL%.
if "%~1"=="" pause
exit /b 1

:done
echo.
if "%~1"=="" (
    set "CHOICE="
    goto :menu
)
exit /b 0
