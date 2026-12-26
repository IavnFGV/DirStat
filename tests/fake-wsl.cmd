@echo off
rem Answers instead of wsl.exe, to repeat a failure from a report: set BUSY_SUNFLOWER_WSL to this file.
rem FAKE_WSL_DELAY - seconds before every answer. FAKE_WSL_EXIT - the agent ends at once with this code.
if defined FAKE_WSL_DELAY %SystemRoot%\System32\ping.exe -n %FAKE_WSL_DELAY% 127.0.0.1 >nul & %SystemRoot%\System32\ping.exe -n 2 127.0.0.1 >nul
if "%~1"=="--version" echo WSL version: 9.9.9.0& exit /b 0
if "%~1"=="--list" echo Garden& exit /b 0
if "%~4"=="wslpath" echo /mnt/garden& exit /b 0
if defined FAKE_WSL_EXIT exit %FAKE_WSL_EXIT%
rem The agent works until its input is closed.
%SystemRoot%\System32\more.com >nul
exit /b 0
