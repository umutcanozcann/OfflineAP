# OfflineAP kurulum paketini uretir: yayin derlemesi -> payload -> SFX setup
$ErrorActionPreference = 'Stop'
$kok  = Split-Path $PSScriptRoot
$dist = Join-Path $kok 'dist'
$pay  = Join-Path $dist 'payload'
$setupExe = Join-Path $dist 'OfflineAP-Setup.exe'
$rar  = Join-Path $env:ProgramFiles 'WinRAR\WinRAR.exe'

New-Item -ItemType Directory -Force $pay | Out-Null
Copy-Item (Join-Path $dist 'app\OfflineAP.exe') $pay -Force
Copy-Item (Join-Path $kok 'setup\kur.cmd'), (Join-Path $kok 'setup\kaldir.cmd'), (Join-Path $kok 'setup\BENIOKU.txt') $pay -Force

if (Test-Path $setupExe) { Remove-Item $setupExe -Force }

$a = @('a', '-sfx', '-ibck', '-ep1', '-m5', '-y',
       ('-z"' + (Join-Path $kok 'setup\sfx.txt') + '"'),
       ('"' + $setupExe + '"'),
       ('"' + (Join-Path $pay '*') + '"'))
$p = Start-Process -FilePath $rar -ArgumentList $a -Wait -PassThru -WindowStyle Hidden
if ($p.ExitCode -ne 0) { throw "WinRAR hata kodu: $($p.ExitCode)" }

$f = Get-Item $setupExe
"{0}  {1:N1} MB" -f $f.FullName, ($f.Length / 1MB)
"SHA-256: " + (Get-FileHash $setupExe).Hash
