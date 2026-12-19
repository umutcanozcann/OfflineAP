@echo off
chcp 1254 >nul
setlocal EnableExtensions
title OfflineAP Kurulumu

rem Yonetici degilse kendini yukselt (IExpress gecici klasoru silinmesin diye -Wait ile)
net session >nul 2>&1
if errorlevel 1 (
    echo Yonetici izni isteniyor...
    powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs -Wait" || (
        echo.
        echo Yonetici izni verilmedi, kurulum iptal edildi.
        pause
        exit /b 1
    )
    exit /b 0
)

rem OFFLINEAP_DIR tanimliysa oraya kurar (deneme kurulumu icin)
set "HEDEF=%OFFLINEAP_DIR%"
rem SFX 32 bit oldugu icin %ProgramFiles% "Program Files (x86)" olabiliyor; 64 bit yolu tercih et
if not defined HEDEF if defined ProgramW6432 set "HEDEF=%ProgramW6432%\OfflineAP"
if not defined HEDEF set "HEDEF=%ProgramFiles%\OfflineAP"
if defined OFFLINEAP_DIR (set "DENEME=1") else (set "DENEME=")

echo.
echo   OfflineAP - Internetsiz / Kontrollu Wi-Fi Erisim Noktasi
echo   Kurulum klasoru: %HEDEF%
echo.

if not exist "%ProgramData%\OfflineAP" mkdir "%ProgramData%\OfflineAP" >nul 2>&1
set "KLOG=%ProgramData%\OfflineAP\kurulum.log"
>>"%KLOG%" echo %DATE% %TIME% ^| basladi ^| hedef=%HEDEF% ^| kaynak=%~dp0

rem Calisan program kapatilir; taskkill hemen doner, dosya kilidi birkac saniye surebilir -> cikmasini bekle
taskkill /IM OfflineAP.exe /F >nul 2>&1
set /a BEKLE=0
rem (blok icinde %degisken% donguye guncellenmedigi icin duz satirlarla yazildi)
:kapanmabekle
tasklist /FI "IMAGENAME eq OfflineAP.exe" 2>nul | find /i "OfflineAP.exe" >nul
if errorlevel 1 goto :kapandi
set /a BEKLE+=1
if %BEKLE% GEQ 15 goto :kapanmadi
timeout /t 1 /nobreak >nul
goto :kapanmabekle
:kapanmadi
>>"%KLOG%" echo   UYARI: OfflineAP 15 sn icinde kapanmadi
:kapandi

if not exist "%HEDEF%" mkdir "%HEDEF%" || goto :hata

rem Kopyalama: kilit (kapanan surec, antivirus taramasi) icin 10 deneme, sonra icerik dogrulamasi
set /a DENE=0
:kopyala
set /a DENE+=1
copy /y "%~dp0OfflineAP.exe" "%HEDEF%\OfflineAP.exe" >"%TEMP%\oap_kopya.txt" 2>&1
fc /b "%~dp0OfflineAP.exe" "%HEDEF%\OfflineAP.exe" >nul 2>&1
if not errorlevel 1 goto :kopyalandi
>>"%KLOG%" echo   deneme %DENE%: kopyalanamadi / dogrulanamadi
type "%TEMP%\oap_kopya.txt" >>"%KLOG%" 2>nul
if %DENE% GEQ 10 (
    echo   HATA: OfflineAP.exe kopyalanamadi. Ayrinti: %KLOG%
    type "%TEMP%\oap_kopya.txt"
    goto :hata
)
echo   OfflineAP.exe kilitli, yeniden deneniyor (%DENE%/10)...
timeout /t 2 /nobreak >nul
goto :kopyala
:kopyalandi
>>"%KLOG%" echo   exe kopyalandi ve dogrulandi (deneme %DENE%)
copy /y "%~dp0kaldir.cmd" "%HEDEF%\kaldir.cmd" >nul || goto :hata
copy /y "%~dp0BENIOKU.txt" "%HEDEF%\BENIOKU.txt" >nul 2>&1
echo   [1/3] Dosyalar kopyalandi.

rem Onceki surumun 32 bit yoluna yapilmis kurulumunu temizle (yalnizca bu programin klasoru).
rem DIKKAT: "(x86)" parantezi bir ( ) blogu icinde acik yazilirsa cmd blogu erken kapatip betigi
rem oldurur; bu yuzden is alt yordamda yapilir.
set "ESKI=%ProgramFiles(x86)%\OfflineAP"
if defined ProgramW6432 if /i not "%ESKI%"=="%HEDEF%" if exist "%ESKI%\OfflineAP.exe" call :eskisil

if defined DENEME (
    set "BASLAT=%HEDEF%"
    set "MASAUSTU=%HEDEF%"
) else (
    set "BASLAT=%ProgramData%\Microsoft\Windows\Start Menu\Programs"
    set "MASAUSTU=%PUBLIC%\Desktop"
)

powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$w = New-Object -ComObject WScript.Shell;" ^
  "foreach ($d in @('%BASLAT%','%MASAUSTU%')) {" ^
  "  if (-not (Test-Path $d)) { continue }" ^
  "  $s = $w.CreateShortcut((Join-Path $d 'OfflineAP.lnk'));" ^
  "  $s.TargetPath = '%HEDEF%\OfflineAP.exe';" ^
  "  $s.WorkingDirectory = '%HEDEF%';" ^
  "  $s.Description = 'Internetsiz / kontrollu cikisli Wi-Fi erisim noktasi';" ^
  "  $s.Save() }" || goto :hata
echo   [2/3] Kisayollar olusturuldu.

set "ANAHTAR=HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\OfflineAP"
if not defined DENEME (
    reg add "%ANAHTAR%" /v DisplayName /t REG_SZ /d "OfflineAP - Wi-Fi Erisim Noktasi" /f >nul
    reg add "%ANAHTAR%" /v DisplayVersion /t REG_SZ /d "1.0.0" /f >nul
    reg add "%ANAHTAR%" /v Publisher /t REG_SZ /d "Umut Can OZCAN" /f >nul
    reg add "%ANAHTAR%" /v InstallLocation /t REG_SZ /d "%HEDEF%" /f >nul
    reg add "%ANAHTAR%" /v DisplayIcon /t REG_SZ /d "%HEDEF%\OfflineAP.exe" /f >nul
    reg add "%ANAHTAR%" /v UninstallString /t REG_SZ /d "\"%HEDEF%\kaldir.cmd\"" /f >nul
    reg add "%ANAHTAR%" /v NoModify /t REG_DWORD /d 1 /f >nul
    reg add "%ANAHTAR%" /v NoRepair /t REG_DWORD /d 1 /f >nul
    reg add "%ANAHTAR%" /v EstimatedSize /t REG_DWORD /d 49152 /f >nul
)
echo   [3/3] Kayit defteri girdisi eklendi.

rem Kurulumun gercekten nereye yapildigi sonradan dogrulanabilsin
if not exist "%ProgramData%\OfflineAP" mkdir "%ProgramData%\OfflineAP" >nul 2>&1
>>"%ProgramData%\OfflineAP\kurulum.log" echo %DATE% %TIME% ^| hedef=%HEDEF% ^| kaynak=%~dp0

echo.
echo   Kurulan dosya: %HEDEF%\OfflineAP.exe
dir /b /t:w "%HEDEF%\OfflineAP.exe" 2>nul
echo.
echo   Kurulum tamamlandi.
echo   Baslat menusunden veya masaustundeki "OfflineAP" kisayolundan calistirin.
echo   Program yonetici yetkisi ister, acilista UAC penceresine Evet deyin.
echo.
if not defined DENEME pause
exit /b 0

:eskisil
rd /s /q "%ESKI%" >nul 2>&1
if exist "%ESKI%" (echo   UYARI: Eski kurulum silinemedi.) else (echo   Eski kurulum temizlendi.)
exit /b 0

:hata
echo.
echo   HATA: Kurulum tamamlanamadi (kod %errorlevel%).
>>"%ProgramData%\OfflineAP\kurulum.log" echo   HATA: kurulum tamamlanamadi (kod %errorlevel%)
echo.
pause
exit /b 1
