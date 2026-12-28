@echo off
rem Builds RDP Manager (portable) and its installer. Needs the .NET 10 SDK.
rem Output: out\RDP_Manager\ (portable app) and out\RDP_Manager_Setup.exe
cd /d "%~dp0"

dotnet publish RdpManager\RdpManager.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:PublishReadyToRun=true -o RdpManager\dist || goto :fail
dotnet publish Installer\RdpManagerSetup.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o Installer\dist || goto :fail

if not exist "out\RDP_Manager" mkdir "out\RDP_Manager"
copy /y RdpManager\dist\RdpManager.exe   "out\RDP_Manager\" >nul || goto :fail
copy /y RdpManager\dist\backdrop.frames  "out\RDP_Manager\" >nul || goto :fail
copy /y RdpManager\dist\backdrop.png     "out\RDP_Manager\" >nul || goto :fail
copy /y Installer\dist\RDP_Manager_Setup.exe "out\" >nul || goto :fail

echo.
echo Done: out\RDP_Manager_Setup.exe and out\RDP_Manager\RdpManager.exe
if not "%~1"=="/nopause" pause
exit /b 0

:fail
echo.
echo BUILD FAILED
if not "%~1"=="/nopause" pause
exit /b 1
