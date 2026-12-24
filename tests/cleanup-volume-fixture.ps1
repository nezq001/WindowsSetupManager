# Helpers for a disposable hosted-runner VHD. This file is never used by the application.
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Disposable hosted runner required' }

function Get-FixtureDisk([string]$ImagePath, [int[]]$OriginalDiskNumbers) {
    $image = Get-DiskImage -ImagePath $ImagePath -ErrorAction Stop
    if (!$image.Attached) { throw 'Fixture image is not attached' }
    $disks = @($image | Get-Disk -ErrorAction Stop)
    if ($disks.Count -ne 1) { throw 'Fixture image did not resolve to one disk' }
    $disk = $disks[0]
    if ($disk.Number -in $OriginalDiskNumbers -or $disk.IsSystem -or $disk.IsBoot -or $disk.IsReadOnly -or
        $disk.Size -lt 180MB -or $disk.Size -gt 200MB) {
        throw 'Fixture disk identity did not match the new 192 MiB image'
    }
    return $disk
}

function Mount-FixtureImageForUser([string]$ImagePath, [string]$AccountSid) {
    if ($AccountSid -notmatch '^S-1-(?:[0-9]+-)*[0-9]+$' -or $ImagePath -match '["\r\n]' -or
        !(Test-Path -LiteralPath $ImagePath -PathType Leaf)) { throw 'Invalid fixture identity or image path' }
    if ((Get-DiskImage -ImagePath $ImagePath -ErrorAction Stop).Attached) { throw 'Fixture image is already attached' }
    # The virtual-disk user filter and the NTFS permissions are distinct.
    # Give access to the newly created image only to SYSTEM, Administrators and the disposable fixture user.
    $descriptor = 'D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;' + $AccountSid + ')'
    [System.Security.AccessControl.RawSecurityDescriptor]::new($descriptor) | Out-Null
    $script = Join-Path (Split-Path -Parent $ImagePath) ('attach-' + [Guid]::NewGuid().ToString('N') + '.txt')
    @(('select vdisk file="' + $ImagePath + '"'),('attach vdisk sd=' + $descriptor)) | Set-Content -LiteralPath $script -Encoding ASCII
    try {
        & (Join-Path $env:WINDIR 'System32\diskpart.exe') /s $script | Out-Host
        if ($LASTEXITCODE -ne 0 -or !(Get-DiskImage -ImagePath $ImagePath -ErrorAction Stop).Attached) {
            throw 'Attachment of the exact fixture image failed'
        }
    } finally { Remove-Item -LiteralPath $script -Force }
}

function New-CleanupFixtureVolume([string]$Folder, [string]$Id, $AccountSid) {
    $runnerTemp = (Resolve-Path -LiteralPath $env:RUNNER_TEMP).Path.TrimEnd('\') + '\'
    $Folder = (Resolve-Path -LiteralPath $Folder).Path
    if (!$Folder.StartsWith($runnerTemp,[StringComparison]::OrdinalIgnoreCase) -or
        ((Get-Item -LiteralPath $Folder).Attributes -band [IO.FileAttributes]::ReparsePoint) -or $Id -notmatch '^[a-f0-9]{32}$') {
        throw 'Fixture directory must be a new ordinary directory under hosted runner temp'
    }
    $imagePath = Join-Path $Folder ('cleanup-' + $Id + '.vhd')
    $diskpartScript = Join-Path $Folder ('create-' + $Id + '.txt')
    if ($imagePath -match '["\r\n]' -or (Test-Path -LiteralPath $imagePath) -or (Test-Path -LiteralPath $diskpartScript)) {
        throw 'Invalid or occupied fixture image path'
    }
    $originalDiskNumbers = @(Get-Disk | ForEach-Object Number)
    ('create vdisk file="' + $imagePath + '" maximum=192 type=expandable') | Set-Content -LiteralPath $diskpartScript -Encoding ASCII
    try {
        # DiskPart creates just the uniquely named new file. Partition operations use the image-bound CIM object below.
        & (Join-Path $env:WINDIR 'System32\diskpart.exe') /s $diskpartScript | Out-Host
        if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $imagePath -PathType Leaf)) { throw 'Creation of fixture VHD failed' }
        Mount-FixtureImageForUser $imagePath $AccountSid.Value
        $disk = Get-FixtureDisk $imagePath $originalDiskNumbers
        if ($disk.PartitionStyle -ne 'RAW' -or $disk.NumberOfPartitions -ne 0) { throw 'New fixture VHD is not empty' }
        Initialize-Disk -InputObject $disk -PartitionStyle GPT -ErrorAction Stop | Out-Null
        $disk = Get-FixtureDisk $imagePath $originalDiskNumbers
        $partition = New-Partition -InputObject $disk -UseMaximumSize -AssignDriveLetter -ErrorAction Stop
        if (!$partition.DriveLetter -or $partition.DiskNumber -ne $disk.Number) { throw 'Fixture partition identity mismatch' }
        $label = 'WSM-' + $Id.Substring(0,8)
        Format-Volume -Partition $partition -FileSystem NTFS -NewFileSystemLabel $label -Confirm:$false -ErrorAction Stop | Out-Null
        $volume = $partition | Get-Volume -ErrorAction Stop
        if ($volume.FileSystem -ne 'NTFS' -or $volume.FileSystemLabel -ne $label -or $volume.DriveType -ne 'Fixed') {
            throw 'Fixture volume was not a fixed NTFS volume'
        }
        $root = [string]$partition.DriveLetter + ':\'
        $acl = Get-Acl -LiteralPath $root
        # This new disposable volume is the test user's writable backup destination.
        # The app must still create and verify its separate protected archive folder.
        $rights = [System.Security.AccessControl.FileSystemRights]::Modify
        $rule = [System.Security.AccessControl.FileSystemAccessRule]::new($AccountSid,$rights,[System.Security.AccessControl.AccessControlType]::Allow)
        $acl.AddAccessRule($rule)
        Set-Acl -LiteralPath $root -AclObject $acl
        return [pscustomobject]@{ ImagePath=$imagePath; OriginalDiskNumbers=$originalDiskNumbers; Root=$root; Label=$label; VolumeUniqueId=$volume.UniqueId; AccountSid=$AccountSid.Value }
    } catch {
        if (Test-Path -LiteralPath $imagePath -PathType Leaf) {
            $image = Get-DiskImage -ImagePath $imagePath -ErrorAction SilentlyContinue
            if ($image -and $image.Attached) { Dismount-DiskImage -ImagePath $imagePath -ErrorAction Stop | Out-Null }
            Remove-Item -LiteralPath $imagePath -Force
        }
        throw
    } finally {
        if (Test-Path -LiteralPath $diskpartScript -PathType Leaf) { Remove-Item -LiteralPath $diskpartScript -Force }
    }
}

function Dismount-CleanupFixtureVolume($Fixture) {
    $image = Get-DiskImage -ImagePath $Fixture.ImagePath -ErrorAction Stop
    if ($image.Attached) { Dismount-DiskImage -ImagePath $Fixture.ImagePath -ErrorAction Stop | Out-Null }
    if ((Get-DiskImage -ImagePath $Fixture.ImagePath -ErrorAction Stop).Attached) { throw 'Fixture image remains attached' }
}

function Get-CleanupFixturePartition($Fixture) {
    $disk = Get-FixtureDisk $Fixture.ImagePath $Fixture.OriginalDiskNumbers
    $partitions = @(Get-Partition -DiskNumber $disk.Number | Where-Object { $_.DriveLetter })
    if ($partitions.Count -ne 1) { throw 'Attached fixture volume is unavailable' }
    $partition = $partitions[0]
    $volume = $partition | Get-Volume -ErrorAction Stop
    if ($volume.UniqueId -ne $Fixture.VolumeUniqueId -or $volume.FileSystemLabel -ne $Fixture.Label -or $volume.FileSystem -ne 'NTFS') {
        throw 'Attached fixture volume identity changed'
    }
    return $partition
}

function Set-CleanupFixtureLetter($Fixture, [string]$NewLetter) {
    if ($NewLetter -cnotmatch '^[A-Z]$') { throw 'An exact drive letter is required' }
    $partition = Get-CleanupFixturePartition $Fixture
    if ([string]$partition.DriveLetter -ne $NewLetter) {
        if (Get-Volume -DriveLetter $NewLetter -ErrorAction SilentlyContinue) { throw 'Requested fixture drive letter is occupied' }
        if (Get-PSDrive -Name $NewLetter -ErrorAction SilentlyContinue) { throw 'Requested fixture drive letter is occupied' }
        Set-Partition -InputObject $partition -NewDriveLetter $NewLetter -ErrorAction Stop
    }
    $current = Get-CleanupFixturePartition $Fixture
    if ([string]$current.DriveLetter -ne $NewLetter) { throw 'Fixture volume letter reassignment failed' }
    return ($NewLetter + ':\')
}

function Mount-CleanupFixtureVolumeAtNewLetter($Fixture) {
    Mount-FixtureImageForUser $Fixture.ImagePath $Fixture.AccountSid
    $null = Get-CleanupFixturePartition $Fixture
    $oldLetter = $Fixture.Root.Substring(0,1)
    $occupied = @(Get-Volume | Where-Object DriveLetter | ForEach-Object { [string]$_.DriveLetter })
    $occupied += @(Get-PSDrive -PSProvider FileSystem | ForEach-Object Name)
    $newLetter = @('Z','Y','X','W','V','U','T','S','R','Q','P','O','N','M','L','K','J','I','H','G') |
        Where-Object { $_ -notin $occupied -and $_ -ne $oldLetter } | Select-Object -First 1
    if (!$newLetter) { throw 'No unused fixture drive letter is available' }
    return (Set-CleanupFixtureLetter $Fixture $newLetter)
}
