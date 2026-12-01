# UbiPfpPlus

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

- The default cache folder is `...\Ubisoft Game Launcher\cache\avatars`. If your Ubisoft Connect version stores avatars elsewhere, use **Change...**.
- Settings, backups and your chosen picture are stored in `%APPDATA%\UbiPfpPlus`.
- This is an unofficial tool, not affiliated with Ubisoft.

## License

[MIT](LICENSE)
