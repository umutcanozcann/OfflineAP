@echo off
chcp 1254 >nul
setlocal EnableExtensions
title OfflineAP Kaldirma

net session >nul 2>&1
if errorlevel 1 (
    powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs -Wait"
    exit /b 0
)

set "HEDEF=%~dp0"
if "%HEDEF:~-1%"=="\" set "HEDEF=%HEDEF:~0,-1%"

echo.
echo   OfflineAP kaldiriliyor: %HEDEF%
echo.

taskkill /IM OfflineAP.exe /F >nul 2>&1

rem Yayindaki erisim noktasini ve guvenlik duvari kuralini kapat
netsh wlan stop hostednetwork >nul 2>&1
netsh advfirewall firewall delete rule name="OfflineAP - Allow All Inbound" >nul 2>&1

del /q "%ProgramData%\Microsoft\Windows\Start Menu\Programs\OfflineAP.lnk" >nul 2>&1
del /q "%PUBLIC%\Desktop\OfflineAP.lnk" >nul 2>&1
reg delete "HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\OfflineAP" /f >nul 2>&1

echo   Ayarlar ve gunlukler silinmedi: %APPDATA%\OfflineAP
echo.
echo   Kaldirma tamamlandi. Klasor birkac saniye icinde silinecek.
timeout /t 3 >nul

rem Kendi klasorunu sil (bu betik calisirken silinemedigi icin ayri surecte)
start "" /min cmd /c "timeout /t 2 >nul & rd /s /q ""%HEDEF%"""
exit /b 0
