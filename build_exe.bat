@echo off
cd /d "%~dp0"
python -c "from pathlib import Path; import icon_gen; icon_gen.create_zapret_ico(Path('zapret_menu.ico'))"
pyinstaller --noconfirm --onefile --windowed --uac-admin --icon zapret_menu.ico --name ZapretMenu zapret_menu.pyw
echo.
echo Done! Output: dist\ZapretMenu.exe
pause
