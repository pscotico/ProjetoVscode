@echo off
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" goto semcsc

"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /win32manifest:app.manifest /out:VSCodeOverlay.exe /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll src\*.cs
if errorlevel 1 goto erro

echo.
echo Compilado com sucesso: VSCodeOverlay.exe
pause
exit /b 0

:semcsc
echo Compilador do .NET Framework 4 nao encontrado.
pause
exit /b 1

:erro
echo.
echo A compilacao falhou. Copie as mensagens acima. Se o Overlay estiver aberto, feche-o e tente de novo.
pause
exit /b 1
