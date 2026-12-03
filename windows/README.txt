Free HDD Recovery | Windows 10 and 11, 64-bit
Portable preview. Extract the entire ZIP and open Free HDD Recovery.exe.
Every feature is free. Recovery runs offline.

Rescue a drive
Use Find drives and check the model and capacity. System and boot disks are excluded. For imaging, restart as administrator. Choose a folder on a separate directly attached disk with enough free space for the source capacity. Keep the .img and .img.json files together in their original location. Resume verifies the disk identifier and the original image file identity. Moving to another disk or copying the image changes its identity. Output requires a local filesystem supporting the image size and atomic map replacement (NTFS recommended). A map is tied to its original image. A bare imported raw image carries no information about unreadable areas.

The first pass skips difficult 1 MiB blocks. The retry pass reads smaller regions, down to the disk's logical sector size. Stop safely waits for the current Windows read. Unplugged, clicking or repeatedly spinning-down disks may need professional recovery. A read-only source handle prevents this app from writing to the drive during imaging. Windows and other programs can still access mounted volumes. Recovery cannot repair physical damage or unlock encrypted disks.

Recover files
Open a whole-disk or single-volume raw image. The app reads NTFS and FAT folders. Double-click a folder, select files or folders, then Save selected. Ctrl+A selects all items in the current folder. Exports go into a new Recovered files folder beside the image. Keep imported images on a healthy destination disk. The app skips links and records export errors. Known missing sectors cause a file read to fail. Files can still contain pre-existing damage, so check important exports.
Find files by type searches the image for contiguous JPEG, PNG, PDF, BMP, WAV, AVI, WebP and standard ZIP files. It recognizes Office documents with standard DOCX, XLSX and PPTX package structures. JPEG, PNG and PDF candidates are limited to 128 MiB each. Files use their byte offset as their name. Fragmentation, false matches, and overwritten sectors can produce incomplete files.
If the partition table is damaged, Find lost NTFS folders searches sector boundaries for NTFS boot records. Choose any additional volume it finds to browse its folders.

Imaging RAM allowance
Light allows up to 4 MiB of source and read-ahead buffers. Balanced allows up to 64 MiB. Maximum uses available physical and commit headroom while reserving the larger of 2 GiB and one quarter of installed RAM. All modes allocate buffers only when needed. A minimum working buffer is needed even on a PC already under pressure. The app, Windows filesystem cache and scanning metadata use additional memory. Source reads stay sequential and overlap destination writes. Each setting performs the same recovery passes.

Drive settings
Choose the disk and Show volumes. Change a healthy data volume's label or assign an unused drive letter. These operations require administrator privileges and confirmation. Use imaging first if the disk is failing.

Donations
The publisher can put a single HTTPS donation address in donation-url.txt. The Donate button then opens it in the default browser. There are no ads, accounts, subscriptions or paid features.

Build
The source bundle includes the C# files and the DiscUtils 0.16.13 libraries under their included MIT license. Run build.ps1 in Windows PowerShell with .NET Framework 4.8 installed. The portable application is written to bin. This preview is unsigned.

Disk health
Select a disk to read its Windows health status, temperature, power-on hours and available reliability counters. Missing values mean the drive, connection or Windows driver did not supply a reading. System disks appear for health checks only.

Direct SMART reads use the included smartctl 7.5 from smartmontools. Read as administrator opens a Windows permission prompt. USB and RAID controllers may restrict access. If direct SMART data is unavailable, an existing CrystalDiskInfo snapshot matched by model and serial is shown with its original timestamp. The smart folder contains the smartmontools licence and corresponding upstream source. Building a fresh GitHub checkout requires 7-Zip and internet access once to retrieve the pinned upstream release.
