# BUGjoy — build
# Baixa as dependências (uma vez, com verificação SHA-256), compila e monta dist\BUGjoy + ZIP.
param([switch]$NoZip, [switch]$NoTest)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.IO.Compression.FileSystem

$root    = $PSScriptRoot
$deps    = Join-Path $root 'deps'
$out     = Join-Path $root 'dist\BUGjoy'
$version = '1.0.1'
New-Item -ItemType Directory -Force $deps | Out-Null

function Get-Dep([string]$name, [string]$url, [string]$sha256) {
    $file = Join-Path $deps $name
    if (Test-Path $file) {
        if ((Get-FileHash $file -Algorithm SHA256).Hash -eq $sha256) { return $file }
        Remove-Item $file
    }
    Write-Host "Baixando $name..."
    Invoke-WebRequest $url -OutFile $file -UseBasicParsing
    if ((Get-FileHash $file -Algorithm SHA256).Hash -ne $sha256) {
        Remove-Item $file
        throw "$name não corresponde ao hash esperado."
    }
    return $file
}

function Expand-Entry([string]$zip, [string]$entry, [string]$dest) {
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $e = $archive.GetEntry($entry)
        if (-not $e) { throw "Entrada $entry não encontrada em $zip" }
        New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
        [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $dest, $true)
    } finally { $archive.Dispose() }
}

$sdl    = Get-Dep 'SDL3-3.4.20-win32-x64.zip' 'https://github.com/libsdl-org/SDL/releases/download/release-3.4.20/SDL3-3.4.20-win32-x64.zip' '368BED8B24E44AD9EA372990814F2343FCFB9E468ABB7F8F4A3BC146C7304752'
$vigem  = Get-Dep 'nefarius.vigem.client.1.21.256.nupkg' 'https://api.nuget.org/v3-flatcontainer/nefarius.vigem.client/1.21.256/nefarius.vigem.client.1.21.256.nupkg' 'FF460031B33E0882CD1166FE2D072D0FE97578480C61ED85DCCFA6C930FDB55E'
$wv2    = Get-Dep 'microsoft.web.webview2.1.0.4370.26.nupkg' 'https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/1.0.4370.26/microsoft.web.webview2.1.0.4370.26.nupkg' '1C0DACAC84B70109B3FD42F90C53A0BA942ABC3A87590D7A4E0CCD86E4A06CF4'
$roslyn = Get-Dep 'microsoft.net.compilers.toolset.5.12.0.nupkg' 'https://api.nuget.org/v3-flatcontainer/microsoft.net.compilers.toolset/5.12.0/microsoft.net.compilers.toolset.5.12.0.nupkg' '1A498048DDC7BD5FDC2883E7C77F733A3727693E88518851CF8A8EF93CB5FA8D'

# Compilador C# moderno (Roslyn), roda sobre o .NET Framework do Windows.
$cscDir = Join-Path $deps 'roslyn'
if (-not (Test-Path (Join-Path $cscDir 'tasks\net472\csc.exe'))) {
    if (Test-Path $cscDir) { Remove-Item $cscDir -Recurse -Force }
    [IO.Compression.ZipFile]::ExtractToDirectory($roslyn, $cscDir)
}
$csc = Join-Path $cscDir 'tasks\net472\csc.exe'

# Fontes do Estilo Bug, servidas localmente (o app funciona offline).
$fontDir = Join-Path $root 'ui\fonts'
$fontCss = Join-Path $fontDir 'fonts.css'
if (-not (Test-Path $fontCss)) {
    Write-Host 'Baixando fontes (Chakra Petch, Inter, JetBrains Mono)...'
    New-Item -ItemType Directory -Force $fontDir | Out-Null
    $ua = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36'
    $css = (Invoke-WebRequest 'https://fonts.googleapis.com/css2?family=Chakra+Petch:wght@500;600;700&family=Inter:wght@400;500;600;700&family=JetBrains+Mono:wght@500;700&display=swap' -UserAgent $ua -UseBasicParsing).Content
    $urls = [regex]::Matches($css, 'https://fonts\.gstatic\.com/[^\)]+\.woff2') | ForEach-Object Value | Select-Object -Unique
    foreach ($u in $urls) {
        $name = ($u -replace '^https://fonts\.gstatic\.com/s/', '') -replace '/', '_'
        Invoke-WebRequest $u -OutFile (Join-Path $fontDir $name) -UseBasicParsing
        $css = $css.Replace($u, $name)
    }
    [IO.File]::WriteAllText($fontCss, $css)
}

# Monta a pasta de saída.
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force $out | Out-Null
Expand-Entry $sdl 'SDL3.dll' (Join-Path $out 'SDL3.dll')
Expand-Entry $sdl 'LICENSE.txt' (Join-Path $out 'licencas\SDL3.txt')
Expand-Entry $vigem 'lib/netstandard2.0/Nefarius.ViGEm.Client.dll' (Join-Path $out 'Nefarius.ViGEm.Client.dll')
Expand-Entry $wv2 'lib/net462/Microsoft.Web.WebView2.Core.dll' (Join-Path $out 'Microsoft.Web.WebView2.Core.dll')
Expand-Entry $wv2 'lib/net462/Microsoft.Web.WebView2.WinForms.dll' (Join-Path $out 'Microsoft.Web.WebView2.WinForms.dll')
Expand-Entry $wv2 'runtimes/win-x64/native/WebView2Loader.dll' (Join-Path $out 'WebView2Loader.dll')
Expand-Entry $wv2 'LICENSE.txt' (Join-Path $out 'licencas\WebView2.txt')
Copy-Item (Join-Path $root 'ui') (Join-Path $out 'ui') -Recurse
Copy-Item (Join-Path $root 'LEIA-ME.txt') $out -ErrorAction SilentlyContinue
foreach ($doc in 'LICENSE','THIRD_PARTY_NOTICES.md') {
    $p = Join-Path $root $doc
    if (Test-Path $p) { Copy-Item $p $out }
}
$docsDir = Join-Path $root 'docs'
if (Test-Path $docsDir) { Copy-Item $docsDir (Join-Path $out 'docs') -Recurse }
$licDir = Join-Path $root 'licencas'
if (Test-Path $licDir) {
    New-Item -ItemType Directory -Force (Join-Path $out 'licencas') | Out-Null
    Copy-Item (Join-Path $licDir '*.txt') (Join-Path $out 'licencas') -Force
}

# Ícone gerado na hora (logo Bug).
$icon = Join-Path $deps 'bugjoy.ico'
& (Join-Path $root 'tools\make-icon.ps1') -Out $icon

$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$refs = 'mscorlib','System','System.Core','System.Drawing','System.Windows.Forms','System.Web.Extensions','System.Management','System.Net.Http','Microsoft.CSharp' |
    ForEach-Object { "/reference:" + (Join-Path $fw "$_.dll") }
$refs += "/reference:" + (Join-Path $fw 'netstandard.dll')
$refs += "/reference:" + (Join-Path $fw 'WPF\WindowsBase.dll')
$refs += "/reference:" + (Join-Path $out 'Nefarius.ViGEm.Client.dll')
$refs += "/reference:" + (Join-Path $out 'Microsoft.Web.WebView2.Core.dll')
$refs += "/reference:" + (Join-Path $out 'Microsoft.Web.WebView2.WinForms.dll')
$sources = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object FullName

& $csc /nologo /noconfig /nostdlib+ /target:winexe /platform:x64 /optimize+ /langversion:latest /nullable:disable `
    /codepage:65001 /warn:4 /nowarn:CS1591 "/win32icon:$icon" "/win32manifest:$(Join-Path $root 'src\app.manifest')" `
    "/out:$(Join-Path $out 'BUGjoy.exe')" @refs @sources 2>&1 | ForEach-Object { Write-Host $_ }
if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar o BUGjoy.' }

if (-not $NoTest) {
    $p = Start-Process (Join-Path $out 'BUGjoy.exe') -ArgumentList '--self-test' -PassThru -Wait -WindowStyle Hidden
    if ($p.ExitCode -ne 0) { throw "Autoteste do BUGjoy falhou (código $($p.ExitCode)). Veja %APPDATA%\BUGjoy\selftest.log" }
    Write-Host 'Autoteste OK.'
}

if (-not $NoZip) {
    $zip = Join-Path $root "dist\BUGjoy-$version-Windows-x64.zip"
    if (Test-Path $zip) { Remove-Item $zip }
    [IO.Compression.ZipFile]::CreateFromDirectory($out, $zip, 'Optimal', $true)
    Write-Host "Pacote: $zip"
}

# Instalador: um .exe só, com o app embutido (sem a pasta-raiz), atalho na Área de Trabalho e desinstalador.
$setupDir = Join-Path $deps 'setup'
New-Item -ItemType Directory -Force $setupDir | Out-Null
$payload = Join-Path $setupDir 'payload.zip'
if (Test-Path $payload) { Remove-Item $payload }
[IO.Compression.ZipFile]::CreateFromDirectory($out, $payload, 'Optimal', $false)
$verFile = Join-Path $setupDir 'version.txt'
[IO.File]::WriteAllText($verFile, $version)
$setupExe = Join-Path $root "dist\BUGjoy-Instalador-$version.exe"
$setupRefs = 'mscorlib','System','System.Core','System.Drawing','System.Windows.Forms','System.Web.Extensions','System.IO.Compression','System.IO.Compression.FileSystem','Microsoft.CSharp' |
    ForEach-Object { "/reference:" + (Join-Path $fw "$_.dll") }
$setupRefs += "/reference:" + (Join-Path $out 'Microsoft.Web.WebView2.Core.dll')
$setupRefs += "/reference:" + (Join-Path $out 'Microsoft.Web.WebView2.WinForms.dll')
& $csc /nologo /noconfig /nostdlib+ /target:winexe /platform:x64 /optimize+ /langversion:latest /nullable:disable `
    /codepage:65001 /warn:4 "/win32icon:$icon" "/win32manifest:$(Join-Path $root 'src\app.manifest')" `
    "/resource:$payload,payload.zip" "/resource:$(Join-Path $root 'tools\setup\setup.html'),setup.html" "/resource:$verFile,version.txt" `
    "/out:$setupExe" @setupRefs (Join-Path $root 'tools\setup\Setup.cs') 2>&1 | ForEach-Object { Write-Host $_ }
if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar o instalador.' }
Write-Host "Instalador: $setupExe"
Write-Host "Pronto: $out\BUGjoy.exe"
