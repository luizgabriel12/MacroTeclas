@echo off
echo ============================================
echo   Gerando AutoClicker Macro - Executavel
echo ============================================
echo.

REM Clean old build
if exist "dist" rmdir /s /q dist
if exist "build" rmdir /s /q build

echo [1/2] Gerando executavel com PyInstaller...
python -m PyInstaller ^
    --noconfirm ^
    --onefile ^
    --windowed ^
    --icon=icon.ico ^
    --name="AutoClicker Macro" ^
    --add-data="icon.ico;." ^
    main.py

echo.
if exist "dist\AutoClicker Macro.exe" (
    echo [OK] Executavel criado com sucesso!
    echo     Caminho: dist\AutoClicker Macro.exe
) else (
    echo [ERRO] Falha ao criar o executavel.
    pause
    exit /b 1
)

echo.
echo ============================================
echo   Pronto! O executavel esta em: dist\
echo   Voce pode executar diretamente ou
echo   compilar installer.iss com Inno Setup
echo   para gerar um instalador.
echo ============================================
echo.
pause
