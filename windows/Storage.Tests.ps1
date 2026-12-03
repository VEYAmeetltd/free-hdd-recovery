# The storage cmdlets are replaced inside this test scope.
$ErrorActionPreference = 'Stop'
$store = Join-Path $PSScriptRoot 'Storage.ps1'
$global:fhrTestsource = [pscustomobject]@{Number=3;UniqueId='fixture';Size=16777216;IsSystem=$false;IsBoot=$false;BusType='USB';Path='fixture';FriendlyName='Test external';LogicalSectorSize=512;IsReadOnly=$false;IsOffline=$false}
$global:fhrTestdestination = [pscustomobject]@{Number=4;UniqueId='other';BusType='USB'}
$global:fhrTestpartition = [pscustomobject]@{PartitionNumber=1;Offset=1048576;Type='Basic';DriveLetter=$null}
$global:fhrTestvolume = [pscustomobject]@{UniqueId='fixture-volume';FileSystem='NTFS';HealthStatus='Healthy';FileSystemLabel='Family'}
function Get-Disk {param($Number,[Parameter(ValueFromPipeline)]$InputObject) process {if ($InputObject) {$global:fhrTestdestination} else {$global:fhrTestsource}}}
function Get-Partition {param($DiskNumber,$PartitionNumber,$DriveLetter) $global:fhrTestpartition}
function Get-Volume {param([Parameter(ValueFromPipeline)]$InputObject) process {$global:fhrTestvolume}}
function Get-PSDrive {param($Name,$ErrorAction) return}
function Set-Partition {param([Parameter(ValueFromPipeline)]$InputObject,$NewDriveLetter) process {$global:fhrTestchanged = "letter-$NewDriveLetter"}}
function Set-Volume {param([Parameter(ValueFromPipeline)]$InputObject,$NewFileSystemLabel) process {$global:fhrTestchanged = "label-$NewFileSystemLabel"}}
$env:FHR_ACTION='list'
if ((& $store | ConvertFrom-Json).id -ne 'fixture') {throw 'Discovery failed'}
$env:FHR_ID='fixture'
$env:FHR_NUMBER='3'
$env:FHR_SIZE='16777216'
$env:FHR_ACTION='volumes'
if ((& $store | ConvertFrom-Json).uid -ne 'fixture-volume') {throw 'Letterless volume missing'}
$env:FHR_ACTION='destination'
$env:FHR_LETTER='Z'
& $store
$global:fhrTestdestination.Number=3
$blocked=$false
try {& $store} catch {$blocked=$true}
if (!$blocked) {throw 'Source disk destination accepted'}
$env:FHR_ACTION='letter'
$env:FHR_VALUE='Z'
$env:FHR_PART='1'
$env:FHR_OFFSET='1048576'
$env:FHR_VOLUME='fixture-volume'
& $store
if ($global:fhrTestchanged -ne 'letter-Z') {throw 'Letter dispatch failed'}
$env:FHR_ACTION='label'
$env:FHR_VALUE='Family archive'
& $store
if ($global:fhrTestchanged -ne 'label-Family archive') {throw 'Volume label dispatch failed'}
$global:fhrTestsource.IsBoot=$true
$blocked=$false
try {& $store} catch {$blocked=$true}
if (!$blocked) {throw 'Boot disk accepted'}
$env:FHR_ACTION='list'
if (@((& $store | ConvertFrom-Json) | Where-Object { $_ }).Count) {throw 'System disk exposed for imaging'}
$env:FHR_ACTION='health-list'
if ((& $store | ConvertFrom-Json).id -ne 'fixture') {throw 'System disk missing from health view'}
function Get-StorageReliabilityCounter {param($Disk,$ErrorAction)
    if ($Disk.UniqueId -ne 'fixture') {throw 'Wrong disk'}
    [pscustomobject]@{Temperature=37;ReadErrorsUncorrected=0}
}
$env:FHR_ACTION='health'
$readings = & $store | ConvertFrom-Json
if ($readings[3][1] -notlike '37*' -or $readings[5][1] -ne '0' -or $readings[6][1] -ne 'Not reported') {throw 'Incorrect health, zero or missing counter'}
function Get-StorageReliabilityCounter {throw 'Unsupported USB bridge'}
if ((& $store | ConvertFrom-Json)[3][1] -notlike 'Unavailable*') {throw 'Unsupported bridge handling failed'}
Write-Output 'PASS read-only disk health, missing counters and restricted USB bridges'
Write-Output 'PASS simulated disk discovery, letterless volume, destination guard, letter assignment, volume label and boot-disk protection'

