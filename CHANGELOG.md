# DesktopShortcutRemap

## 1.0.1 · 2026-11-29

### 中文

- 可用单按 Alt、Ctrl、Shift 或 Win 触发映射。默认新增左 Alt+B → Ctrl+B。
- 在原生任务视图中，指向窗口后再次触发 Win+Tab 即可切换，支持直接按键和键鼠映射。可在映射页单独关闭。
- 更换安装目录后，运行新版会自动更新已有自启路径。
- 按住左 Alt 可以连续使用快捷键，例如先按 A 全选，再按 X 剪切。松开左 Alt 后，单按 X 或 N 恢复为普通输入。
- Steam 版 Wallpaper Engine 现在显示在「自动排除」列表中，默认启用改键。可选中它并停用改键，选择会在下次启动时保留。
- 界面支持简体中文和英语，可在托盘菜单中切换。映射编辑器也会提示如何录入单键，例如用 F8 复制。

升级时先从托盘退出旧版，再替换并运行 `DesktopShortcutRemap.exe`。现有映射和排除设置会保留。

### English

- Map a standalone Alt, Ctrl, Shift or Win press. The defaults now include left Alt+B → Ctrl+B.
- Point to a window in Task View and trigger Win+Tab again to switch using the shortcut itself or a mapped key or mouse button. Toggle this in Mappings.
- Launching a moved installation updates an existing sign-in entry to the current path.
- Keep left Alt held to use consecutive shortcuts, such as A to select all followed by X to cut. Release left Alt to type X or N normally.
- The Steam version of Wallpaper Engine now appears in Automatic exclusions with remapping enabled by default. You can turn it off for that folder, and the choice is saved across restarts.
- Switch between Simplified Chinese and English from the tray menu. The mapping editor now explains how to record a single key, such as F8 for Copy.

To update, exit the previous version from the tray, then replace and run `DesktopShortcutRemap.exe`. Your mappings and exclusion settings are preserved.

## 1.0.0 · 2026-11-29

### 中文

- Windows 11 x64 首个稳定版。下载 `DesktopShortcutRemap.exe` 后双击运行，在通知区域双击图标即可编辑规则。
- 支持键盘快捷键与鼠标按键之间的自定义映射。默认用左 Alt 组合键执行常用 Ctrl 快捷操作，用鼠标侧键 5 打开任务视图。
- 自动识别 Steam、Epic、GOG、Ubisoft Connect 和受支持的 Xbox PC 安装目录，在游戏中保留原键位。也可手动排除程序或目录。
- 托盘菜单支持暂停、恢复和随登录启动。映射规则保存在本机。

### English

- First stable release for Windows 11 x64. Download and run `DesktopShortcutRemap.exe`, then double-click its notification area icon to edit rules.
- Customize mappings between keyboard shortcuts and mouse buttons. The default preset uses left Alt for common Ctrl shortcuts and mouse button 5 for Task View.
- Keep original controls in games detected from Steam, Epic, GOG, Ubisoft Connect, and supported Xbox PC installation folders. You can also exclude an executable or folder manually.
- Pause or resume remapping and enable launch at sign-in from the tray menu. Rules are saved locally.
