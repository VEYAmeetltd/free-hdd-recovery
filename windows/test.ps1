$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
& .\build.ps1
& .\Storage.Tests.ps1
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$references = @(Get-ChildItem lib\*.dll | ForEach-Object {'/reference:' + $_.FullName})
& $compiler /nologo /target:exe /out:bin\Tests.exe /main:Tests /resource:Health.ps1,health /resource:Storage.ps1,storage /resource:fhr.png,logo /win32icon:fhr.ico /reference:System.Web.Extensions.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll @references /reference:System.IO.Compression.dll Engine.cs Images.cs Carve.cs App.cs Tests.cs
if ($LASTEXITCODE) { throw 'Test compilation failed.' }
$fixture = Join-Path $env:TEMP ('hdd-recovery-fixture-' + [guid]::NewGuid().ToString('N'))
& .\bin\Tests.exe $fixture
if ($LASTEXITCODE) { throw 'Recovery test failed.' }
Write-Output "Test images created in $fixture"

