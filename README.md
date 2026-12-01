# UbiPfpPlus

> [!WARNING]
> **Does not work with current Ubisoft Connect (version 175 and newer).**
> Newer versions download avatars directly from Ubisoft's servers and no longer read the local `cache\avatars` folder this tool writes to. Applying a picture succeeds, but Ubisoft Connect never shows it. This also affects the original UbiPfpTool, which uses the same folder. It may still work on older Ubisoft Connect versions; untested.
>
> To change your picture for real, choose one of Ubisoft's preset avatars at [account.ubisoft.com](https://account.ubisoft.com). Custom uploads aren't supported by Ubisoft.

Set a custom Ubisoft Connect profile picture on your own PC. No password, nothing uploaded.

The tool writes your picture into Ubisoft Connect's local avatar cache, so **only you see it** on your machine. Ubisoft's servers and other players are never touched.

| Cropping a picture | Start screen |
|---|---|
| ![Editing a picture with round previews](docs/screenshot-editing.png) | ![Empty window ready for an image](docs/screenshot-empty.png) |

## Features

- No login: your account ID is detected from the Ubisoft Connect folder
- Crop editor: drag to move, scroll to zoom, round previews at 128/64/32 px
- Drag and drop, Ctrl+V paste, and correct rotation for phone photos
- Backs up your original picture, with one-click **Restore original**
- Optionally re-applies your picture when Ubisoft Connect overwrites it, and can stay in the tray
- Optional community pictures: reads the public [kran27/ubipfps](https://github.com/kran27/ubipfps) list (read-only), re-encoding every image before saving it
- Single 43 KB exe that runs on the .NET Framework built into Windows 10/11

## Usage

1. Run `UbiPfpPlus.exe` (from Releases, or build it yourself).
2. Click **Detect** if your account ID isn't filled in.
3. Drop or open an image, adjust the crop, and click **Apply picture**.
4. Restart Ubisoft Connect.

Writing to `Program Files` needs administrator rights, so the tool offers to restart itself as administrator when needed.

## Build

No SDK needed. This uses the C# compiler that ships with Windows:

```powershell
.\build.ps1
```

## Notes

- The default cache folder is `...\Ubisoft Game Launcher\cache\avatars`. Ubisoft Connect 175 and newer don't use any local avatar folder, so changing it won't help there.
- Hooking into Ubisoft Connect's display isn't possible either: its built-in browser has the debugging port disabled. The remaining options (intercepting HTTPS with a custom certificate, injecting into the process, or editing its cached app files) weaken security or tamper with Ubisoft's software, so this tool doesn't do them.
- Settings, backups and your chosen picture are stored in `%APPDATA%\UbiPfpPlus`.
- This is an unofficial tool, not affiliated with Ubisoft.

## License

[MIT](LICENSE)
