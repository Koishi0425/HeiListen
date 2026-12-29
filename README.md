<div align="center">

# HeiListen · 黑听助手

**直播放在后台，字幕留在眼前。**

[![Build and release](https://github.com/Koishi0425/HeiListen/actions/workflows/release.yml/badge.svg?branch=main)](https://github.com/Koishi0425/HeiListen/actions/workflows/release.yml)
[![GitHub Release](https://img.shields.io/github/v/release/Koishi0425/HeiListen?label=Windows%20x64)](https://github.com/Koishi0425/HeiListen/releases/latest)

[下载完整版](https://github.com/Koishi0425/HeiListen/releases/latest/download/HeiListen-win-x64.zip) · [下载精简版](https://github.com/Koishi0425/HeiListen/releases/latest/download/HeiListen-win-x64-lite.zip) · [全部版本](https://github.com/Koishi0425/HeiListen/releases) · [反馈问题](https://github.com/Koishi0425/HeiListen/issues)

<img src="docs/captions.png" width="720" alt="屏幕底部两行字幕，上句为灰白色，当前一句为亮白色">

</div>

工作或打游戏时，想听直播，却没法一直看画面？HeiListen 能单独听一个浏览器标签页，在本机把普通话转成字幕。字幕置顶显示在屏幕下方，鼠标可以穿透，点击和键盘焦点留给你正在用的应用。

## 下载与运行

适用 **Windows 11 x64**。两个版本都包含中文模型，无需配置 API 密钥或安装浏览器扩展。

| 下载 | 适合谁 |
| --- | --- |
| [完整版 · HeiListen-win-x64.zip](https://github.com/Koishi0425/HeiListen/releases/latest/download/HeiListen-win-x64.zip) | **首次使用推荐**。已包含 .NET 桌面运行时 |
| [精简版 · HeiListen-win-x64-lite.zip](https://github.com/Koishi0425/HeiListen/releases/latest/download/HeiListen-win-x64-lite.zip) | 已有 [.NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/10.0) 的电脑 |

完整解压 ZIP，双击 **黑听助手.exe**。请保留同目录里的 DLL 和 `models` 文件夹。GitHub 自动生成的 `Source code` 是开发用源码，里面没有可执行程序和权重。

## 一分钟上手

1. 在 Edge 或 Chrome 打开直播间并开始播放。
2. 在助手里选 **浏览器标签页**，选择浏览器并点 **选择标签页**。
3. 在打开的本机页面点击选择按钮，按标题找到直播间，勾选 **共享标签页音频** 后确认。保留此页，切回工作或游戏。
4. 点 **桌面预览**，调好字号、背景、距底边和显示器。最小化后助手会进入系统托盘。

<p align="center">
  <img src="docs/desktop.png" width="448" alt="HeiListen 界面，显示标签页选择、声音延后和悬浮字幕设置">
</p>

只听一个独立播放器时，也可以选 **应用窗口**，按标题选择目标窗口并开始转写。这种方式会采集同一进程树的声音，同一浏览器的其他标签页可能混进来。

### 让声音和字幕对上

**浏览器标签页** 模式会先将声音送去识别，再播放选中标签页的声音。游戏和其他应用的声音保持原样。先试默认的 **450 毫秒**，听几句话再调。

| 听到的效果 | 调整「声音延后」 |
| --- | --- |
| 声音先到，字幕还没出来 | 往右调，先试 550 毫秒 |
| 字幕先到，声音还没跟上 | 往左调，先试 350 毫秒 |
| 要回去看画面，或听到了双重声音 | 调到 0 后重新共享，恢复浏览器原声 |

可调范围为 0–1500 毫秒，每步 50 毫秒。以 0 启动后，如需重新开启补偿，请停止共享、调大数值并重新选择标签页。**应用窗口** 模式保持原声。

## 常见问题

- **游戏里看不到字幕**　先试「桌面预览」并检查显示器和「置顶显示」。游戏推荐用无边框全屏，独占全屏可能遮住字幕。
- **助手一直显示等待声音**　确认页面仍在播放，选择了正确的标签页且共享了音频。受保护的媒体可能无法采集。
- **想临时隐藏字幕**　按窗口右下角的快捷键，优先使用 `Ctrl + Alt + H`。隐藏时仍在识别，点「停止转写」才会释放模型。
- **谁能看到我的音频**　助手在本机运行，不申请麦克风权限，不保存录音、画面和转写历史。标签页模式通过本机 `127.0.0.1` 传递音频，选中后立即停止画面轨道。样式等偏好保存在 `%LOCALAPPDATA%\Heiting\settings.json`，沿用旧版路径。
- **支持哪些语言**　自带模型面向普通话。方言、多人同时讲话、背景音乐和专有名词可能影响识别。

## 开发与发布

在 Windows x64 上安装 .NET 10 SDK，在仓库根目录打开 PowerShell，运行 `.\build.ps1`。脚本会恢复模型、构建两个版本、运行启动自检，并将 ZIP 和 SHA-256 校验值写到 `dist\release\`。首次构建需要联网。

- [开发指南、测试与版本发布](docs/development.md)
- [使用说明](使用说明.txt) · [语音识别测试](tools/speech/README.md)
- [语音模型、sherpa-onnx 和 ONNX Runtime 的来源与许可](models/zh-14m/NOTICE.txt)
