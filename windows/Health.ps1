function Add-HealthValue($rows, $label, $value, $unit = '') {
    if ($null -ne $value -and ![string]::IsNullOrWhiteSpace([string]$value)) {
        [void]$rows.Add(@($label, "$value$unit"))
    }
}

function Add-SmartReadings($rows, $smart) {
    $start = $rows.Count
    $degrees = ' ' + [char]176 + 'C'
    if ($null -ne $smart.smart_status.passed) {
        $status = if ($smart.smart_status.passed) { 'Passed' } else { 'Failure reported' }
        Add-HealthValue $rows 'SMART self-assessment' $status
    }
    Add-HealthValue $rows 'Temperature' $smart.temperature.current $degrees
    Add-HealthValue $rows 'Power-on time' $smart.power_on_time.hours ' hours'
    Add-HealthValue $rows 'Power cycles' $smart.power_cycle_count
    $nvme = $smart.nvme_smart_health_information_log
    Add-HealthValue $rows 'Estimated endurance used' $nvme.percentage_used '%'
    Add-HealthValue $rows 'Available spare' $nvme.available_spare '%'
    Add-HealthValue $rows 'Media and data integrity errors' $nvme.media_errors
    Add-HealthValue $rows 'Unsafe shutdowns' $nvme.unsafe_shutdowns
    foreach ($a in $smart.ata_smart_attributes.table) {
        if ($null -eq $a.id) { continue }
        $label = 'ATA {0:X2}  {1}' -f [int]$a.id, ([string]$a.name).Replace('_',' ')
        $value = [string]$a.raw.string
        if ($value -eq '') { $value = [string]$a.raw.value }
        if ($null -ne $a.value) {
            $detail = "normalized $($a.value)"
            if ($null -ne $a.thresh) { $detail += ", threshold $($a.thresh)" }
            $value += "  ($detail)"
        }
        if ($a.when_failed -and $a.when_failed -ne '-') { $value += "  $($a.when_failed)" }
        Add-HealthValue $rows $label $value
    }
    return ($rows.Count -gt $start)
}

function Read-SmartDevice($exe, $disk, $type) {
    $p = New-Object Diagnostics.ProcessStartInfo
    $p.FileName = $exe
    $p.WorkingDirectory = Split-Path -Parent $exe
    $p.Arguments = '-i -H -A -j -d ' + $type + ' /dev/pd' + [int]$disk.Number
    $p.UseShellExecute = $false
    $p.CreateNoWindow = $true
    $p.RedirectStandardOutput = $true
    $p.RedirectStandardError = $true
    $proc = [Diagnostics.Process]::Start($p)
    try {
        $output = $proc.StandardOutput.ReadToEndAsync()
        $errors = $proc.StandardError.ReadToEndAsync()
        if (!$proc.WaitForExit(12000)) {
            $proc.Kill()
            throw 'The SMART read timed out.'
        }
        # A nonzero status may flag an unhealthy disk and still include valid readings.
        $result = $output.Result | ConvertFrom-Json
        if ($null -eq $result.smartctl) { throw 'The SMART reader did not return a report.' }
        return $result
    } finally { $proc.Dispose() }
}

function Add-SavedHealth($rows, $disk, $root) {
    if (!$disk.SerialNumber -or !$disk.FriendlyName -or !$root -or !(Test-Path -LiteralPath $root)) { return $false }
    $key = (($disk.FriendlyName.Trim() + $disk.SerialNumber.Trim()) -replace '[\s\\/:*?"<>|]', '')
    $matches = @(Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue | Where-Object {
        ($_.Name -replace '[\s\\/:*?"<>|]', '') -eq $key
    })
    if ($matches.Count -ne 1) { return $false }
    $file = Join-Path $matches[0].FullName 'Smart.ini'
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { return $false }
    $values = @{}
    $active = $false
    foreach ($line in [IO.File]::ReadLines($file)) {
        if ($line -match '^\[(.+)\]$') { $active = ($Matches[1] -eq (Split-Path (Split-Path $file) -Leaf)); continue }
        if ($active -and $line -match '^(\w+)="([^"]*)"$') { $values[$Matches[1]] = $Matches[2] }
    }
    if (!$values.Date) { return $false }
    Add-HealthValue $rows 'Saved CrystalDiskInfo reading' $values.Date ' (local time)'
    foreach ($field in @(
        @('Temperature','Saved temperature',(' ' + [char]176 + 'C')),
        @('Life','Saved remaining life','%'), @('PowerOnHours','Saved power-on time',' hours'),
        @('PowerOnCount','Saved power cycles',''), @('HostWrites','Saved host writes',' GB'),
        @('HostReads','Saved host reads',' GB'), @('ReallocatedSectorsCount','Saved reallocated sectors',''),
        @('WearLevelingCount','Saved wear leveling count','')
    )) {
        $value = $values[$field[0]]
        if ($value -match '^\d+$') { Add-HealthValue $rows $field[1] $value $field[2] }
    }
    return $true
}

function Get-HealthReport($disk) {
    $rows = New-Object Collections.ArrayList
    Add-HealthValue $rows 'Windows health status' $disk.HealthStatus
    Add-HealthValue $rows 'Operational status' ($disk.OperationalStatus -join ', ')
    Add-HealthValue $rows 'Connection' $disk.BusType
    $smart = $null
    $reason = 'The device or controller did not return SMART data.'
    $exe = if ($env:FHR_APPDIR) { Join-Path $env:FHR_APPDIR 'smart/smartctl.exe' }
    if ($exe -and (Test-Path -LiteralPath $exe -PathType Leaf)) {
        try {
            $smart = Read-SmartDevice $exe $disk 'auto'
            if (!$smart.device.type -and $disk.BusType -in 'ATA','SATA') { $smart = Read-SmartDevice $exe $disk 'ata' }
            if ($disk.SerialNumber -and $smart.serial_number -and $disk.SerialNumber.Trim() -ne $smart.serial_number.Trim()) {
                throw 'Device identity changed. Find drives again.'
            }
            $message = @($smart.smartctl.messages | ForEach-Object { $_.string } | Where-Object { $_ })
            if ($message.Count) { $reason = $message -join ' ' }
        } catch { $smart = $null; $reason = $_.Exception.Message }
    }
    $hasSmart = Add-SmartReadings $rows $smart
    if (!$hasSmart) {
        $counter = try { Get-StorageReliabilityCounter -Disk $disk -ErrorAction Stop } catch { $null }
        Add-HealthValue $rows 'Windows temperature' $counter.Temperature (' ' + [char]176 + 'C')
        Add-HealthValue $rows 'Windows power-on time' $counter.PowerOnHours ' hours'
        Add-HealthValue $rows 'Uncorrected read errors' $counter.ReadErrorsUncorrected
        Add-HealthValue $rows 'Uncorrected write errors' $counter.WriteErrorsUncorrected
        Add-HealthValue $rows 'Start/stop cycles' $counter.StartStopCycleCount
        Add-HealthValue $rows 'Estimated wear used' $counter.Wear '%'
        Add-HealthValue $rows 'Direct SMART read' $reason
        [void](Add-SavedHealth $rows $disk (Join-Path $env:ProgramFiles 'CrystalDiskInfo/Smart'))
    }
    Add-HealthValue $rows 'Model' $disk.FriendlyName
    Add-HealthValue $rows 'Firmware' $disk.FirmwareVersion
    Add-HealthValue $rows 'Capacity' ('{0:N1} GiB' -f ($disk.Size / 1GB))
    Add-HealthValue $rows 'Partition style' $disk.PartitionStyle
    Add-HealthValue $rows 'Logical sector size' $disk.LogicalSectorSize ' bytes'
    Add-HealthValue $rows 'Physical sector size' $disk.PhysicalSectorSize ' bytes'
    ConvertTo-Json -Compress -Depth 4 -InputObject $rows.ToArray()
}
