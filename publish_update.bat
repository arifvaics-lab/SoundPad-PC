@echo off
setlocal
echo Bumping version and building new release...
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$f = '%~dp0src\AutoUpdater.cs'; $c = Get-Content $f -Raw; " ^
  "if ($c -match 'CurrentVersion = \"(\d+)\.(\d+)\.(\d+)\"') { " ^
  "  $newVer = \"$($Matches[1]).$($Matches[2]).$([int]$Matches[3] + 1)\"; " ^
  "  $c = $c -replace 'CurrentVersion = \"\d+\.\d+\.\d+\"', \"CurrentVersion = `\"$newVer`\"\"; " ^
  "  Set-Content $f -Value $c -Encoding UTF8; " ^
  "  Write-Host \"New Version: $newVer\"; " ^
  "  $rel = '%~dp0release'; if (!(Test-Path $rel)) { New-Item -ItemType Directory -Path $rel | Out-Null }; " ^
  "  Set-Content \"$rel\version.txt\" -Value \"$newVer`r`nhttps://raw.githubusercontent.com/arifvaics-lab/SoundPad/main/release/Soundpad.exe\" -Encoding UTF8 " ^
  "}"

call "%~dp0build.bat"
if %ERRORLEVEL% neq 0 exit /b %ERRORLEVEL%

copy /y "%~dp0User\Soundpad.exe" "%~dp0release\Soundpad.exe" >nul
echo.
echo Release ready in: %~dp0release\
echo   - release\Soundpad.exe (User Edition)
echo   - release\version.txt  (Put your download URL on line 2)
endlocal
