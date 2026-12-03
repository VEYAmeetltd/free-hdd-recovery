$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
function Eligible($p, $v) {
    $basic = ($p.Type -eq 'Basic') -or ($p.MbrType -in 6,7,11,12,14)
    return ($basic -and !$p.IsHidden -and !$p.IsSystem -and !$p.IsBoot -and !$p.IsReadOnly -and $v.FileSystem -in 'NTFS','FAT','FAT32','exFAT','ReFS' -and $v.HealthStatus -eq 'Healthy')
}
function FindDisk([switch]$ReadHealth) {
    $d = Get-Disk -Number ([int]$env:FHR_NUMBER)
    if (!$env:FHR_ID -or $d.UniqueId -cne $env:FHR_ID -or $d.Size -ne [long]$env:FHR_SIZE -or (!$ReadHealth -and ($d.IsBoot -or $d.IsSystem))) { throw 'The selected disk changed or is a system disk. Refresh the list.' }
    if (@(Get-Disk | Where-Object UniqueId -CEQ $d.UniqueId).Count -ne 1) { throw 'Windows returned an ambiguous disk identifier.' }
    return $d
}
switch ($env:FHR_ACTION) {
    {$_ -in 'list','health-list'} {
        $items = @(foreach ($d in Get-Disk | Sort-Object Number) {
            if (!$d.Size -or ($env:FHR_ACTION -eq 'list' -and ($d.IsBoot -or $d.IsSystem))) { continue }
            [pscustomobject]@{number=[int]$d.Number; path=[string]$d.Path; id=[string]$d.UniqueId; name=[string]$d.FriendlyName; size=[long]$d.Size; sector=[int]$d.LogicalSectorSize; bus=[string]$d.BusType}
        })
        ConvertTo-Json -Compress -InputObject $items
    }
    'health' {
        $d = FindDisk -ReadHealth
        $rows = New-Object System.Collections.ArrayList
        function AddReading($label, $value, $unit = '') {
            $text = if ($null -eq $value -or [string]::IsNullOrWhiteSpace([string]$value)) { 'Not reported' } else { "$value$unit" }
            [void]$rows.Add(@($label, $text))
        }
        AddReading 'Windows health status' $d.HealthStatus
        AddReading 'Operational status' ($d.OperationalStatus -join ', ')
        AddReading 'Connection' $d.BusType
        $counter = $null
        try { $counter = Get-StorageReliabilityCounter -Disk $d -ErrorAction Stop } catch {
            AddReading 'Reliability counters' 'Unavailable through Windows on this connection'
        }
        AddReading 'Temperature' $counter.Temperature (' ' + [char]176 + 'C')
        AddReading 'Power-on time' $counter.PowerOnHours ' hours'
        AddReading 'Uncorrected read errors' $counter.ReadErrorsUncorrected
        AddReading 'Uncorrected write errors' $counter.WriteErrorsUncorrected
        AddReading 'Start/stop cycles' $counter.StartStopCycleCount
        AddReading 'Estimated wear used' $counter.Wear '%'
        ConvertTo-Json -Compress -Depth 4 -InputObject $rows.ToArray()
    }
    'destination' {
        $d = FindDisk
        if ($d.BusType -in 'File Backed Virtual','Spaces','Virtual','iSCSI') { throw 'Choose a directly attached physical source disk.' }
        $target = Get-Partition -DriveLetter $env:FHR_LETTER | Get-Disk
        if (@($target).Count -ne 1 -or !$target.UniqueId -or $target.Number -eq $d.Number -or $target.UniqueId -eq $d.UniqueId -or $target.BusType -notin 'SATA','USB','NVMe','SAS','ATA','SD','MMC') { throw 'Choose a folder on a different, directly attached physical disk.' }
    }
    'volumes' {
        $d = FindDisk
        $items = @(foreach ($p in Get-Partition -DiskNumber $d.Number) {
            $v = $p | Get-Volume -ErrorAction SilentlyContinue
            if ($v -and (Eligible $p $v)) {
                [pscustomobject]@{part=[int]$p.PartitionNumber; offset=[long]$p.Offset; uid=[string]$v.UniqueId; label=[string]$v.FileSystemLabel; letter=([string]$p.DriveLetter).Trim([char]0); fs=[string]$v.FileSystem}
            }
        })
        ConvertTo-Json -Compress -InputObject $items
    }
    {$_ -in 'letter','label'} {
        $d = FindDisk
        $p = Get-Partition -DiskNumber $d.Number -PartitionNumber ([int]$env:FHR_PART)
        $v = $p | Get-Volume
        if ($d.IsOffline -or $d.IsReadOnly -or !$env:FHR_VOLUME -or $v.UniqueId -cne $env:FHR_VOLUME -or $p.Offset -ne [long]$env:FHR_OFFSET -or !(Eligible $p $v)) { throw 'The volume changed or is unavailable. Refresh and try again.' }
        if ($env:FHR_ACTION -eq 'letter') {
            if ($env:FHR_VALUE -notmatch '^[D-Z]$' -or (Get-PSDrive -Name $env:FHR_VALUE -ErrorAction SilentlyContinue)) { throw 'Choose an unused drive letter from D to Z.' }
            $p | Set-Partition -NewDriveLetter $env:FHR_VALUE
        } else {
            $v | Set-Volume -NewFileSystemLabel $env:FHR_VALUE
        }
    }
    default { throw 'Unknown storage operation.' }
}

