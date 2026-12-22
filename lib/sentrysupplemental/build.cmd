@echo off
setlocal

rem this should point at the Android SDK root directory
if "%ANDROID_HOME%" == "" set ANDROID_HOME=%LOCALAPPDATA%\Android\Sdk

echo Starting C Build
pushd %~dp0

rem use the latest NDK installed, if not already specified
if "%ANDROID_NDK%" == "" for /f %%i in ('dir "%ANDROID_HOME%\ndk" /b /a:d /o:n') do (
    set "ANDROID_NDK=%ANDROID_HOME%\ndk\%%i"
)
if not exist "%ANDROID_NDK%\build\cmake\android.toolchain.cmake" (
    echo NDK not installed.
    exit /b 1
)
echo Using Android NDK at %ANDROID_NDK%

rem clear and recreate the output directories
if exist obj rmdir /q /s obj
if exist bin rmdir /q /s bin
mkdir obj
mkdir bin

rem compile for each ABI
cd obj
set basedir=%cd%
for %%i in (armeabi-v7a,arm64-v8a,x86,x86_64) do (
    echo Building %%i

    mkdir %basedir%\%%i
    cd %basedir%\%%i

    rem generate build files
    cmake ..\.. ^
        -DANDROID_ABI=%%i ^
        -DANDROID_PLATFORM=21 ^
        "-DANDROID_NDK=%ANDROID_NDK%" ^
        "-DCMAKE_TOOLCHAIN_FILE=%ANDROID_NDK%\build\cmake\android.toolchain.cmake" ^
        -G Ninja || exit /b 1

    rem build with Ninja
    ninja -v || exit /b 1
)

popd
echo C Build Complete
