# DesktopShortcutRemap

[简体中文](README.md) · **English**

Customize keyboard shortcuts and mouse buttons in Windows desktop apps. When you switch to an excluded game, your keyboard and mouse keep their original controls. Supports Windows 11 x64 and runs without administrator privileges.

## Getting started

1. Run `DesktopShortcutRemap.exe`. Look for its icon in the notification area or the hidden icons menu.
2. Type a few lines in Notepad and press left `Alt+A` to select everything. By default, mouse button 5 opens Task View.
3. Double-click the tray icon to open **Mappings**. Right-click it to pause or resume remapping, start at sign-in, or exit.

**Interface language** follows Windows by default. Chinese display languages select Simplified Chinese. All other languages select English. To override this, close the settings window, right-click the tray icon, and choose **Language / 语言** → **English**, **简体中文**, or **Use system language**. The change applies immediately and is saved for the next launch. This option is available in builds after v1.0.0.

If PowerToys or your mouse software already handles the same shortcut, turn off the duplicate mapping in one of the apps.

![Mappings window showing the default keyboard and mouse shortcuts](docs/images/mappings.en.png)

## Customizing mappings

Choose **Add**, enter a **Trigger** and an **Output**, then choose **Save**. Pick a key from the list, type a shortcut, or choose **Record** and press a single key or combination. For example, set the trigger to F8 and the output to Ctrl+C to copy with one key. To record a mouse button, press it over the recording button. Saved rules take effect immediately.

| Trigger | Output | Result |
| --- | --- | --- |
| `LeftAlt+C` | `Ctrl+C` | Copy with left Alt+C |
| `Mouse4` | `Ctrl+Shift+T` | Reopen a closed browser tab with mouse button 4 |
| `F8` | `Mouse3` | Middle-click with F8 |

- **Keys** include letters, digits, F1–F24, navigation keys, the numeric keypad, common punctuation and media keys. `Mouse1` through `Mouse5` refer to the left, right, middle and two side buttons. The editor lists all supported keys.
- **Modifiers** include `Ctrl`, `Alt`, `Shift` and `Win`. A trigger of `Ctrl+C` accepts either Ctrl key. `LeftCtrl+C` accepts only the left one. Recording preserves the side you press. A modifier can also be a trigger on its own, such as LeftCtrl for Escape. It fires on release when used alone. Holding it for a chord keeps the chord working. Type a combination manually if Windows intercepts it while recording.
- **Each press produces one output.** Holding the trigger does not repeat the action. Assigning the unmodified left mouse button also takes over ordinary clicks and drags.
- Double-click a rule to edit it or select it and choose **Delete**. You can remove every rule or use **Restore defaults**. The preset maps left Alt with A, X, C, V, Z, F, S, P, N, O and B to the corresponding Ctrl shortcuts, and mouse button 5 to Win+Tab.

Side-button confirmation in Task View is enabled by default under **Mappings**. Press the side button mapped to Win+Tab to open Task View, point at a window thumbnail, then press the same button again to switch. You can confirm as soon as the pointer reaches the thumbnail. Moving or resting the pointer alone keeps Task View open. Confirming over a close button, empty space or a virtual desktop leaves the windows alone.

## Game exclusions

**Automatic exclusions** lists installation folders detected from Steam, Epic, GOG, Ubisoft Connect and Xbox PC. Select a folder to **Allow remapping** or **Exclude selected app**. Xbox detection covers XboxGames-style PC installations on local fixed drives, including custom folders with a standard library marker. Older WindowsApps installations can be excluded manually. The Steam version of Wallpaper Engine appears in this list with remapping enabled by default. Select its folder and choose **Exclude selected app** to turn remapping off for it.

Under **Manual exclusions**, add an executable or folder to keep its original controls. Manual exclusions take priority. Rules follow the foreground window, so a game running in the background does not change how shortcuts work in your editor or browser.

Original input passes through while remapping is paused, while the foreground window is being identified, or when the target runs as administrator. A pending shortcut may be canceled if you switch windows quickly. Exit from the tray before starting a game that prohibits input-hook utilities.

## Sign-in and removal

After enabling **Start at sign-in**, keep the executable in place. To move it, turn off the option first, start the executable from its new location, then enable it again. Run `DesktopShortcutRemap.exe --paused` to start with remapping paused.

To uninstall, turn off **Start at sign-in**, exit from the tray, and delete the executable. You can keep `%LOCALAPPDATA%\DesktopShortcutRemap\settings.json` for a future installation. Input is processed locally and no account is required.

To build from source, see the [build instructions (Chinese)](BUILD.md). To report a problem or request a feature, see the [contributing guide (Chinese)](CONTRIBUTING.md).

DesktopShortcutRemap is distributed under the [MIT License](LICENSE).
