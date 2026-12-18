@echo off
setlocal
set "VT7_MODE=-SelfTest"
if "%~1"=="" goto run
if /i "%~1"=="--self-test" goto run
if /i "%~1"=="--verify-only" set "VT7_MODE=-VerifyOnly"
if /i "%~1"=="--verify-only" goto run
if /i "%~1"=="--fixture" set "VT7_MODE="
if /i "%~1"=="--fixture" goto run
:usage
echo Usage: RUN-SSHNET-STABLE.cmd [--self-test ^| --verify-only ^| --fixture]
exit /b 2
:run
if not "%~2"=="" goto usage
set "VT7_LOGS=%~dp0Logs"
if defined VT7_TEST_OUTPUT_DIRECTORY set "VT7_LOGS=%VT7_TEST_OUTPUT_DIRECTORY%"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Test-VT7SshStartupStalls.ps1" -StableQualification -BinaryDirectory "%~dp0." -OutputDirectory "%VT7_LOGS%" %VT7_MODE%
set "VT7_RESULT=%ERRORLEVEL%"
echo VT7 SSH.NET stable qualification returned %VT7_RESULT%.
if not defined VT7_TEST_NO_PAUSE pause
exit /b %VT7_RESULT%
