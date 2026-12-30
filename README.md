# rzmouse

Change the DPI and polling rate of your Razer mouse without Razer Synapse.

## Download

**[Download rzmouse-tray.exe](https://github.com/your-cool-friend/rzmouse/releases/latest/download/rzmouse-tray.exe)**

There is nothing to install. You need 64-bit Windows 10 or 11.

1. Put the file in a folder where it can stay, then open it.
2. Windows may warn you because the app isn't signed. If you trust it, click **More info**, then **Run anyway**.
3. The settings window opens. Closing it keeps the app in the tray by the clock; click the blue mouse icon to open it again. To quit, right-click the icon and choose **Exit**.

**To update,** click **Check for updates** in the settings window. If there is a newer version on GitHub, the app downloads it, replaces itself and starts again, with your settings unchanged. The app only goes online when you click that button.

Versions before 1.1.3 don't have the button: download the new version and open it instead. It closes the old one, replaces it in its folder and starts it again. You can then delete the download. An old copy is found if it is running or starts with Windows; from version 1.1.2 on, it is always found unless you moved it.

## What it does

- **Current settings:** the DPI and polling rate your mouse is using are shown at the top.
- **DPI:** click a value to switch to it. Click **Edit** or **+** to choose up to five values; the DPI button on your mouse switches between the same ones. Mice without stages get common values to click, and **Edit** sets any other. For different horizontal and vertical DPI, enter both, like `800x1600`.
- **Polling rate:** click the rate you want. Only rates your mouse supports are shown.
- **Start with Windows:** opens the app in the tray when you sign in. If you move the file, open it once from its new folder to keep this working.
- **Turn off / Turn back on:** stops Razer's own software and keeps it from starting with Windows, without uninstalling it. You can undo this at any time.
- **Uninstall...:** opens Razer's own uninstaller. If it shows a list of apps, open its menu and choose **Uninstall All**, then restart Windows. You can't undo this from the app.

Turning off or uninstalling Razer's software affects all your Razer devices, including lighting, macros and profiles.

## Will it work with my mouse?

It should work with most Razer mice from about 2014 on, by cable or USB dongle. So far it has only been tested on a real DeathAdder V3. Bluetooth and some older models aren't supported.

Stay within the DPI range your mouse is rated for. The app can't look up that limit.

If Synapse is running, it may overwrite your settings.

## Command line (optional)

`rzmouse.exe` on the [releases page](https://github.com/your-cool-friend/rzmouse/releases/latest) does the same mouse settings from a terminal:

```
rzmouse get
rzmouse dpi 1600
rzmouse stages 400 800 1600
rzmouse poll 1000
```

If you keep it in the same folder as `rzmouse-tray.exe`, it is updated along with it.

## Build from source

You don't need to install anything; it uses the C# compiler that comes with Windows.

1. Click **Code > Download ZIP** on this page and extract it, or clone the repository.
2. If the app is running from that folder, exit it from the tray.
3. Run `build.cmd`. It creates `rzmouse-tray.exe` and `rzmouse.exe` in the same folder.

## Contributing

- **Something not working?** [Open an issue](https://github.com/your-cool-friend/rzmouse/issues) with your mouse model, how it's connected, and the message the app shows. Reports that a model works are useful too.
- **Want to change the code?** Fork the repository, make your change, check that `build.cmd` succeeds, try it with your mouse, and open a pull request. The compiler only supports C# 5, so newer syntax won't build.

The mouse protocol comes from the work of the [OpenRazer](https://github.com/openrazer/openrazer) project. This project is not affiliated with Razer.
