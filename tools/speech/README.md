# 本地语音识别测试

发布包自带模型。以下命令供开发和自动化测试使用，请在 Windows x64 上安装 .NET 10 SDK，然后在项目根目录打开 PowerShell。

```powershell
# 恢复已固定版本的模型及两段普通话测试音频。首次运行需要联网。
.\tools\speech\Get-Model.ps1

# 快速测试和约十分钟音频的加速测试
dotnet run --project tools/speech/SpeechCheck.csproj -c Release
dotnet run --project tools/speech/SpeechCheck.csproj -c Release -- 114

# 对比 40 毫秒和 10 毫秒分包。恢复模型后可单独运行。
dotnet run --project tools/timing -c Release
```

脚本使用 `curl.exe` 和 `tar.exe` 从 [sherpa-onnx 发布页](https://github.com/k2-fsa/sherpa-onnx/releases/tag/asr-models) 获取归档。每次解压前都会校验 SHA-256，校验通过的本地归档可重复使用。只把 [中文流式 Zipformer 14M](https://huggingface.co/csukuangfj/sherpa-onnx-streaming-zipformer-zh-14M-2023-02-23) 的三个 INT8 权重文件和词表放到 `models/zh-14m/`。两段官方测试录音留在 `tools/speech/.cache/test_wavs/`。随附许可及运行库出处见 `models/zh-14m/NOTICE.txt`。

测试程序用 40 毫秒一包的 16 kHz 单声道 PCM 连续送入识别器，检查增量字幕、普通话关键短语、静音断句、重新发声、长音频分段和结束时重复调用。最后一个参数是两段样本交替播放的总次数。测试不使用麦克风，也不会通过扬声器播放。

输出的首字时间按已送入的音频长度计算，包含录音开头的停顿。`tools/timing` 还会打印每次增量更新对应的输入时刻、更新间隔中位数，以及产生更新时单个音频包的处理耗时中位数。RTF 用不含初始化的处理时间除以输入时长。工作集包含命令行程序、.NET、推理运行库和模型。界面、音频采集、浏览器与网络延迟需要另外测量。
