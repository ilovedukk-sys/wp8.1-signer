# Проверяет подпись инструментами Microsoft: signtool сверяет её, MakeAppx — содержимое пакета.
# Запуск от имени администратора из папки репозитория: tools/verify.ps1 папка-с-подписанными-файлами
#
# Кроме готовых файлов, собирает приложение и набор настоящим MakeAppx, подписывает их и signtool, и нашей программой
# и сравнивает состав: он должен совпасть. Самодельные сертификаты на время проверки добавляются в доверенные
# этого компьютера и потом удаляются.
param([Parameter(Mandatory)][string]$Folder, [string]$App = 'src\App\bin\Release\net472\wp81-installer.exe')

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security, System.IO.Compression, System.IO.Compression.FileSystem
$signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Recurse -Filter signtool.exe |
    Where-Object { $_.Directory.Name -eq 'x64' } | Sort-Object FullName | Select-Object -Last 1 -ExpandProperty FullName
if (-not $signtool) { throw 'Нет signtool: поставьте Windows SDK' }
$makeappx = Join-Path (Split-Path $signtool) 'makeappx.exe'
$work = Join-Path (Get-Location) 'out\verify' # Остаётся после проверки: если что-то не сошлось, файлы можно изучить.
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory $work | Out-Null
$failed = New-Object Collections.Generic.List[string]

# Запускает программу Microsoft. Если она недовольна, запоминает её слова.
function Invoke-Tool([string]$About, [string]$Tool, [string[]]$Arguments) {
    $ErrorActionPreference = 'Continue'
    $log = & $Tool @Arguments 2>&1 | ForEach-Object { "$_" } | Where-Object { $_ -match 'error|failed|0x[0-9A-F]{8}' }
    if ($LASTEXITCODE -ne 0) { $failed.Add("${About}: $(Split-Path $Tool -Leaf) $($Arguments[0]), код $LASTEXITCODE`n    $($log -join "`n    ")") }
}

# Состав архива, а для набора — и вложенных пакетов.
function Get-Content-List([IO.Stream]$Stream, [string]$Prefix) {
    $zip = New-Object IO.Compression.ZipArchive $Stream
    foreach ($entry in $zip.Entries) {
        "$Prefix$($entry.FullName)"
        if ($entry.FullName -eq '[Content_Types].xml') {
            $reader = New-Object IO.StreamReader $entry.Open()
            ([xml]$reader.ReadToEnd()).Types.ChildNodes | ForEach-Object { "$Prefix  $($_.Extension)$($_.PartName) = $($_.ContentType)" } | Sort-Object
        }
        if ($entry.FullName -like '*.appx') {
            $inner = New-Object IO.MemoryStream
            $data = $entry.Open(); $data.CopyTo($inner); $data.Dispose()
            Get-Content-List $inner "$($entry.FullName)/"
        }
    }
}
function Get-PackageContent([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try { Get-Content-List $stream '' } finally { $stream.Dispose() }
}

# Приложение, которое понравится MakeAppx: по одному для телефона и эмулятора, и набор из них.
function New-Sample([string]$Architecture) {
    $source = "$work\source-$Architecture"
    New-Item -ItemType Directory "$source\Assets" | Out-Null
    Copy-Item $App "$source\App.exe"
    foreach ($name in 'Logo.png', 'StoreLogo.png', 'с пробелом.png') { Copy-Item 'docs\window.png' "$source\Assets\$name" }
    [IO.File]::WriteAllText("$source\AppxManifest.xml", @"
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/2010/manifest" xmlns:m3="http://schemas.microsoft.com/appx/2014/manifest">
  <Identity Name="Test.App" Publisher="CN=Test, O=Дом" Version="1.0.0.0" ProcessorArchitecture="$Architecture" />
  <Properties><DisplayName>Test</DisplayName><PublisherDisplayName>Test</PublisherDisplayName><Logo>Assets\StoreLogo.png</Logo></Properties>
  <Prerequisites><OSMinVersion>6.3.1</OSMinVersion><OSMaxVersionTested>6.3.1</OSMaxVersionTested></Prerequisites>
  <Resources><Resource Language="ru-RU" /></Resources>
  <Applications>
    <Application Id="App" Executable="App.exe" EntryPoint="Test.App">
      <m3:VisualElements DisplayName="Test" Description="Test" Square150x150Logo="Assets\Logo.png" Square44x44Logo="Assets\Logo.png" ForegroundText="light" BackgroundColor="#0050ef" />
    </Application>
  </Applications>
</Package>
"@)
    New-Item -ItemType Directory "$work\bundle" -Force | Out-Null
    Invoke-Tool "образец $Architecture" $makeappx pack, /o, /d, $source, /p, "$work\bundle\App_$Architecture.appx"
}

$trusted = New-Object Collections.Generic.List[Security.Cryptography.X509Certificates.X509Certificate2]
$roots = New-Object Security.Cryptography.X509Certificates.X509Store 'Root', 'LocalMachine'
$roots.Open('ReadWrite')
$own = New-SelfSignedCertificate -Type Custom -Subject 'CN=Test, O=Дом' -KeyUsage DigitalSignature -CertStoreLocation Cert:\CurrentUser\My `
    -TextExtension '2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}'
try {
    New-Sample arm
    New-Sample x86
    Invoke-Tool 'образец набора' $makeappx bundle, /o, /d, "$work\bundle", /p, "$work\App.appxbundle"
    Copy-Item "$work\bundle\App_arm.appx" "$work\App.appx"

    $files = @(Get-ChildItem $Folder -File | Where-Object { $_.Extension -in '.appx', '.appxbundle' })
    if (-not $files) { throw "В папке $Folder нет пакетов" }
    $files += Get-Item 'tests\Tests\Fixtures\signtool.appx' # Эталон: если не нравится и он, дело не в нашей подписи.

    [Reflection.Assembly]::LoadFrom((Resolve-Path $App)) | Out-Null
    foreach ($sample in 'App.appx', 'App.appxbundle') {
        Copy-Item "$work\$sample" "$work\signtool-$sample"
        Invoke-Tool "$sample у signtool" $signtool sign, /fd, SHA256, /sha1, $own.Thumbprint, "$work\signtool-$sample"
        $certificate = [Wp81Signer.Core.Certificates]::CreateFor('CN=Test, O=Дом')
        try { [Wp81Signer.Core.Signer]::Sign("$work\$sample", "$work\ours-$sample", $certificate) }
        catch { $failed.Add("${sample}: $($_.Exception.InnerException.Message)"); continue }
        $certificate.Dispose()
        $files += Get-Item "$work\signtool-$sample", "$work\ours-$sample"

        $state = [Wp81Signer.Core.AppPackage]::Open("$work\signtool-$sample")
        if ("$($state.Signature)" -ne 'Valid') { $failed.Add("signtool-${sample}: наша программа не признаёт подпись signtool ($($state.Signature), изменено файлов: $($state.ChangedFiles))") }
        $difference = Compare-Object @(Get-PackageContent "$work\signtool-$sample") @(Get-PackageContent "$work\ours-$sample")
        if ($difference) { $failed.Add("${sample}: состав не тот, что у signtool`n$($difference | ForEach-Object { "    $($_.SideIndicator) $($_.InputObject)" } | Out-String)") }
    }

    # Старый .xap: проверяется подпись каждой программы внутри и, если Windows знает этот формат, самого файла.
    $source = "$work\source-xap"
    New-Item -ItemType Directory "$source\sub" | Out-Null
    Copy-Item $App "$source\App.dll"
    Copy-Item $signtool "$source\sub\Signed.dll" # Уже подписан, подпись должна замениться.
    [IO.File]::WriteAllText("$source\AppManifest.xaml", '<Deployment />')
    [IO.File]::WriteAllText("$source\WMAppManifest.xml", '<Deployment><App Title="Test" Version="1.0.0.0" Publisher="Test" /></Deployment>')
    [IO.Compression.ZipFile]::CreateFromDirectory($source, "$work\App.xap")
    $certificate = [Wp81Signer.Core.Certificates]::CreateFor('CN=Test XAP')
    [Wp81Signer.Core.Signer]::Sign("$work\App.xap", "$work\ours-App.xap", $certificate)
    $public = New-Object Security.Cryptography.X509Certificates.X509Certificate2 (, $certificate.Certificate.RawData)
    $roots.Add($public)
    $trusted.Add($public)
    [IO.Compression.ZipFile]::ExtractToDirectory("$work\ours-App.xap", "$work\unpacked-xap")
    foreach ($program in Get-ChildItem "$work\unpacked-xap" -Recurse -Filter *.dll) {
        Invoke-Tool "программа $($program.Name) из .xap" $signtool verify, /pa, /v, $program.FullName
        $signer = (Get-AuthenticodeSignature $program.FullName).SignerCertificate
        if ($signer.Thumbprint -ne $public.Thumbprint) { $failed.Add("$($program.Name) из .xap: подписан не нами, а $($signer.Subject)") }
    }
    Copy-Item "$work\App.xap" "$work\signtool-App.xap"
    $before = $failed.Count
    Invoke-Tool 'signtool и .xap' $signtool sign, /fd, SHA1, /sha1, $own.Thumbprint, "$work\signtool-App.xap"
    if ($failed.Count -gt $before) {
        $failed.RemoveAt($before)
        'Формата .xap эта Windows не знает: сам файл проверен только нашей программой'
    }
    else { Invoke-Tool 'ours-App.xap' $signtool verify, /pa, /v, "$work\ours-App.xap" }
    $state = [Wp81Signer.Core.AppPackage]::Open("$work\ours-App.xap")
    if ("$($state.Signature)" -ne 'Valid') { $failed.Add("ours-App.xap: $($state.Signature)") }

    foreach ($file in $files) {
        $zip = [IO.Compression.ZipFile]::OpenRead($file.FullName)
        $stream = $zip.GetEntry('AppxSignature.p7x').Open()
        $data = New-Object IO.MemoryStream
        $stream.CopyTo($data)
        $zip.Dispose()
        $signature = New-Object Security.Cryptography.Pkcs.SignedCms
        $signature.Decode($data.ToArray()[4..($data.Length - 1)])
        $certificate = $signature.SignerInfos[0].Certificate
        $roots.Add($certificate)
        $trusted.Add($certificate)
        Invoke-Tool $file.Name $signtool verify, /pa, /v, $file.FullName
        $command = if ($file.Extension -eq '.appxbundle') { 'unbundle' } else { 'unpack' }
        Invoke-Tool $file.Name $makeappx $command, /o, /p, $file.FullName, /d, "$work\unpacked"
    }
}
finally {
    foreach ($certificate in $trusted) { $roots.Remove($certificate) }
    $roots.Close()
    Remove-Item "Cert:\CurrentUser\My\$($own.Thumbprint)"
}
$failed
"Проверено файлов: $($files.Count), замечаний: $($failed.Count)"
if ($failed.Count) { exit 1 }
