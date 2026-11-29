# 构建与验证

在 Windows x64 上进入源码目录，使用 Windows PowerShell 和系统的 .NET Framework 4.x 编译器。

```powershell
.\build.ps1 -Test -UiTest -Package
```

应用输出到 `dist\DesktopShortcutRemap.exe`。`-Test` 运行规则、输入状态、配置兼容和游戏目录测试。`-UiTest` 另在桌面会话打开设置，使用临时游戏清单操作映射和排除页。`-Package` 依照 `release-files.txt` 逐文件创建 `dist\DesktopShortcutRemap-source.zip`。

发布前在目标 Windows 上用普通用户启动 EXE，验证记事本的复制粘贴、自定义键盘与鼠标规则、保存后重启、暂停恢复，以及游戏窗口和桌面之间的切换。记录空闲 CPU、工作集和切换前台时的响应。测试环境产生的设置、诊断、截图和个人目录应保留在本地。

如需安装到当前用户目录并登记自启，可运行 `.\install.ps1`。增加 `-Launch` 会在安装后立即启动。退出程序后可用 `.\install.ps1 -Uninstall` 卸载；自选过目录时请传入同一 `-InstallDir`。
