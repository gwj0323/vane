# Vane 风翎

技嘉主板的风扇、灯光和电源控制工具，用来替代官方的 GIGABYTE Control Center。

Windows 11 / WinUI 3 / .NET 10。与技嘉公司无关。

## 功能

- 总览：CPU / GPU 温度、风扇转速、功耗，以及最近两分钟的走势
- 风扇：BIOS 自动、固定转速、温控曲线（可拖动编辑）
- 过温保护：任一温度超过阈值时风扇全速，降温后恢复原设置
- 灯光：通过 USB HID 控制板载 RGB（常亮、呼吸、闪烁、循环）
- 电源计划切换；查看并停止技嘉的后台服务（EasyTune 等）

## 原理

没有使用或逆向 GCC 的代码和驱动。

| 功能 | 实现 |
| --- | --- |
| 温度、转速、功耗 | [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) |
| 底层硬件访问 | [PawnIO](https://github.com/namazso/PawnIO)（签名驱动） |
| 风扇调速 | 经 LibreHardwareMonitor 写 Super I/O 芯片的 PWM |
| RGB | [HidSharp](https://www.zer7.com/software/hidsharp) 发送 HID Feature Report，协议参考 OpenRGB 等社区资料 |
| 电源计划 | Windows `powrprof.dll` |
| 主板 / BIOS 信息 | WMI |

各模块之间通过一条进程内的消息总线通信（仿 CAN 总线的仲裁 ID 与优先级），过温保护等紧急消息优先派发。

## 支持的硬件

- 监控：LibreHardwareMonitor 支持的台式机基本都可以
- 风扇调速：取决于 LibreHardwareMonitor 能否写入主板的 Super I/O 芯片；笔记本一般不行
- RGB：仅技嘉主板上的 ITE IT8297 / IT5701 / IT5702 / IT5711

## 现状

早期版本，请谨慎使用：

- 风扇调速还没有在实机上验证过
- RGB 只验证了数据能发送到 IT5711，灯效是否完全正确取决于协议细节
- 程序退出时会把风扇交还 BIOS 控制

## 下载

到 [Releases](https://github.com/gwj0323/vane/releases) 下载：

- `Vane-Setup-x.y.z.exe`：安装版，带开始菜单和桌面快捷方式，可在系统设置里卸载（卸载时会一并删除开机启动任务）
- `Vane-x.y.z-win-x64-portable.zip`：便携版，解压后运行 `Vane.exe`，整个文件夹要放在一起

不需要另外安装 .NET。

## 运行

需要管理员权限（读取 CPU 温度和控制主板风扇）。首次运行如果提示缺少 PawnIO，可以在程序里一键安装，或：

```
winget install namazso.PawnIO
```

技嘉 EasyTune 服务运行时会占用风扇控制，可以在「电源与服务」页停止。

关闭窗口后 Vane 默认留在托盘里继续运行，风扇设置和过温保护保持生效；右键托盘图标可以退出。设置里可以改成关闭即退出，也可以开启开机自启动（用计划任务以最高权限在登录时后台启动，所以不会弹 UAC）。同一时间只会运行一个 Vane。

## 构建

```
dotnet build OpenGCC.slnx -c Release -p:Platform=x64
```

测试（不访问硬件的部分）：

```
dotnet test tests/OpenGCC.Tests/OpenGCC.Tests.csproj --filter "Category!=Hardware"
```

`Category=Hardware` 的测试会读写真实硬件（包括 RGB 和电源计划），只在自己的机器上运行。

打包（需要 Inno Setup 6：`winget install JRSoftware.InnoSetup`），安装包和便携版输出到 `dist/`：

```n.\tools\build_installer.ps1
```

## 目录

```
src/OpenGCC.App                 WinUI 界面（输出 Vane.exe）
src/OpenGCC.Bus                 消息总线
src/OpenGCC.Modules.Hardware    监控、风扇、温控曲线、过温保护
src/OpenGCC.Modules.Rgb         ITE RGB 控制
src/OpenGCC.Modules.System      电源计划、系统信息、服务管理
src/OpenGCC.Modules.Updates     检查新版本和驱动更新
src/OpenGCC.Service             Windows 服务宿主（可选）
tests/OpenGCC.Tests             测试
tools/make_icon.ps1             图标生成脚本
tools/build_installer.ps1       打包脚本
installer/                      Inno Setup 安装包脚本
```

## 许可证

[MIT](LICENSE)。依赖的 LibreHardwareMonitor（MPL-2.0）、HidSharp（Apache-2.0）各自遵循其许可证。
