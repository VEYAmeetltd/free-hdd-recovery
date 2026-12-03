$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$target = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Force $target | Out-Null
$references = @(Get-ChildItem lib\*.dll | ForEach-Object {'/reference:' + $_.FullName})
& $compiler /nologo /optimize+ /target:winexe /platform:x64 '/out:bin\Free HDD Recovery.exe' /resource:Health.ps1,health /resource:Storage.ps1,storage /resource:fhr.png,logo /win32icon:fhr.ico /reference:System.Web.Extensions.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll @references /reference:System.IO.Compression.dll Engine.cs Images.cs Carve.cs App.cs
if ($LASTEXITCODE) { throw 'Compilation failed.' }
Copy-Item lib\*.dll,lib\LICENSE-DiscUtils.txt $target -Force
Copy-Item README.txt,donation-url.txt,LICENSE.txt $target -Force

$smart = Join-Path $PSScriptRoot 'smart'
& (Join-Path $PSScriptRoot 'prepare-smart.ps1') -Target $smart
Copy-Item -LiteralPath $smart -Destination $target -Recurse -Force
