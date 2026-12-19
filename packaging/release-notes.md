## Install

| System | Download |
| --- | --- |
| Windows (Intel or AMD) | `sinew-studio-…-win-x64.msi` |
| Windows on Arm | `sinew-studio-…-win-arm64.msi` |
| macOS on Apple silicon (M1 and later) | `sinew-studio-…-osx-arm64.dmg` |
| macOS on Intel | `sinew-studio-…-osx-x64.dmg` |
| Linux | `sinew-studio-…-linux-x64.zip` or `…-linux-arm64.zip` |

Every download carries the matching `sinew` program, so nothing else needs installing. The zip files hold the same program for every system, to run without installing. `SHA256SUMS` lists the checksum of each file.

Studio is not code-signed yet, so the system asks once before the first start:

- **Windows:** the MSI installs Studio in Program Files, adds it to the Start menu and opens `.snw` and `.snwnb` files with it. If SmartScreen says it protected your PC, choose **More info**, then **Run anyway**. A newer MSI replaces the installed version; uninstall from Settings, Apps.
- **macOS 14 or later:** open the disk image and drag Sinew Studio to Applications. The first time you open it, macOS says it cannot check it for malicious software: choose **Done**, then open **System Settings, Privacy & Security** and choose **Open Anyway** next to Sinew Studio. Or run `xattr -dr com.apple.quarantine "/Applications/Sinew Studio.app"` once in Terminal.
- **Linux:** unzip and run `./sinew-studio`. Reports show in the pane when WPE WebKit is installed, else in their own window (WebKitGTK).

