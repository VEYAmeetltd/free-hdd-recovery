param([Parameter(Mandatory=$true)][string]$Target)
$ErrorActionPreference = 'Stop'
$base = 'https://github.com/smartmontools/smartmontools/releases/download/RELEASE_7_5/'
$setup = 'smartmontools-7.5.win32-setup.exe'
$source = 'smartmontools-7.5.tar.gz'
$hashes = @{
    'smartctl.exe' = 'B5DB94E5082C042BE44994B7A4FA8F7B5C8E713B2AB1C9A560D8F7A7995EA27D'
    'drivedb.h' = 'DD39C6A520D38895DA61923FE26FE7C9C5EB3F42325F2E4477A06ED7A61966D0'
    'smartmontools-7.5.tar.gz' = '690B83CA331378DA9EA0D9D61008C4B22DDE391387B9BBAD7F29387F2595F76E'
}
function MatchesHash($path, $expected) {
    return ((Test-Path -LiteralPath $path -PathType Leaf) -and (Get-FileHash -LiteralPath $path).Hash -eq $expected)
}
$ready = $true
foreach ($f in $hashes.Keys) { if (!(MatchesHash (Join-Path $Target $f) $hashes[$f])) { $ready = $false } }
if ($ready -and (Test-Path (Join-Path $Target 'COPYING'))) { return }
$seven = Get-Command 7z.exe -ErrorAction SilentlyContinue
$extractor = if ($seven) { $seven.Source } else { Join-Path $env:ProgramFiles '7-Zip/7z.exe' }
if (!(Test-Path -LiteralPath $extractor)) { throw 'Building from a fresh checkout requires 7-Zip to extract the official smartctl binary. The portable app and prepared source ZIP include the files.' }
$cache = New-Item -ItemType Directory -Force (Join-Path $PSScriptRoot 'build-cache/smartmontools-7.5')
foreach ($f in $source,$setup) {
    $path = Join-Path $cache.FullName $f
    $expected = if ($f -eq $setup) { '896337FCC253220614CF8CDBD5CF2321C5AA326A37A04160A672A281E6104C70' } else { $hashes[$f] }
    if (!(MatchesHash $path $expected)) { Invoke-WebRequest -UseBasicParsing ($base + $f) -OutFile $path }
    if (!(MatchesHash $path $expected)) { throw "Checksum mismatch for $f" }
}
& $extractor x -y ("-o" + $cache.FullName) (Join-Path $cache.FullName $setup) 'bin/smartctl.exe' 'bin/drivedb.h' | Out-Null
if ($LASTEXITCODE) { throw 'Cannot extract smartctl.' }
& tar.exe -xf (Join-Path $cache.FullName $source) -C $cache.FullName smartmontools-7.5/COPYING
if ($LASTEXITCODE) { throw 'Cannot extract licence.' }
New-Item -ItemType Directory -Force $Target | Out-Null
foreach ($f in 'smartctl.exe','drivedb.h') {
    $path = Join-Path (Join-Path $cache.FullName 'bin') $f
    if (!(MatchesHash $path $hashes[$f])) { throw "Checksum mismatch for $f" }
    Copy-Item -LiteralPath $path -Destination $Target
}
Copy-Item -LiteralPath (Join-Path $cache.FullName $source),(Join-Path $cache.FullName 'smartmontools-7.5/COPYING') -Destination $Target
