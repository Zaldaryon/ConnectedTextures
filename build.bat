@echo off
setlocal EnableDelayedExpansion
chcp 65001 >NUL 2>&1

if not defined VINTAGE_STORY (
    for %%D in (
        "C:\Games\VintageStory"
        "C:\Program Files\Vintage Story"
        "%USERPROFILE%\Games\vintagestory"
    ) do (
        if not defined VINTAGE_STORY (
            if exist "%%~D\VintagestoryAPI.dll" set "VINTAGE_STORY=%%~D"
        )
    )
)
if not defined VINTAGE_STORY (
    echo Error: Vintage Story installation not found (need VintagestoryAPI.dll^)
    echo Set the VINTAGE_STORY environment variable to the game folder.
    exit /b 1
)
echo Vintage Story: %VINTAGE_STORY%

if exist bin rmdir /s /q bin

dotnet build ConnectedTextures.csproj --configuration Release --verbosity quiet > build_output.txt 2>&1
set BUILD_EXIT=%ERRORLEVEL%

findstr /C:"warning" /C:"error" /C:"Error" /C:"Warning" build_output.txt 2>NUL || echo.
del build_output.txt 2>NUL || echo.

if %BUILD_EXIT% EQU 0 (
    set "MOD_VERSION="
    for /f "usebackq delims=" %%v in (`powershell -NoProfile -Command "(Get-Content 'modinfo.json' | ConvertFrom-Json).version"`) do (
        set "MOD_VERSION=%%v"
    )

    set "ZIP_NAME=ConnectedTextures.zip"
    if defined MOD_VERSION (
        set "ZIP_NAME=ConnectedTextures-!MOD_VERSION!.zip"
        if exist "bin\ConnectedTextures.zip" (
            ren "bin\ConnectedTextures.zip" "!ZIP_NAME!" >NUL 2>&1 || echo.
        )
    )

    if exist "bin\!ZIP_NAME!" (
        if exist "%APPDATA%\VintagestoryData\Mods" (
            del "%APPDATA%\VintagestoryData\Mods\ConnectedTextures*.zip" 2>NUL || echo.
            copy "bin\!ZIP_NAME!" "%APPDATA%\VintagestoryData\Mods\" >NUL 2>&1 || echo.
            echo Installed: %APPDATA%\VintagestoryData\Mods\!ZIP_NAME!
        )
        echo Build complete: bin\!ZIP_NAME!
    ) else (
        echo Error: Zip package not found
        exit /b 1
    )
) else (
    echo Build failed!
    exit /b 1
)
