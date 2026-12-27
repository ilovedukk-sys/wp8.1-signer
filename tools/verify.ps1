# Проверяет подписанные файлы инструментами Microsoft: signtool сверяет подпись, MakeAppx — содержимое.
# Запуск от имени администратора: tools/verify.ps1 папка
# Самодельный сертификат на время проверки добавляется в доверенные этого компьютера и потом удаляется.
param([Parameter(Mandatory)][string]$Folder)

$ErrorActionPreference = 'Stop'
$signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Recurse -Filter signtool.exe |
    Where-Object { $_.Directory.Name -eq 'x64' } | Sort-Object FullName | Select-Object -Last 1
if (-not $signtool) { throw 'Нет signtool: поставьте Windows SDK' }
$makeappx = Join-Path $signtool.DirectoryName 'makeappx.exe'
$unpacked = Join-Path ([IO.Path]::GetTempPath()) ([IO.Path]::GetRandomFileName())
$roots = New-Object Security.Cryptography.X509Certificates.X509Store 'Root', 'LocalMachine'
$roots.Open('ReadWrite')
$failed = @()

$files = @(Get-ChildItem $Folder -File | Where-Object Extension -in '.appx', '.appxbundle')
if (-not $files) { throw "В папке $Folder нет пакетов" }
foreach ($file in $files) {
    $certificate = (Get-AuthenticodeSignature $file.FullName).SignerCertificate
    if (-not $certificate) { $failed += "$($file.Name): Windows не видит подписи"; continue }
    $roots.Add($certificate)
    try {
        $log = & $signtool.FullName verify /pa /v $file.FullName 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0) { $failed += "$($file.Name): signtool`n$log" }
        $command = if ($file.Extension -eq '.appxbundle') { 'unbundle' } else { 'unpack' }
        $log = & $makeappx $command /p $file.FullName /d $unpacked /o 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0) { $failed += "$($file.Name): makeappx`n$log" }
    }
    finally {
        $roots.Remove($certificate)
        if (Test-Path $unpacked) { Remove-Item $unpacked -Recurse -Force }
    }
}
$roots.Close()
if ($failed) { throw ($failed -join "`n") }
"Проверено файлов: $($files.Count)"
