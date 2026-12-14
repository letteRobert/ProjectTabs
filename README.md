# 文件夹管理器 · ProjectTabs

面向工程资料管理的 Windows 文件夹管理器。左侧按项目组织分散在各磁盘的目录，右侧用标签页浏览、搜索和操作文件。

当前版本为 **4.0.5 预览版**。解压后双击 `项目中心预览.exe` 即可试用。预览版免安装，首次启动使用 Windows 原有的文件夹打开方式。

## 从一个项目开始

1. 点击左上角 **＋**，选一个文件夹并填写项目名称。选择框支持粘贴完整路径。
2. 在右侧选中一个文件夹，点击「删除」旁的 **添加到项目**。也可以把文件夹拖到当前项目名称上。
3. 在左侧 **打开项目** 中单击关联文件夹，即可在右侧打开。通过 **历史项目** 切换到其他项目。
4. 点左侧 **排序**，用「上移」和「下移」调整当前清单，再点「保存顺序」。

文件夹关联记录的是原路径。右键选择「从项目移除」只解除关联，删除项目也只移除项目记录。右侧文件工具栏的「删除」用于操作磁盘上的选中项。

## 功能

- **项目和文件分栏**。左侧显示当前项目、关联文件夹、历史项目和此电脑。右侧提供 Windows 原生文件列表、标签、地址栏和书签。
- **项目浏览状态**。切换项目或关闭窗口时保存标签路径及当前选中位置。「更新快照」可手动保存。标签浏览状态和关联目录分别保存。
- **本地文件搜索**。地址栏旁可搜索当前目录。按 `Ctrl+Shift+F` 可跨目录搜索，支持分类、文件名通配符和本地索引。
- **文件操作**。支持新建文件夹、剪切、复制、粘贴、重命名和删除。Windows 系统菜单可对文件执行相应操作。

## 从源码构建

在 Windows 10 或 11 上使用系统自带的 .NET Framework C# 编译器。进入项目根目录执行：

```powershell
$env:PROJECTTABS_CI = '1'
.\build.cmd preview
```

生成文件为 `dist\preview\ProjectTabs.exe`。可以直接双击运行，也可以复制为 `项目中心预览.exe`。

执行冒烟测试：

```powershell
$fixture = Join-Path (Get-Location) ('dist\check-' + [guid]::NewGuid())
powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File .\scripts\verify.ps1 -Fixture $fixture -Preview
```

测试在独立目录写入模拟数据。覆盖项目切换、文件夹关联与顺序、原生浏览、快照恢复、搜索和文件操作。全局快捷键测试需要 Windows 允许注册热键。

## 目录结构

| 路径 | 内容 |
| --- | --- |
| `src/` | C#、WPF 界面、项目数据和 Windows Shell 集成 |
| `scripts/` | 冒烟测试 |
| `installer/` | 安装器源码 |
| `build.cmd` | 构建应用和免安装预览 |
| `build-installer.cmd` | 构建安装器 |
| `dist/` | 本地构建产物 |

## 数据与升级

预览版通常把项目、会话和设置保存在 `%LOCALAPPDATA%\ProjectTabs-Preview`。若该目录不可写，会改用 EXE 同目录下的 `ProjectTabs-Preview`。备份时请在关闭应用后复制 `workspaces.xml` 和 `session.xml`。首次迁移旧格式项目记录时会保留 `workspaces.xml.v1.bak`。
