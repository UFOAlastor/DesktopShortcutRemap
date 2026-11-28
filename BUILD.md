# 源码构建


从包含 `src` 的目录打开 Windows PowerShell：

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\build.ps1 -Test
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\install.ps1
```

构建调用系统自带的 .NET Framework x64 C# 编译器，输出 `dist\DesktopGameRemap.exe`。安装脚本默认只部署并登记下次登录启动；确认没有重复映射时，可加 `-Launch` 安装后立即启动。`build.ps1 -Test` 还会执行不依赖实体键鼠的策略和按压状态测试。
