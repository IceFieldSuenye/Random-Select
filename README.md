# 随机抽取器（Random Select）

> **AI 生成提示**
>
> 本项目的大部分代码、文档与界面素材由 AI（DeepSeek）生成或辅助生成，可能存在错误、遗漏或不合理的实现。使用前请自行评估风险；发现问题欢迎反馈。

一款面向 Windows 的随机抽取工具，支持卡池管理、加权随机、抽卡动画、历史记录、抽取报告、封面编辑与多语言界面。

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D4.svg)](#系统要求)

## 下载

最新版本：**3.82.2**

- [下载 Random-Select-3.82.2.exe](https://github.com/IceFieldSuenye/Random-Select/releases/latest)
- [全部版本与历史源码](https://github.com/IceFieldSuenye/Random-Select/releases)

> 发布包只提供 3.82.2 一个 exe；更早的版本以源码形式提供，不再提供 exe。

## 功能

- **卡池管理**：新建、导入、导出、复制、重命名；支持为卡池设置保护密码，将名单、封面、高级规则与个性化内容加密保存；本机当前 Windows 用户可免密抽取，换设备需密码或恢复文件；导出与复制保留保护。
- **随机抽取**：单次 / 多次抽取、不重复抽取、加权概率。
- **高级抽卡规则**：保底、UP、光锥等规则，以及抽取详情与概率统计。
- **抽取动画与结果页**：抽取过程动画、结果展示与再次抽取。
- **历史记录与报告**：记录每次抽取，生成抽取报告（长图 / PDF）并分享。
- **封面编辑**：裁剪、文字、画笔、橡皮擦、图层与撤销。
- **个性化**：浅色 / 深色主题、背景模糊、动画开关、简洁 / 详细布局。
- **多语言界面**：内置简体中文与英文，也可导入 `.lang` 语言文件（见[语言](#语言)）。
- **欢迎页与帮助**：首次启动引导，软件内提供完整帮助。

## 系统要求

- Windows 10 1809（Build 17763）或更高版本 / Windows 11（x64）
- 不再支持 Windows 7、Windows 8、Windows 8.1
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)（发布包为框架依赖的单文件程序）

## 使用

1. 下载 `Random-Select-3.82.2.exe` 并双击运行；如果提示缺少运行时，先安装 .NET 10 Desktop Runtime。
2. 首次启动时按欢迎页提示选择卡池文件夹与资源文件夹。
3. 在「选项 → 帮助」中查看卡池结构、抽取规则和各项设置的详细说明。

启动参数（可选）：

- `--mute`：静音启动，关闭背景音乐与音效，仅对本次运行生效。

设置与日志保存在 `%APPDATA%\Random Select`（`settings.ini` 为设置，`logs` 为运行日志）。

卡池以文件夹为单位保存，每个卡池包含名单文件与封面等资源；具体格式见软件内帮助页。

## 语言

程序内置简体中文与英文。界面文本全部使用唯一的命名空间 ID，不硬编码在代码里，因此可以自行制作和修改语言。

### 导入语言

- 把语言文件（例如 `fr-FR.lang`）放入程序目录的 `Resource` 文件夹，启动后在「选项 → 常规 → 语言」的下拉中选择即可。
- 也可以在「语言」卡片点「添加语言」，直接选择文件导入。
- 内置语言同时嵌入程序，删除 `Resource` 文件夹也能正常使用；外部文件优先于内置文件。

### 编辑语言文件

语言文件是 UTF-8 纯文本，扩展名为 `.lang`，结构如下：

```ini
[Language]
Language=English
Region=US
Author=你的名字
Version=1
Direction=LTR

Main.BottomBar.DrawOnce=Draw Once
Main.BottomBar.DrawMulti=Draw Multiple
```

- `[Language]` 段声明语言信息：`Language` 是语言名称、`Region` 是地区，两者共同作为该语言的唯一标识（如「简体中文 / 中国大陆」与「English / US」）。
- `键名=文本`：等号左边是命名空间 ID，**不能修改**；等号右边是界面文本。
- 特殊字符：
  - `\n` 表示换行。例如 `Main.BottomBar.DrawOnce=第一行\n第二行` 会显示为两行。
  - `{0}`、`{1}` 等是占位符，会被替换成数量、名称等内容，**必须保留且顺序不能变**。
  - 以 `;` 或 `#` 开头的行是注释，可以按需增删。
- 缺失的条目会自动用「替代语言」补全；没有设置替代语言时，用简体中文补全。缺失较多时，「语言」卡片会提示缺失条数。

## 从源码构建

需要 .NET 10 SDK。

```powershell
dotnet build "Random Select.csproj" -c Release
```

发布为单文件：

```powershell
dotnet publish "Random Select.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

## 仓库结构

| 路径 | 说明 |
| --- | --- |
| `App.xaml` / `MainWindow.xaml` | 程序入口与主窗口（根目录只留工程文件、许可证与说明） |
| `Pages/` | 主页、历史记录、抽取报告、抽取结果、抽取动画、选项、编辑封面等页面 |
| `Dialogs/` | 各类对话框、弹窗与浮动面板 |
| `Controls/` | 自定义控件与交互辅助（开关、卡片、搜索框、提示气泡等） |
| `Core/` | 抽取引擎、卡池读写、封面处理、主题、日志、多语言等核心逻辑 |
| `Interfaces/` | 页面 / 按钮宿主等接口定义 |
| `Models/` | 高级抽卡规则等数据模型 |
| `Assets/` | 图标、默认封面与程序清单 |
| `Resource/` | 内置语言文件（`zh-CN.lang`、`en-US.lang`）与图标资源 |
| `Assets/更新日志.txt` | 更新日志（编译时内嵌到程序） |
| `LICENSE` | MIT 许可证 |
| `THIRD-PARTY-NOTICES.md` | 第三方组件与开源声明 |

## 历史版本说明

- **3.82.2** 是当前最新版本：重构加密卡池，移除旧版固定密钥加密形式，改用恢复文件；重新优化“创建/修改卡池”页面；新增“记忆窗口大小”；修复简洁布局下返回主页的底衬闪现与默认封面文字样式不一致的问题。
- **3.82.1**：新增启动加载界面，优化视频封面与主页背景模糊的加载速度与流畅度，修复切换含大量历史记录的卡池时卡顿。
- **3.82.0**：常规卡池报告新增图表与显示方式切换；背景音乐支持播放列表；卡池保存改为顶部提示；界面文案与数字格式统一。
- **3.81.2**：无上限抽取上限按条件三档、高级规则卡池支持无上限、结果页内存释放、移除图标检测与 Windows 10 以下兼容，并修复动画提示、实时背景与顶部布局问题。
- **3.81.1**：完善禁用历史提示、历史记录页码输入与页码错误处理。
- **3.81.0**：卡池列表新增搜索、排序、筛选与收藏；开源许可声明改为内置只读文本。
- **3.80.1**：修复抽取报告「歪」标记长文本显示、结果页底部留白、窗口标题空态提示与语言提示弹窗遮挡的问题。
- **3.80.0**：在主界面卡池列表、封面编辑、抽取报告、多语言、选项页与底部工具条等方面集中修复与优化。
- **3.79.0** 新增多语言支持并重构了帮助页。
- **3.9.3 之前的版本源码在早期整理时被误删，无法恢复。** 那些版本已经具备基础的随机抽取功能；由于源码缺失，不再提供对应版本。
- 每个历史版本在 Releases 中以源码压缩包形式提供，不再提供 exe。

## 开源声明

本项目除愚人节彩蛋「按钮躲避鼠标」的物理逻辑参考了 [Plain Craft Launcher 2（PCL2）](https://github.com/Meloong-Git/PCL) 的 `TimerFool()`（按《PCL 存储库合理使用指南》的「轻度使用」条款署名）外，其余功能均为独立实现；程序仅使用 .NET 10 / WPF 框架与 Windows 系统字体。详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

## 许可证

源代码以 [MIT License](LICENSE) 发布，Copyright (c) 2026 冰原雪奈（IceFieldSuenye）。

软件图标、默认封面、界面截图等美术素材版权归原作者所有，不在 MIT 许可范围内。

## 反馈与建议

- 在 [Issues](https://github.com/IceFieldSuenye/Random-Select/issues) 中反馈。