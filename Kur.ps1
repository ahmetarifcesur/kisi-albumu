# Kişi Albümü kurulumu: uygulamayı derleyip %LOCALAPPDATA%\Programs\KisiAlbumu altına koyar,
# masaüstüne ve Başlat menüsüne kısayol ekler. Yönetici izni gerekmez.
#   Kur.bat           → kur ya da güncelle
#   Kur.bat -Kaldir   → kaldır (fotoğraflarına ve uygulama verilerine dokunmaz)
param([switch]$Kaldir)
$ErrorActionPreference = 'Stop'

$hedef    = Join-Path $env:LOCALAPPDATA 'Programs\KisiAlbumu'
$exe      = Join-Path $hedef 'KisiAlbumu.exe'
$masaustu = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Kişi Albümü.lnk'
$menu     = Join-Path ([Environment]::GetFolderPath('Programs')) 'Kişi Albümü.lnk'
$veriler  = Join-Path $env:LOCALAPPDATA 'KisiAlbumu'

function Test-Calisiyor {
    @(Get-Process KisiAlbumu -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($hedef, 'OrdinalIgnoreCase') }).Count -gt 0
}

if (Test-Calisiyor) {
    Write-Host ''
    Write-Host '  Kişi Albümü şu an açık. Önce uygulamayı kapat, sonra tekrar çalıştır.' -ForegroundColor Yellow
    exit 1
}

if ($Kaldir) {
    foreach ($k in $masaustu, $menu) { if (Test-Path $k) { Remove-Item $k -Force } }
    if (Test-Path $hedef) { Remove-Item $hedef -Recurse -Force }
    Write-Host ''
    Write-Host '  Kişi Albümü kaldırıldı.' -ForegroundColor Green
    Write-Host "  Fotoğraflarına dokunulmadı. Uygulama verileri (isimler, modeller) duruyor: $veriler"
    Write-Host '  Onları da silmek istersen bu klasörü elle silebilirsin.'
    exit 0
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Host '  .NET SDK bulunamadı: https://dotnet.microsoft.com/download' -ForegroundColor Red
    exit 1
}

Write-Host ''
Write-Host '  Kişi Albümü derleniyor ve kuruluyor (ilk seferde bir-iki dakika sürebilir)...'
$proje = Join-Path $PSScriptRoot 'src\KisiAlbumu\KisiAlbumu.csproj'
& dotnet publish $proje -c Release -r win-x64 --self-contained false -o $hedef -nologo -v q
if ($LASTEXITCODE -ne 0) { Write-Host '  Derleme başarısız oldu.' -ForegroundColor Red; exit 1 }

$shell = New-Object -ComObject WScript.Shell
foreach ($k in $masaustu, $menu) {
    $lnk = $shell.CreateShortcut($k)
    $lnk.TargetPath = $exe
    $lnk.WorkingDirectory = $hedef
    $lnk.IconLocation = "$exe,0"
    $lnk.Description = 'Fotoğrafları içindeki kişilere göre düzenle'
    $lnk.Save()
}

Write-Host ''
Write-Host '  Kuruldu!' -ForegroundColor Green
Write-Host "  Masaüstündeki ve Başlat menüsündeki 'Kişi Albümü' kısayoluyla açabilirsin."
Write-Host "  Program klasörü: $hedef"
Start-Process $exe