# Vladstudio Wallpapers (Android, Windows, Linux)

Unofficial apps that change your wallpaper to the artwork of Vlad Gerasimov at
[vlad.studio](https://vlad.studio/), using your own account there. A premium account gets all the wallpapers, a free
account the free ones.

<p align="center">
  <img src="docs/screenshot-gallery.png" width="240" alt="The Android gallery">
  <img src="docs/screenshot-viewer.png" width="240" alt="A wallpaper opened on Android">
  <img src="docs/screenshot-dark.png" width="240" alt="Dark mode on Android">
</p>
<p align="center">
  <img src="docs/screenshot-windows.png" width="48%" alt="The Windows gallery">
  <img src="docs/screenshot-linux.png" width="48%" alt="The Linux gallery">
</p>
<p align="center"><sub>Shown with sample pictures.</sub></p>

- **Android 10+:** [Vladstudio.apk](https://github.com/jonsolberg/vladstudio-wallpapers/releases/latest/download/Vladstudio.apk)
- **Windows 10/11:** [Vladstudio-Windows.exe](https://github.com/jonsolberg/vladstudio-wallpapers/releases/latest/download/Vladstudio-Windows.exe)
- **Ubuntu and other Debian-based Linux:** [vladstudio-wallpapers_all.deb](https://github.com/jonsolberg/vladstudio-wallpapers/releases/latest/download/vladstudio-wallpapers_all.deb),
  then `sudo apt install ./vladstudio-wallpapers_all.deb`

You sign in on vlad.studio's own page inside the app. The app keeps the session on your device and never sees your password.
No artwork is included in the apps or in this repository.

## Building

- **Android:** `cd android && ./gradlew assembleRelease`
- **Linux:** `dpkg-deb --root-owner-group -b linux out.deb`
- **Windows:** `sh windows/build.sh` (needs `mono-devel`, `curl` and `unzip`)

## Credits

All artwork is © Vlad Gerasimov, [vlad.studio](https://vlad.studio/). He has not made or endorsed these apps. His
[terms](https://vlad.studio/terms) apply: personal use only, and no sharing of premium files.
The Windows app includes Microsoft's [WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2) libraries, © Microsoft Corporation.

## Support

The apps are free, open source and have no ads. If you find them useful, you can
[support me on Ko-fi](https://ko-fi.com/jonsolberg) ❤️

[![Support me on Ko-fi](https://img.shields.io/badge/Ko--fi-support%20me-FF5E5B?logo=ko-fi&logoColor=white)](https://ko-fi.com/jonsolberg)

## License

Copyright © 2026 Jon Solberg

This program is free software: you can redistribute it and/or modify it under the terms of the
GNU General Public License as published by the Free Software Foundation, either version 3 of the
License, or (at your option) any later version.

This program is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without
even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
[GNU General Public License](LICENSE) for more details.
