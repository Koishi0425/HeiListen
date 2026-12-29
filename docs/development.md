# HeiListen 开发与发布

## 项目结构

| 路径 | 内容 |
| --- | --- |
| `HeiListen.slnx` | .NET 10 解决方案，包含主程序和验证工具 |
| `src/Desktop` | WPF 控制窗口、系统托盘、悬浮字幕和本机浏览器共享页 |
| `src/Capture` | 用 Windows WASAPI 采集选定进程及子进程的声音 |
| `src/Speech` | sherpa-onnx 在线识别、静音处理、断句和模型校验 |
| `models/zh-14m` | 模型和运行库的许可证、来源说明、构建时恢复的权重 |
| `tools` | 模型恢复脚本、语音样本测试、音频链路及界面验证 |
| `.github/workflows/release.yml` | Windows 编译、验证、打包和 GitHub Releases 发布 |

## 从源码启动

使用 Windows 11 x64、.NET 10 SDK 与 PowerShell。项目通过 `global.json` 使用本机已安装的 .NET 10 稳定版 SDK。模型脚本调用 `curl.exe` 和 `tar.exe`，首次还原需访问 GitHub Releases 和 NuGet。

```powershell
.\tools\speech\Get-Model.ps1
dotnet build HeiListen.slnx -c Release
dotnet run --no-build --project src/Desktop -c Release
```

脚本检查模型归档的 SHA-256，提取三个 INT8 权重、词表和两段测试录音。录音只保存在本机的 `tools/speech/.cache`。启动识别时，程序还会逐一校验四个模型文件。

## 测试

在仓库根目录执行。前两个测试也在 GitHub Actions 上运行。

```powershell
dotnet run -c Release --project tools/tabtest
dotnet run -c Release --project tools/speech
```

| 本地测试命令 | 核对内容 |
| --- | --- |
| `dotnet run -c Release --project tools/timing` | 40 和 10 毫秒分包的首字时间与增量输出间隔 |
| `dotnet run -c Release --project tools/desktop` | 离屏渲染、模拟按实时速度传入普通话，打印内存和首字时间 |
| `dotnet run -c Release --project tools/browser` | 独立的无界面浏览器和合成立体声，检查延迟切换和回退，不执行真实共享授权 |
| `dotnet run -c Release --project tools/overlay` | 短暂显示字幕，检查置顶、鼠标穿透与定位 |
| `dotnet run -c Release --project tools/capture` | 播放两段低音量测试音，检查进程隔离与取消 |

提交前请用正常浏览器手动验证一次共享、切换声音补偿、关闭共享和恢复原声。独占全屏与混合 DPI 多屏需要在对应环境中验证。

### 性能参考

在 i9-13900H、Windows 11 x64 上，用内置测试工具和两段普通话样本测得以下结果。性能随机器负载和音频内容变化。

- 音频每包 40 毫秒，提前加载模型后，桌面端从收到首包到第一个识别事件约 0.75 秒，包含录音开头的静音。后续增量输出间隔中位数为 320 毫秒。首字时间不能直接用作播放补偿量。
- 测试进程的转写私有内存约 117–120 MiB，工作集约 189–196 MiB。数据不包含游戏和浏览器。
- 冷启动最多缓冲 3 秒，正常运行后积压超过约 1 秒会舍弃旧音频。长时间静音会跳过推理。

### 声音补偿

浏览器页面与助手在本机通过 WebSocket 通信。连接时校验会话口令和来源。浏览器把单声道 PCM16 音频以 16 kHz 发送到识别器。开启补偿时，页面请求[抑制所选标签页的直接播放](https://developer.chrome.com/blog/screen-sharing-improvements-in-chrome-109)，确认音轨设置后，通过独立的立体声通道播放延后的声音。滑动时两个延迟节点交叉淡变，识别输入始终保持实时。

## 打包与发布

```powershell
# 生成两个 ZIP、校验文件和本地根目录启动程序
.\build.ps1

# 只打包，模拟一次带版本号的发布，不改本地启动程序
.\build.ps1 -PackageOnly -Tag v1.1.0
```

打包使用干净的暂存目录。每个版本都会执行 `黑听助手.exe --self-test`，用静音样本检查本机库和模型能否加载。该选项不启动采集，不显示主窗口。两个压缩包及 `SHA256SUMS.txt` 在 `dist/release`。根目录的开发版启动程序依赖 `dist/win-x64` 和本机 .NET 10 Desktop Runtime。

推送到 `main`、提交面向 `main` 的拉取请求或在 Actions 页面手动运行，会触发构建和打包。构建产物保留 7 天。只有推送格式为 `v主版本.次版本.修订号` 的稳定版标签才会创建公开 Release。版本号来自标签并写入可执行文件。

下一次发布时，先更新 `src/Desktop/Desktop.csproj` 中的开发版本，确认主分支构建通过，再对准备发布的提交打标签。下面以 `v1.1.1` 为例。

```powershell
git switch main
git pull --ff-only
git tag v1.1.1
git push origin v1.1.1
```

发布任务只下载同次构建的产物，校验 SHA-256 和标签指向的提交，再用 GitHub 内置令牌创建 Release，无需个人访问令牌。发布后请核对 [Releases](https://github.com/Koishi0425/HeiListen/releases) 的两个压缩包及校验文件。
