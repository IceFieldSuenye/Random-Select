# 第三方组件与开源声明

本项目「随机抽取器 / Random Select」由冰原雪奈（IceFieldSuenye）开发，源代码以 **MIT License** 发布，完整文本见仓库根目录的 [LICENSE](LICENSE)。

## 一、第三方开源代码

随机抽取、加权概率、保底计数等功能均为独立实现。除下条所述的愚人节彩蛋外，本软件没有使用第三方源代码、二进制库或代码片段，也未引用任何 NuGet 包，仅使用 .NET 10 与 WPF 框架提供的公开 API。

### 1.1 愚人节彩蛋：Plain Craft Launcher 2（PCL2）

- **使用内容**：`Core/LolPhysics.cs`、`Core/LolController.cs` 中的「按钮躲避鼠标」愚人节彩蛋物理逻辑（难度随累计距离衰减、静止约 5 秒后回归原位、越界从另一侧绕回、按钮联动缩放），逐行移植并改编自 PCL2 的愚人节彩蛋 `TimerFool()`（原文件 `Plain Craft Launcher 2/Modules/ModMain.vb`），参考版本 PCL 2.99.0.0。
- **来源项目**：Plain Craft Launcher 2（PCL2），作者：龙腾猫跃（Meloong）。
- **项目地址**：https://github.com/Meloong-Git/PCL
- **许可依据**：PCL2 采用《PCL 分发有限许可》，并附《PCL 存储库合理使用指南》（https://shimo.im/docs/rGrd8pY8xWkt6ryW ）。本软件属于该指南中的「轻度使用」：仅参考极小部分内容，且本软件是抽取工具，与 PCL 的实质功能不存在重叠；此处按指南要求给出明确署名。本软件与 PCL 官方无任何关联，也不使用任何可能造成混淆的 PCL 相关名称。
- **分发范围**：本软件不包含 PCL2 的原始源码文件或二进制文件，仅在上述两处移植了彩蛋逻辑，并已按本软件的界面与交互重新实现。

## 二、运行环境

| 组件 | 用途 | 许可 | 是否随本项目分发 |
| --- | --- | --- | --- |
| .NET 10 / WPF（Microsoft） | 运行时与界面框架 | MIT | 否，由用户系统提供 |
| Segoe Fluent Icons / Segoe MDL2 Assets | 界面图标字形 | Windows 系统组件 | 否，随 Windows 提供 |

## 三、美术素材

`Assets/app.ico`、`Assets/ico.png`、`Assets/default_cover.jpg` 以及仓库中的界面截图，版权归原作者所有，**不在 MIT 许可范围内**；未经许可请勿单独提取、再分发或用于其他项目。

## 四、遗漏与更正

开源合规是一项持续工作。若您认为仓库中的某部分内容使用了您的代码或素材而未标注，请通过「选项 → 关于」中的反馈邮箱联系作者，我们会在核实后补充署名、替换或移除相关内容。

## 五、免责声明

本软件按「现状」提供，不附带任何明示或暗示的担保，包括但不限于适销性、特定用途适用性与非侵权担保。使用本软件所产生的任何后果由使用者自行承担。
