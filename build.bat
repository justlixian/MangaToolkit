@echo off
cd /d "%~dp0"
echo Building MangaToolkit.exe ...
dotnet publish src\MangaToolkit\MangaToolkit.csproj --configuration Release --output dist
if errorlevel 1 goto :fail

echo.
echo Done. Your exe is dist\MangaToolkit.exe
echo For the Metadata screen put series.jsonl in the same folder as the exe.
pause
exit /b 0

:fail
echo.
echo Build failed - see the messages above.
pause
exit /b 1
