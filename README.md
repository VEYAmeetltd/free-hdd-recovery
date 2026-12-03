# Free HDD Recovery

Free disk recovery software for Windows and macOS from INTIES LTD. The app images readable sectors to a healthy drive and saves progress for later recovery. Downloads, support and preview notes are available on the [project website](https://free-hdd-recovery.gordonbaumgardt.chatgpt.site/).

## Windows

The Windows desktop app finds external disks, creates and resumes rescue images, browses NTFS and FAT folders, and searches by file signature. Disk health reads ATA and NVMe SMART data through smartctl and shows timestamped CrystalDiskInfo readings when available. See [Windows build and recovery instructions](windows/README.txt). Build with Windows PowerShell and .NET Framework 4.8 using `windows/build.ps1`. A fresh checkout requires 7-Zip for the first build. The build script verifies the upstream smartmontools download. Run `windows/test.ps1` for the disposable-disk tests.

## Mac

The universal Mac preview supports Apple silicon and Intel. Its local browser interface uses macOS tools to read external disks and open images read-only in Finder. See [Mac build and recovery instructions](mac/README.txt). Run `go test ./...` and `go build .` inside the mac directory. The GitHub Actions workflow tests simulated failures, resume behavior and an expendable disk image on both Mac architectures.

## Licence and contributions

Both editions are free under the [MIT licence](LICENSE). The Windows ZIP includes the separate smartctl program under GPLv2 or later, its licence and its corresponding source. The distributions include third-party notices. You can [support development through Stripe](https://donate.stripe.com/cNiaER8Ss9WA3Rz6Rxe7m02). All features are available without payment.
