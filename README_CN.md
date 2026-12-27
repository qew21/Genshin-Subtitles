# 原神双语字幕插件

基于 [PaddleOCRSharp](https://github.com/raoyutian/PaddleOCRSharp) 文本识别和 [Genshin_Datasets](https://github.com/AI-Hobbyist/Genshin_Voice_Sorting_Scripts/tree/main/AI%20Hobbyist%20Version/Indexs) 原神多语言文本 json 内容。

## 介绍

期望在展示单一语言剧情文本时，可以同时展示其他语言的对应文本，如中->英，英->中，日->中等。

有时候可能喜欢某一语言配音，但对文本理解可能出现偏差。

由于 PaddleOCR 的限制，本项目只能在 64 位带 AVX 指令集的 CPU 上使用。

## 原理

1. **OCR 识别**: 使用 PaddleOCRSharp 识别游戏画面中的文本
2. **文本匹配**: 采用优化后的 n-gram 索引 + Levenshtein 距离算法匹配现有语言包
3. **翻译展示**: 根据匹配结果找到目标语言文本并展示

## 剧情语言包

- **白银之城**使用 [SilverPalace_Data](https://github.com/alt3ri/SilverPalace_Data) 的场景和章节对白表，提供简中、英语、日语、韩语。韩语仅供输出。从旧版 Wiki 数据源升级后，请重新下载所选语言包以补充大世界事件对白。
- **蓝色星原：旅谣**使用 [AzurPromiliaData](https://github.com/X-Zero-L/AzurPromiliaData) 国服和日服的 `story_text` 剧情表，提供简中和日语。
- **明日方舟：终末地**根据 [cep-assets 清单](https://github.com/cmyyx/cep-assets/blob/main/manifest.json) 合并所选语言的所有分片。

在设置里选择游戏和语言，应用后下载，程序会自动转换原始表。手动安装时，请将转换好的 `TextMap*.json` 文件放入 `%APPDATA%\GI-Subtitles` 下对应的 `SilverPalace`、`AzurPromilia` 或 `Endfield` 文件夹。

## 把游戏数据移到其他磁盘

打开 **设置 → 语言包管理**，可以查看当前游戏、全部游戏的占用和 C 盘可用空间。展开 **各游戏占用明细** 可查看存储路径和逐个游戏的大小。手动安装文件后，点 **刷新** 重新统计。

点 **迁移游戏数据**，选择可写的本地 NTFS 固定盘目录。例如选择 `D:\字幕数据` 后，程序会使用 `D:\字幕数据\GI-Subtitles`。确认空间和路径后点 **重启并迁移**。目标子目录必须为空，普通用户即可操作，无需管理员权限或开发者模式。

程序会迁移游戏目录中的语言包、索引和本地配音，并在原路径建立目录联接。已有的手动安装路径仍然有效。以后在 `Games.json` 中新增游戏，重启后会自动使用同一位置。配置、收藏、日志和迁移记录留在原处。可随时在同一页面更换目录或迁回默认位置。

迁移期间请勿修改文件。意外退出后重新启动即可继续。原盘盘符变更时，按提示重新选择包含存储标记的原 `GI-Subtitles` 目录。不要删除以 `.gi-storage-`、`.old-` 或 `.copy-` 开头的目录。程序会保留并校验文件的 Windows 下载来源标记 `Zone.Identifier`。手工联接、硬链接、只读或加密文件，以及其他附加数据流会阻止迁移，请先备份并检查提示中的文件。

## 程序演示

截图展示了程序识别《原神》中的中文对话，并在原文旁显示对应的英文译文。

![原神游戏中的中英双语字幕演示](images/demo.jpg)

## 核心特性

### 🚀 高性能文本匹配器 (OptimizedMatcher)

- **n-gram 索引**: 中文使用 2-gram，英文使用 4-gram，大幅减少候选集
- **FNV-1a 哈希**: 避免创建大量字符串对象，降低内存占用
- **智能分词**: 自动处理多行文本，识别标题和内容
- **模糊匹配**: 支持 OCR 识别错误的容错匹配

### 📹 视频字幕录入

- 支持从视频文件中自动提取字幕
- 可配置识别区域（通过 `demo_region.json`）
- 批量处理视频内容，生成双语字幕

### 🎯 帧检测优化

- 智能检测画面变化，避免重复 OCR
- 仅在文本变化时触发匹配和更新
- 显著降低 CPU 占用和功耗

### 🔊 AI 配音支持

- 本地 AI 配音文件加载
- 在线配音接口支持
- 空白文本自动跳过配音

## 快捷键

默认使用 **DWM 游戏窗口采集**，不会启动 WGC 的捕获提示边框。
可在设置的“画面采集方式”中切换为“屏幕截图（旧方式）”，立即生效并保存选择。旧方式会采到遮挡游戏的其他窗口。
请先选择并打开对应游戏，建议先测试窗口化或无边框窗口的 SDR 画面。
若 DWM 不能提供有效画面，会在提示、活动记录和日志中报告原因，不会自动切换截图后端。

多路检测会在像素清晰度足够时复用同一批画面；单个小识别区仍直接采集，
不会因此强制截取整屏。程序自动限频记录采集、OCR、匹配和显示阶段信息，后台缓冲写入
`%APPDATA%\GI-Subtitles\Diagnostics`，按小时清理超过三天的诊断文件。无需开启调试或点击按钮，
诊断记录不包含字幕原文或截图。

“字幕样式”页可选择已配置的显示区，编辑多行测试字幕并切换明暗背景。
预览使用目标显示器的 DPI 和实际显示框尺寸，放不下时缩放预览并标明比例。
实际字幕仅在溢出时自动缩字，通常不低于 18 DIP；若用户字号更小则保留该值。
到达下限仍放不下时，提示扩大显示区域，并在活动记录中保留原因。

设置中可开启“随当前游戏自动开始识别”（默认关闭，与开机启动独立）。
游戏进入前台且语言包、OCR 引擎和识别区就绪后自动识别；切走或最小化时暂停并隐藏字幕，
回到游戏后重新采集，退出游戏后等待下次启动。快捷键手动暂停后会保持暂停，
再次按启停快捷键恢复自动识别。当前状态及阻塞原因可在设置和活动记录中查看，无需管理员权限。

| 快捷键 | 功能 |
|--------|------|
| `Ctrl+Shift+S` | 启动/暂停 OCR 识别 |
| `Ctrl+Shift+R` | 选择识别区域 |
| `Ctrl+Shift+H` | 隐藏/显示字幕 |

## 技术架构

```
┌─────────────┐    ┌──────────────┐    ┌─────────────┐
│ 游戏画面捕获 │ -> │ OCR 识别     │ -> │ 文本匹配器  │
└─────────────┘    └──────────────┘    └─────────────┘
                                          │
                                          v
┌─────────────┐    ┌──────────────┐    ┌─────────────┐
│ 字幕叠加显示 │ <- │ 翻译文本查找 │ <- │ 语言包数据库 │
└─────────────┘    └──────────────┘    └─────────────┘
```

## 系统要求

- Windows 10/11 64 位
- 支持 AVX 指令集的 CPU
- .NET Framework 4.8
- 内存：至少 2GB 可用内存

## 开发

### 构建

```powershell
# 还原 packages.config、OCR 模型，并用 Visual Studio MSBuild 构建。
# 不要使用 `dotnet build`：本解决方案是 packages.config + .NET Framework。
pwsh -File scripts/Build.ps1 -Configuration Release
```

### 测试

```bash
# 运行单元测试
dotnet vstest GI-Test\bin\Release\GI-Test.dll
```

### CI/CD

本项目使用 GitHub Actions 进行持续集成：

- 每次 Push/PR 自动运行单元测试
- OCR 模型从 Release 下载（不提交到 Git）
- 测试覆盖率：8 个测试用例（7 个通过，1 个条件跳过）

## 许可证

本项目仅供学习和研究使用。

## 致谢

- [PaddleOCRSharp](https://github.com/raoyutian/PaddleOCRSharp) - OCR 引擎
- [Genshin_Datasets](https://github.com/AI-Hobbyist/Genshin_Voice_Sorting_Scripts) - 游戏文本数据
- [Dimbreath/animegamedata2](https://gitlab.com/Dimbreath/animegamedata2) - TextMap 语言包
