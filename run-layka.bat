@echo off
setlocal
cd /d "%~dp0"
title Layka

set "LAYKA_DOTNET=%USERPROFILE%\.dotnet\dotnet.exe"
if not exist "%LAYKA_DOTNET%" set "LAYKA_DOTNET=dotnet"
if exist "%~dp0.tools\dotnet\dotnet.exe" set "LAYKA_DOTNET=%~dp0.tools\dotnet\dotnet.exe"
if not defined LAYKA_LLAMA_SERVER (
  if exist "%~dp0.tools\prism-llama\llama-server.exe" (
    set "LAYKA_LLAMA_SERVER=%~dp0.tools\prism-llama\llama-server.exe"
  ) else if exist "%~dp0..\..\llama-VULKAN\llama-server.exe" (
    set "LAYKA_LLAMA_SERVER=%~dp0..\..\llama-VULKAN\llama-server.exe"
  ) else if exist "%~dp0..\..\llama\llama-server.exe" (
    set "LAYKA_LLAMA_SERVER=%~dp0..\..\llama\llama-server.exe"
  )
)
if not defined LAYKA_LLAMA_MODEL if exist "%~dp0..\..\Models\Ternary-Bonsai-2-27B-PQ2_0.gguf" set "LAYKA_LLAMA_MODEL=%~dp0..\..\Models\Ternary-Bonsai-2-27B-PQ2_0.gguf"

rem Portable downloads contain the ready executable. No SDK or rebuild is needed.
if exist "%~dp0layka.exe" (
  start "" "%~dp0layka.exe" %*
  exit /b
)
if exist "%~dp0portable\layka.exe" (
  start "" "%~dp0portable\layka.exe" %*
  exit /b
)
if exist "%~dp0dist\agent-win-x64\layka.exe" (
  start "" "%~dp0dist\agent-win-x64\layka.exe" %*
  exit /b
)
if exist "%~dp0dist\portable-win-x64\layka.exe" (
  start "" "%~dp0dist\portable-win-x64\layka.exe" %*
  exit /b
)
rem Source checkout fallback; build products stay excluded from Git.
"%LAYKA_DOTNET%" run --project "src\Layka.App\Layka.App.csproj" --configuration Release
if errorlevel 1 (
  echo.
  echo Layka could not start. Make sure the .NET 10 SDK is installed.
  pause
)
