# The storage cmdlets are replaced inside this test scope.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Health.ps1')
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
$byName = @{}
foreach ($row in $readings) { $byName[$row[0]]=$row[1] }
if ($byName['Windows temperature'] -notlike '37*' -or $byName['Uncorrected read errors'] -ne '0' -or $byName.ContainsKey('Uncorrected write errors')) {throw 'Incorrect health, zero or missing counter'}
function Get-StorageReliabilityCounter {throw 'Unsupported USB bridge'}
if ((& $store | ConvertFrom-Json | Out-String) -notmatch 'Direct SMART read') {throw 'Unsupported bridge handling failed'}
Write-Output 'PASS read-only disk health, missing counters and restricted USB bridges'
$rows = New-Object Collections.ArrayList
$smart = '{"smart_status":{"passed":false},"temperature":{"current":38},"ata_smart_attributes":{"table":[{"id":177,"name":"Wear_Leveling_Count","raw":{"string":"172"},"value":92,"thresh":0}]}}' | ConvertFrom-Json
if (!(Add-SmartReadings $rows $smart) -or $rows[0][1] -ne 'Failure reported' -or $rows[2][1] -notmatch '172.*92') {throw 'ATA SMART decoding failed'}
$rows.Clear()
$smart = '{"nvme_smart_health_information_log":{"media_errors":0,"percentage_used":4}}' | ConvertFrom-Json
if (!(Add-SmartReadings $rows $smart) -or $rows[0][1] -ne '4%' -or $rows[1][1] -ne '0') {throw 'NVMe health decoding failed'}
$root = Join-Path $env:TEMP ('fhr-smart-cache-' + [Guid]::NewGuid().ToString('N'))
$model = [pscustomobject]@{FriendlyName='Test SSD'; SerialNumber='ABC012'}
$folder = New-Item -ItemType Directory -Force (Join-Path $root 'Test SSDABC012')
@('[Test SSDABC012FIRST]','Temperature="46"','[Test SSDABC012]','Date="2026/01/10 10:30:00"','Temperature="34"','Life="92"','[Test SSDABC012THRESHOLD]','Temperature="1"') | Set-Content (Join-Path $folder.FullName 'Smart.ini') -Encoding Unicode
$rows.Clear()
if (!(Add-SavedHealth $rows $model $root) -or $rows[0][1] -notmatch '10:30' -or $rows[1][1] -notmatch '^34' -or $rows[2][1] -ne '92%') {throw 'Saved data or timestamp decoded incorrectly'}
$model.SerialNumber='ABC013'
if (Add-SavedHealth $rows $model $root) {throw 'Cached readings from a different disk accepted'}
Write-Output 'PASS ATA, NVMe, dated snapshots and disk identity'
Write-Output 'PASS simulated disk discovery, letterless volume, destination guard, letter assignment, volume label and boot-disk protection'

