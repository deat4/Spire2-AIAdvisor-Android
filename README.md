# Spire2-AIAdvisor-Android

> 在 **Android 手机**上运行《杀戮尖塔 2》（Slay the Spire 2）**AI 决策学习（[Spire2_AIAdvisor](https://github.com/zyf072/Spire2_AIAdvisor) / [SpireNet v2.2](https://github.com/YuuLuo/spirenet)）** 的完整开源方案——支持 **100% 手机本地离线推理（Termux + Ubuntu ARM64 + PyTorch CPU）** 与 **PC 局域网 / USB 算力桥接** 双模式。

---

## 为什么需要这个项目？

PC 版 `Spire2_AIAdvisor` 虽然模组前端是跨平台的 C#（`.NET 9`），但其推理后端依赖内嵌的 **Windows x64 / macOS Apple Silicon** 原生 `python` + `PyTorch` 运行时（`runtime.pack`），直接放进安卓移植版（[Sts2MobileLauncher](https://github.com/ModinMobileSTS/Sts2MobileLauncher)）会因以下原因无法运行：

1. Android `arm64-v8a` 无法执行 Windows/macOS 原生二进制；
2. Android 15/16（`targetSdk >= 35`）SELinux 策略禁止游戏 App 在私有目录中直接 `exec()` 外部可执行程序；
3. 在 Termux `proot` 中如果沿用 `subprocess.Popen` 二次拉起 `worker.py` 子进程，极易发生管道死锁导致请求超时。

### 本项目的解决方案

```text
┌─────────────────────────────────────────────┐
│  Android 手机 (Sts2MobileLauncher / v0.114) │
│  AlphaDefectAdvisor.dll (TCP 桥接改造版)     │
│  跳过 runtime.pack，走纯文本 JSON-Lines TCP  │
└─────────────────────┬───────────────────────┘
                      │ 127.0.0.1:18765 (优先) / 局域网 IP:18765 (回退)
         ┌────────────┴────────────┐
         ▼                         ▼
┌─────────────────────┐   ┌─────────────────────────┐
│ 模式 A：手机纯离线   │   │ 模式 B：PC 局域网 / USB │
│ Termux + Ubuntu     │   │ pc_ai_server.py         │
│ local_ai_server.py  │   │ 复用 PC 已有模型与算力   │
│ 进程内直推 PyTorch   │   │ 手机零发热、零模型占用   │
└─────────────────────┘   └─────────────────────────┘
```

### 实测表现（小米 15 Pro / 骁龙 8 Elite / Android 16）

* **游戏版本**：《杀戮尖塔 2》测试版 `v0.114.0`（通过 `Sts2MobileLauncher v0.1.14`）
* **模型**：SpireNet v2.2 全 6 角色（含愚者 Fool）
* **本地加载耗时**：**`539 ms`（0.54 秒）** 加载铁甲战士模型（PyTorch `2.15.0+cpu` `aarch64`，进程内直推）
* **手机游戏目录额外占用**：仅 **3.5 MB**（不含模型权重；离线模式 6 角色模型存放于 Termux 内约 520 MB）

---

## 快速开始

### 前置准备

1. 手机已安装 [Sts2MobileLauncher](https://github.com/ModinMobileSTS/Sts2MobileLauncher/releases)（推荐 `v0.1.14+`）并导入正版《杀戮尖塔 2》游戏文件（`v0.114.0` 或 `v0.111.x`）；
2. 已获取上游 [Spire2_AIAdvisor](https://github.com/zyf072/Spire2_AIAdvisor/releases) 官方安装包中的资源（`AlphaDefectAdvisor.pck`、`AlphaDefectAdvisor.json`、`vocab.txt`、`assets/`、`cardstats/`、`spirenet/` 模型与词表）以及 `BaseLib`；
3. 从本仓库 **Releases** 下载对应游戏版本的 `AlphaDefectAdvisor.dll`（或按下方说明自行用 `patches/ClockedWorker.cs` 编译）。

---

### 步骤 1：将模组部署到手机

将以下文件放入手机 `com.megacrit.sts2re` 的 `files/mods/AlphaDefectAdvisor/`（同时确保 `files/mods/BaseLib/` 已存在）：

* `AlphaDefectAdvisor.dll`（本仓库提供的 TCP 桥接版）
* `AlphaDefectAdvisor.json`、`AlphaDefectAdvisor.pck`、`vocab.txt`、`assets/`、`cardstats/`、`spirenet/vocab.json`
* `remote_worker.txt`（参考 `config/remote_worker.example.txt`，每行一个 `host:port`，按顺序自动尝试连接）：
  ```text
  127.0.0.1:18765
  192.168.1.100:18765
  ```

> 电脑连接 USB 调试后，也可以直接修改并运行 `scripts/deploy_to_phone.ps1` 一键推送。

---

### 步骤 2A：手机 100% 离线本地推理（推荐出门/断网使用）

1. 在手机上安装 **GitHub 版** [Termux](https://github.com/termux/termux-app/releases)（`arm64-v8a`），打开一次完成初始化；
2. 将官方包的 `worker.py`、`spirenet/`（含 `.pt` 模型权重）以及本仓库的 `server/local_ai_server.py`、`scripts/setup_termux.sh` 放到 Termux 目录 `$HOME/SpireAI/`（或 `/sdcard/SpireAI/`）；
3. 在 Termux 中执行一次初始化脚本：
   ```bash
   bash ~/SpireAI/setup_termux.sh
   ```
   脚本会自动安装 `proot-distro` + `Ubuntu (ARM64)` + `Python 3` + `NumPy` + `PyTorch CPU`，并注册全局快捷命令 **`ai`**。
4. 以后每次开玩前，打开 Termux 输入：
   ```bash
   ai
   ```
   看到 `[LocalAI] Listening on 127.0.0.1:18765 (in-process, fast!)` 后切回《杀戮尖塔 2》即可！
5. **防杀后台建议**：在系统设置中将 Termux 的省电策略设为“无限制”，并在最近任务中加锁。

---

### 步骤 2B：PC 局域网 / USB 算力桥接（适合在家省电）

1. 在电脑上安装 Python + PyTorch，修改 `server/pc_ai_server.py` 中的 `MOD_DIR` 为你电脑上的 `AlphaDefectAdvisor` 模组路径；
2. 运行：
   ```bash
   python server/pc_ai_server.py
   ```
   * **USB 连接**：在电脑执行 `adb reverse tcp:18765 tcp:18765`，手机直接连 `127.0.0.1:18765`；
   * **Wi-Fi 无线连接**：将电脑局域网 IP 写入手机的 `remote_worker.txt` 第二行即可无线直连（Windows 防火墙放行 `18765` 端口）。

---

## 自行从源码编译 DLL

1. 克隆 [zyf072/Spire2_AIAdvisor](https://github.com/zyf072/Spire2_AIAdvisor)；
2. 用本仓库的 [`patches/ClockedWorker.cs`](patches/ClockedWorker.cs) 替换上游的 `src/Runtime/ClockedWorker.cs`（正式版 v0.111.x 替换 `ClockedWorker.cs`）；
3. 使用 `.NET 9 SDK` 执行 `scripts/build_android_dll.ps1` 或手动运行：
   ```powershell
   dotnet build AlphaDefectAdvisor.csproj -c Release `
     -p:GameDir="<游戏 data_sts2_windows_x86_64 目录>" `
     -p:BaseLibPath="<BaseLib.dll 路径>"
   ```

---

## 目录说明

| 路径 | 说明 |
| --- | --- |
| `patches/ClockedWorker.cs` | 改造后的 C# Worker 客户端，支持多地址 TCP 自动回退、跳过本地 `runtime.pack` 与本地权重校验 |
| `server/local_ai_server.py` | 手机 Termux 专用进程内直推服务器（避免 `proot` 下 `subprocess.Popen` 管道死锁） |
| `server/pc_ai_server.py` | PC 端 TCP 桥接服务器（局域网 / USB `adb reverse`） |
| `scripts/setup_termux.sh` | Termux 一键部署 Ubuntu + PyTorch CPU + `ai` 快捷命令 |
| `scripts/build_android_dll.ps1` | 可复现编译脚本 |
| `scripts/deploy_to_phone.ps1` | ADB 一键推送到手机 `com.megacrit.sts2re` 与 Termux |
| `config/remote_worker.example.txt` | 连接地址配置示例 |

---

## 致谢与许可

本项目采用 **MIT 许可证**（详见 [LICENSE](LICENSE)）。本仓库不包含任何《杀戮尖塔 2》游戏本体文件或预训练模型权重文件，请从以下上游项目合法获取：

* [zyf072/Spire2_AIAdvisor](https://github.com/zyf072/Spire2_AIAdvisor) — AI 决策学习模组（MIT License）
* [YuuLuo/spirenet](https://github.com/YuuLuo/spirenet) — SpireNet 强化学习模型与权重（MIT License）
* [ModinMobileSTS/Sts2MobileLauncher](https://github.com/ModinMobileSTS/Sts2MobileLauncher) — 安卓端《杀戮尖塔 2》启动器
