Free HDD Recovery · Mac preview
INTIES LTD. · Free software under the MIT licence

This universal application includes native executables for Apple silicon and Intel. It opens a private interface in your default browser on your own Mac. Keep the browser tab open during recovery. Quit recovery exits the local service. A closed tab leaves a running job to finish; the idle service exits after three minutes.

Extract the entire ZIP and open Free HDD Recovery.app. This preview has not been signed with an Apple Developer ID or notarized. If your Mac blocks it, use a verified, signed distribution when available. macOS may require permission to read removable media. The app requests read-only access for the selected device through the system authorization dialog. The recovery service runs as your normal user.

Rescue a drive lists external physical disks and excludes the startup disk's backing storage. Choose a destination on another directly attached physical disk with enough room for the entire source disk. Keep the .img and .img.fhr.json map together. The imaging buffer is selectable at 1, 8 or 64 MiB. This setting governs the read buffer, not the memory of the browser or operating system. Stop safely records progress after the current device operation. Resume needs the original image, map and identifiable source media, normally connected to the same port. Disks without usable identity samples can be imaged but cannot be confidently resumed.

Browse image in Finder mounts a raw image read-only through macOS. Copy the required files onto healthy storage and eject the mounted image when finished. Mounting requires an intact filesystem macOS can read. Find files by type scans readable areas for JPEG, PNG, PDF, BMP, WAV, AVI, WebP and ordinary ZIP candidates, including ZIP-based documents saved as .zip. The output folder is created beside the image. Fragmented or overwritten files may be incomplete. Finder browsing is disabled when the recovery map identifies missing sectors. Windows session maps are currently handled by the Windows edition.

Disk health shows the SMART status reported by macOS for each physical disk. Some USB enclosures do not expose SMART. Refresh readings to check again.

Portable tests covered the portable imaging and signature-scanning code, including interrupted jobs, failed sectors and signatures across read buffers. The public GitHub Actions workflow runs the recovery tests, checks disk health enumeration and attaches a disposable image read-only on macOS. Interactive Finder and Gatekeeper launch, permissions prompts and recovery from a physically failing drive still require hands-on testing. The publisher offers the preview free. Contributions through Stripe are optional.

Source build: Install the Go toolchain (tested with Go 1.27.4), open this source directory, and run go test ./... followed by go build . on a Mac. The platform-specific entry point uses macOS diskutil, authopen, hdiutil and osascript. The universal ZIP includes the Go licence and third-party notices. The source bundle includes the release packaging tool.
