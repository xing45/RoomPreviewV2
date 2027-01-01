# RoomPreviewV2（联机装修）

> 和好友一起装修同一个房间：房主开房，客人输配对码加入，改动实时同步。

[![Latest Release](https://img.shields.io/github/v/release/xing45/RoomPreviewV2?display_name=tag&style=flat-square)](https://github.com/xing45/RoomPreviewV2/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/xing45/RoomPreviewV2/total?style=flat-square)](https://github.com/xing45/RoomPreviewV2/releases)

**[下载 RoomPreviewV2.dll](https://github.com/xing45/RoomPreviewV2/releases/latest/download/RoomPreviewV2.dll)　·　[查看下载页](https://github.com/xing45/RoomPreviewV2/releases/latest)**

![联机装修面板](docs/guide-edit.jpg)

上图就是这个模组：房主在自己的房间开房，客人用配对码进来一起装修。

## 这是什么？

RoomPreviewV2（联机装修）是一个 gogh 的联机模组：房主开自己的房间，客人用配对码加入，大家看到的是房主的房间；新增 / 拖动 / 旋转 / 缩放 / 删除 / 改色都实时同步，最后由房主保存。

最多 4 人：房主 + 3 位客人。

安装很简单：装好 MelonLoader，把 `RoomPreviewV2.dll` 放进 `Mods`，再开游戏。

> **所有要联机的玩家必须用同一份 `RoomPreviewV2.dll`**，否则会提示版本不一致。
>
> 目前是测试版。游戏官方改版后可能暂时不兼容。遇到异常，关掉游戏，把 `Mods\RoomPreviewV2.dll` 删掉就会恢复原样。

## 怎么用

### 房主

1. 进自己的房间，打开装修（编辑）界面。
2. 点顶部「联机装修」（在「恢复房间」左边），再点「开房装修」。
3. 面板出现配对码后点「复制」，发给客人。

![编辑场景的联机装修面板](docs/guide-edit.jpg)

![房主已开房的面板](docs/guide-host.jpg)

（开房后显示「已开房」、人数和配对码；点「关闭房间」就解散。上图是 2/4，最多 4 人：房主 + 3 位客人。）

### 客人

1. 进自己的房间，点右侧菜单的《联机》。
2. 粘贴房主给的配对码，点「加入」。
3. 会自动进入房主的房间并打开编辑界面（黑屏 / 加载几秒属正常）。

![联机入口与加入面板](docs/guide-join.jpg)

### 一起装修

- 新增 / 拖动 / 旋转 / 缩放 / 删除 / 改色（自定义材质）实时同步。
- 客人的改动先存在房主那边，**房主点「保存」才会存进房间**（客人改过后保存按钮会自动点亮）。
- 房主保存后联机结束，大家各自回到自己的房间。
- 客人界面底部只有「离开」；房主界面底部是游戏原生的「取消」「保存」。
- 满员（已有 3 位客人）时再有人加入会提示「房间已满（最多 4 人：房主 + 3 位客人）」。
- 不同步 / 卡住时，会话里按 **F9** 手动刷新接收的数据（房主、客人都可以）。
- 游戏设置开着「UI 左右互换」也能用：菜单在左边时，《联机》面板和编辑场景的「联机装修」面板会自动改到右边展开。

## 画面停在 gogh logo（标题画面）

返回自己房间、房主关房后，游戏可能回到这个画面：

![gogh 标题画面](docs/guide-title.jpg)

这个画面要**点一下鼠标**才会继续（不点的话会一直停在这里，看起来像卡住了）。
模组会在底部显示提示「**点一下鼠标继续**」——点一下鼠标就行，提示本身不挡鼠标。

## 安装方式

### 第 1 步：安装 MelonLoader

1. 打开 [MelonLoader Installer 官方下载页](https://github.com/LavaGang/MelonLoader.Installer/releases)。
2. 下载安装器并打开，选 gogh 的 `gogh.exe`。
3. 版本选 **MelonLoader 0.7.3**，点 **Install**。

### 第 2 步：启动一次游戏

从 Steam 开启 gogh，看到游戏主画面后关掉游戏。这一步会生成 `Mods` 文件夹。

### 第 3 步：放入 DLL

1. 到 [Releases](https://github.com/xing45/RoomPreviewV2/releases/latest) 下载 `RoomPreviewV2.dll`。
2. 放进 gogh 文件夹的 `Mods`。
3. 如果 `Mods\` 里还有旧的 `RoomPreview.dll`，删掉它（否则本模组不启用）。
4. 再开游戏，完成。

```text
gogh 文件夹\Mods\RoomPreviewV2.dll
```

游戏文件夹位置：**Steam 收藏库 → 右键 gogh → 管理 → 浏览本机文件**。

> 要联机的所有人（房主 + 客人）都要装**同一份** `RoomPreviewV2.dll`。

## 下载

- [下载最新 RoomPreviewV2.dll](https://github.com/xing45/RoomPreviewV2/releases/latest/download/RoomPreviewV2.dll)
- [查看下载页](https://github.com/xing45/RoomPreviewV2/releases/latest)
- [MelonLoader Installer 官方下载](https://github.com/LavaGang/MelonLoader.Installer/releases)

## 确认成功

- 房主：进房间编辑界面，顶部有「联机装修」按钮，点开能点「开房装修」并显示配对码。
- 客人：房间右侧菜单多出《联机》，能输入配对码并点「加入」。

## 已知问题

- 只同步家具摆放与自定义材质；房间外观（墙纸 / 地板 / 天花板 / 灯光 / BGM 等）不参与同步。
- 房主的 Undo 历史只包含自己的本地操作；客人的改动要客人自己撤回，或由房主删除。
- 房主退出即房间解散（没有主机迁移）。
- 客人不写自己的房间存档，退出重进仍是自己的房间。
- 客人「离开」/ 房主关房后，客人约 8~12 秒回到自己的房间。
- 网络抖动时同步可能卡住，按 **F9** 手动刷新。
- 目前是测试版，游戏官方更新后可能暂时不兼容。

## 常见问题

### 提示「版本不一致」

要联机的人必须用同一个 Release 里的 `RoomPreviewV2.dll`，双方都换掉再重启游戏。

### 点了「加入」一直黑屏

黑屏 / 加载几秒属正常；超过 10 秒还不动，按 **F9** 手动刷新，或让房主关房重开。

### 可以和其他模组一起用吗？

可以。

## 移除

关掉游戏，删掉这个文件即可：

```text
Mods\RoomPreviewV2.dll
```

本地备份在 `%USERPROFILE%\AppData\LocalLow\RoomPreviewV2\backup\`（可一起删）。

## 作者

**XingMang**（星茫）

---

<details>
<summary>给开发者</summary>

- 构建方法 / 源码结构 / 版本记录 / 存档位置 / 日志开关：[docs/DEVNOTES.md](docs/DEVNOTES.md)
- 开发踩坑全史：[docs/PITFALLS.md](docs/PITFALLS.md)

</details>
