<div align="center">

<img asstets="asstets/icon.png" alt="Logo" width="96" height="96">

# Mechrevo GCU AUTO Mode Switcher

**面向机械革命笔记本的自动切换性能模式工具**

![Version](https://img.shields.io/badge/version-v0.1.1%20Beta-FFB85C?style=for-the-badge&labelColor=444444)
![Platform](https://img.shields.io/badge/platform-Windows%2010%2B-0078D4?style=for-the-badge&labelColor=444444)
![.NET](https://img.shields.io/badge/.NET-10-512BD4?style=for-the-badge&labelColor=444444)
![Avalonia](https://img.shields.io/badge/Avalonia-11.3.24-8B5CF6?style=for-the-badge&labelColor=444444)

</div>

本项目是面向机械革命笔记本的托盘常驻工具，依据前台应用自动切换性能模式。程序通过本机官方控制中心 GCU 服务（本地 MQTT）读取状态并下发切换，不内置、不替换 GCU，不修改自定义模式名称、数值及风扇曲线等配置，保证程序轻量化。

## ✨ 功能特性

| 功能 | 说明 |
| --- | --- |
| **规则自动切换** | 从运行中的软件或 exe 添加关联规则，设置目标模式与档位；启动、配置变更、GCU 断线重连后自动接管已运行的关联进程。 |
| **模式支持** | 办公模式、均衡模式、狂暴模式（支持狂暴子模式区分）、5 档自定义模式；自定义模式提供列表与参数详情查看。 |
| **电源联动** | 电池供电时强制关闭并锁定自动切换，插电自动恢复；状态变化弹出提示。 |
| **应用通知** | 自绘右下角通知窗，可开关并设置通知停留时长。 |
| **设置与预设** | 通知、通知停留时长、开机自启、屏蔽系统进程、自定义模式查看、预设规则导出与导入。 |

## 💻 运行环境

| 项目 | 要求 |
| --- | --- |
| 操作系统 | Windows 10 19041 及以上 |
| 运行时 | .NET 10 Runtime |
| 控制中心 | 机械革命官方控制中心（GCU 服务） |
| 测试内存占用 | 2~30MB（可能因机而异） |


## 🛡️ 兼容与安全

- 进程枚举仅使用 Toolhelp32 系统快照，不打开目标进程句柄。
- 前台监测使用 `SetWinEventHook`（`OUTOFCONTEXT`）
- 不读取目标进程内存，不使用键鼠模拟，不提升权限。
- 兼容反作弊运行环境


## 一些可能的问题

测试与开发机型为
机械革命极光X 潮玩版  配置：i7 14650HX+RTX5060laptop 属机械革命 50 系，使用官方新版控制台，版本5.56.60.17

对老版控制台与第三方控制台 兼容性未知 请自行测试决断是否使用。

若出现无法连接控制中心  请检查本机 13688 端口是否被占用。

当前处于 BETA 测试阶段，兼容性与潜在问题未知，使用软件期间出现的问题可反馈到邮箱 2819497645@qq.com （最好带截图，感谢🙏）


## 📌 声明

在开发过程中发现机械革命官方 GCU 中已内置相关功能接口，但未在官方控制台中调用。若官方对该功能进行完善支持，本项目可能随时停止维护！

（AI 生成代码项目）
