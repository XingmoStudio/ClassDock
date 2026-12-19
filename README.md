![Placeholder](Assets/ReadmePoster.png)

# ClassDock 课畔

ClassDock 是一个面向教学场景的桌面侧边栏工具集，致力于将常用教学工具整合到同一入口。它强调易用性、便捷性与自由，希望帮助教师在不打断课堂节奏的前提下，更轻松地使用教学中的常用功能，从而优化教学体验环境。

## 最新正式版的内容

### 0.1 PaintingTheWorld 绘世

#### 批注

- [x] 书写（可切换粗细、颜色、笔型）
- [x] 擦除(面积擦除),笔速橡皮
- [x] 几何图形(支持类型如下表所示)
  | 原型     | 变种      |
  | :----- | :------ |
  | 矩形     | 圆角矩形    |
  | 三角形    | 直角三角形   |
  | 直线     | 虚直线     |
  | 带箭头的直线 | 带箭头的虚直线 |
  | 圆形     | 椭圆形     |
- [x] 工具
  - 直尺
  - 圆规
  - 30,60,90度的三角板
  - 45,45,90度的三角板
  - 量角器
  - 保存至本地
- [x] 抬笔时笔锋修正
- [x] 记忆退出前的颜色
- [x] 多指绘画 (0.1.1)

#### 设置,界面与底层

- [x] 设置 by WinUI 3 界面
- [x] 主题模式(默认:跟随系统)
  - 跟随系统
  - 深色
  - 浅色
- [x] 强调色设置
  - 从系统中获取
  - 自定义
- [x] 动画级别设置
  - 标准
  - 无
- [x] 自由调整侧边栏高度
- [x] 书写灵敏度调节
  - 低频
  - 默认
  - 高频
- [x] 配置备份
- [x] 发生错误时处理方式设置
  - 静默退出
  - 退出并显示错误信息
  - 静默重启
  - 不处理
- [x] 日志查看器
- [x] 事件抛出器(全局方法,私用方法暂时没有什么办法调用)

## 技术架构

ClassDock 基于 **WinUI 3 (Windows App SDK)** 构建：

- 使用 **C# + WinUI 3 XAML**，Fluent 2 浅色设计语言；
- 非打包模式（Unpackaged）+ WinAppSDK 自包含，Windows App SDK 无需额外安装；
- 通过原生 Win32 / DWM 互操作实现无边框透明覆盖、全局置顶、窗口最小尺寸解除等功能；
- 后续批注将基于"整个屏幕作为可穿透画布"的设计思想实现。

## AI 创作声明

本项目的代码与界面主要由 **AI（Trae Agent）** 生成与迭代，由项目作者提出需求、审核并整合。

## 运行环境要求

### Windows

- **操作系统**：Windows 10 版本 1809（10.0.17763）及以上，或 Windows 11
- **运行时**：`full` 变体需要 .NET 10 Desktop Runtime（x64）；`self-contained` 变体无需安装
- **推荐环境**：双核 CPU、8GB 内存、500MB 以上可用磁盘空间

## 构建与运行

### 构建前准备

- **.NET SDK**：10.0（`dotnet --version` 可验证）
- **工作负载**：无需单独安装，WinUI 3 与 Windows App SDK 通过 NuGet 包还原
- **平台**：仅支持 Windows x64（项目已固定 `win-x64`）

### 本地构建

> \[!NOTE]
> 平台已在项目中固定为 `win-x64`，本地构建无需额外指定 `-p:Platform`。常规编译产物统一输出到 `bin\AnyCPU\{Configuration}`，不会额外生成 `bin\Debug` / `bin\Release` 根目录。

日常开发只需要快速编译时，在 `ClassDock.csproj` 所在目录执行：

```powershell
dotnet build -c Debug
# 或
dotnet build -c Release
```

普通 `dotnet build` **只编译主程序，不生成完整发布包**。需要同时组装启动器、主程序和 `full` / `self-contained` 两个变体时，执行：

```powershell
dotnet build -c Release -p:AssembleVariants=true
```

`dotnet publish -c Release` 也会自动触发变体组装。发布产物为两个互不覆盖的目录：

> \[!IMPORTANT]
> 变体名和 `SelfContained` 参数集中在 `Packaging\Variants.props`，以后要交换命名只改这一处。
> 调试功能默认值按构建配置区分：Debug 构建默认开启「测试与调试」，Release 构建默认关闭；已存在的 `Config.json` 仍会尊重用户设置。

| 变体               | 发布目录                                                     | 主程序         | 目标机要求                                |
| ---------------- | -------------------------------------------------------- | ----------- | ------------------------------------ |
| `full`           | `bin\AnyCPU\Release\dist\ClassDock-{版本}-full\`           | 框架依赖        | 需安装 **.NET 10 Desktop Runtime（x64）** |
| `self-contained` | `bin\AnyCPU\Release\dist\ClassDock-{版本}-self-contained\` | 自带 .NET 运行时 | 无需安装运行时                              |

两个变体的目录布局一致：

```
ClassDock-{版本}-{变体}\
├─ ClassDock.exe          ← 启动器（自带运行时，不依赖目标机 .NET）
├─ App-{版本号}\           ← 主程序、运行库、.pri/.xbf/Assets
└─ data\                  ← 首次运行生成：Config.json / logs / Backup
```

启动器当前采用 self-contained + trimming + 单文件发布（`PublishAot=false`）。本机具备完整的 VS C++ 生成工具与 Windows SDK 后，可将 `Launcher\ClassDock.Launcher.csproj` 中的 `PublishAot` 改为 `true`，切换为 NativeAOT。

### GitHub Actions 自动构建

自动构建使用 `.github/workflows/nightly.yml`，在以下情况触发：

- 推送到 `main` 分支；
- 在 Actions 页面手动运行 `ClassDock Nightly` 工作流。

工作流统一发布 **Nightly**，不再根据提交信息区分 DP、Pre-Release 等上传通道，主要步骤如下：

1. 在 `windows-latest` 环境安装 .NET 10 SDK。
2. 从 `Directory.Build.props` 读取版本号，从 `Packaging\Variants.props` 读取变体名称与参数。
3. 执行 `dotnet build ClassDock.csproj -c Release -p:Platform=x64`。CI 环境会自动启用 `AssembleVariants`，发布目录为 `bin\x64\Release\dist`。
4. 校验启动器、`App-{版本}` 主程序目录和压缩包内容，排除 `data`、日志及构建临时文件。
5. 上传名为 `ClassDock-{版本}-win-x64` 的 workflow artifact，保留 14 天；上传前清理旧 artifact，避免累积。
6. 发布 `Nightly` Release：删除上一次同名 Release、tag 和附件后重新创建，始终标记为预发布且不设为最新版。

两个变体分别打包为 `ClassDock-{版本}-{变体}-{构建时间戳}.zip`。Release 说明包含构建时间、版本号、提交信息、变体差异及测试版本提示。

### 运行

```powershell
# 通过启动器运行（推荐，会自动选择最新的 App-{版本号}）
.\bin\AnyCPU\Release\dist\ClassDock-{版本}-self-contained\ClassDock.exe
```

### 常见问题

- **构建报 MSB3027（文件被占用）**：ClassDock 正在运行，先结束进程再构建：
  ```powershell
  Stop-Process -Name ClassDock,ClassDock.Desktop
  ```
- **启动后看不到白条**：确认没有其他置顶窗口遮挡屏幕右缘，并检查分辨率缩放（白条按 DPI 自适应，支持 Per-Monitor V2）。

## 版本之旅

### 起行前的准备 **Exploration 开拓**

- [x] 0.1 PaintingTheWorld 绘世
- [ ] 0.2 RecollectionGarden 流光忆庭

### 第一站 **Amphoreus 翁法罗斯**

- [ ] v1.0 **HelloWorld! 你好,世界!**

## 许可证

ClassDock 基于 GPL-3.0 开源，详见 [LICENSE](./LICENSE)。
