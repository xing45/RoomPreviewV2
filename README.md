# RoomPreviewV2（联机装修）

`gogh Focus with Your Avatar` 的 MelonLoader Mod：房主开房，客人输入配对码加入房主的房间，一起装修，改动实时同步，由房主保存落盘。

- 适用游戏版本：**gogh 4.1.2**（游戏更新后需要重新适配）
- 当前版本：**d329**（`RoomPreviewV2.dll`，705,024 字节，SHA256 前 12 位 `170C28376173`，MVID/握手 `5076aa68`）
- 人数：最多 **4 人**（房主 + 3 位客人），Steam 私人大厅 + P2P

## 安装

1. 先给游戏安装 MelonLoader。
2. 把 `RoomPreviewV2.dll` 放进 `游戏目录\Mods\`。
3. 如果 `Mods\` 里还有旧的 `RoomPreview.dll`，删掉它（否则本 Mod 会自我禁用并打印一行错误）。
4. 从 Steam 启动游戏。**所有要联机的玩家必须使用同一份 `RoomPreviewV2.dll`**（握手会校验构建 SHA，不一致会提示版本不一致）。

## 使用

**房主**

1. 进入自己的房间，点顶部「联机装修」（在「恢复房间」左侧）。
2. 点「开房装修」，等面板显示配对码后点「复制」发给客人。

**客人**

1. 进入自己的房间，点右侧菜单的《联机》。
2. 粘贴配对码，点「加入」。
3. 会自动重新进入房主的房间并打开编辑界面（黑屏/加载几秒属正常）。

![联机入口与加入面板](docs/guide-join.jpg)

（右侧菜单红框处是《联机》入口；输入房主给的配对码后点「加入」。）

**房主（编辑场景）**

进入房间编辑界面后，点顶部「联机装修」（在「恢复房间」左侧）打开面板，点「开房装修」。

![编辑场景的联机装修面板](docs/guide-edit.jpg)

（顶部红框「联机装修」就是入口；未联机时面板长这样，开房后这里会显示配对码和人数。）

点「开房装修」成功后会变成这样：显示「已开房」、人数和配对码，点「复制」发给客人就行。

![房主已开房的面板](docs/guide-host.jpg)

（这时的面板：房主 · 房间人数 2/4 · P2P 已启用；配对码 xxx；下面是「关闭房间」和「复位」。）

**一起装修**

- 进来后看到的是房主的房间：新增 / 拖动 / 旋转 / 缩放 / 删除 / 改色（自定义材质）实时同步。
- 客人界面底部只有「离开」；房主界面底部是游戏原生的「取消」「保存」。
- 客人的改动只在房主内存里，**房主点「保存」才真正存进房主的房间**（客人改过后保存按钮会自动点亮）。
- 房主保存后联机结束，大家各自回到自己的房间。
- 客人点「离开」约几秒后回到自己的房间；房主关闭房间 / 退出 = 房间解散，客人约 8–12 秒自动回到自己房间。
- 满员（已有 3 位客人）时再有人加入会提示「房间已满（最多 4 人：房主 + 3 位客人）」。
- 游戏设置里的「UI 左右互换」开着也能用：菜单在左侧时，《联机》面板与编辑场景的「联机装修」面板会自动改到右侧展开。
- 返回自己房间等流程把游戏推到 gogh logo 画面（`S_TitleScene`）时，底部会提示「点一下鼠标继续」（提示不挡鼠标，点一下画面即可）。

## 画面停在 gogh logo（标题画面）

返回自己房间、房主关房后，游戏可能回到这个画面：

![gogh 标题画面](docs/guide-title.jpg)

这个画面的流程要**点一下鼠标**才会继续（不点的话会一直停在这里，看起来像卡住了）。
模组会在底部显示提示「**点一下鼠标继续**」——点一下鼠标就行，提示本身不挡鼠标。

## 安装位置与存档

- 客人不写自己的房间存档，退出重进仍是自己的房间。
- 本地备份目录：`%USERPROFILE%\AppData\LocalLow\RoomPreviewV2\backup\`（`preinject\` 客人进房前的自己房间备份、`slotinject_*\`、`session_dirty.flag`）。
- 需要排障时才开日志：在 `Mods\` 放一个空文件 `RoomPreviewV2.log`（或设环境变量 `RPV2_LOG=1`），日志输出到 `MelonLoader\Latest.log`，前缀 `[RoomPreviewV2] [PV]`；删掉该文件重启即恢复安静。其它可选环境变量：`GOGH_PREINJECT_OFF`、`RPV2_UNDO_TRACE`、`STEAM_API64_PATH`。

## 已知限制

- 只适配 gogh 4.1.2；RVA / 反射字段按该版本对齐。
- 只同步家具摆放与自定义材质；房间外观（墙纸 / 地板 / 天花板 / 灯光 / BGM 等）不参与同步。
- 房主的原生 Undo 历史只包含本地操作；客人的远程改动需要客人自己撤回或房主删除。
- 无主机迁移：房主退出即房间解散。
- Steam 大厅成员视图偶尔会失真，Mod 以 P2P 收包活性保留 8 秒宽限；若大厅真失效，新客人可能暂时加不进来，已在房间里的不受影响。
- 真实离开检测约 8–12 秒（8 秒宽限）。

## 从源码构建

需要 [.NET SDK](https://dotnet.microsoft.com/)（项目目标框架 `net6.0`，用 .NET 8 SDK 构建通过），以及本机安装的 gogh 4.1.2 + MelonLoader（提供编译引用 DLL）。

```powershell
dotnet build src\RoomPreviewV2.Mod\RoomPreviewV2.csproj -c Release -p:GameDir="<gogh 游戏目录>"
```

- `GameDir` 是游戏安装目录（里面包含 `MelonLoader\` 和 `gogh_Data\`）。取值顺序：命令行 `-p:GameDir=...` → 环境变量 `GOGH_GAME_DIR` → 默认 `C:\Program Files (x86)\Steam\steamapps\common\gogh Focus with Your Avatar`。
- 找不到游戏目录时构建会直接报错并提示设置 `GameDir`。
- 输出：`src\RoomPreviewV2.Mod\bin\Release\net6.0\RoomPreviewV2.dll`。

## 源码结构

```
src/
├─ RoomPreviewV2.Core/                 同步核心（纯 C#，不依赖 Unity）
│   ├─ RoomDocument.cs                一致事实来源：id → PlacementRecord 文档
│   ├─ HostAuthority.cs               主机权威：校验 OP、版本 rev、补丁日志
│   ├─ ClientSession.cs               客机会话：提交 OP、pending、rev 对齐
│   ├─ Protocol.cs / Ops.cs           消息与操作编码
│   ├─ PlacementRecord.cs             家具摆放记录与字段
│   ├─ SnapshotCodec.cs / ChunkCodec.cs  快照与分片编解码
│   └─ RoomPreviewV2.Core.csproj
└─ RoomPreviewV2.Mod/                 MelonLoader Mod
    ├─ RoomPreviewMod.cs              入口与生命周期
    ├─ RoomPreviewMod.NativeUi.cs     原生 UI（联机面板、头像、底部按钮、房主保存点亮）
    ├─ RoomPreviewMod.RoomUi.cs
    ├─ Sync2/FurnitureSync.cs         同步引擎（快照/补丁/本地改动捕获/场景投影）
    ├─ Sync2/FurnitureSync.GameIO.cs
    ├─ SnapP2P.cs                     P2P 可靠层（多 peer、分片、ack/重发、心跳）
    ├─ ManagedSteam.cs / SteamInterop.cs  Steam 大厅与 Steamworks 互操作
    ├─ P20.cs / EnterRoom.cs / EnterOverlay.cs  进房注入、返回自己房间、过渡界面
    ├─ EditForce.cs / ConfigHook.cs / CommandPatch.cs / VarsPatch.cs / GraffitiGate.cs  游戏补丁
    ├─ SaveStore.cs / SaveIntent.cs / SaveFileGuard.cs / SaveBlockPatch.cs  存档定位、保存、客人防写盘
    ├─ SessionDirty.cs / SlotInjector.cs / TempSlot.cs / SelectGuardPatch.cs  会话恢复与临时槽
    ├─ AvatarIcons.cs / LobbyCode.cs / RoomProbe.cs / SessionGate.cs / PatchGate.cs / GuestSession.cs / P3Link.cs
    ├─ Assets/                        内嵌 UI 贴图
    └─ RoomPreviewV2.csproj
```

## 版本记录

| 版本 | 构建 SHA256 前 12 位 | 说明 |
|---|---|---|
| d329 | `170C28376173` | 适配游戏「UI 左右互换」：菜单在左侧时房间《联机》面板改为向右展开（@OrangeSu45 PR #1）；编辑场景「联机装修」面板同样跟着入口按钮换边（`panel_side`）；`S_TitleScene`（gogh logo 画面）显示不挡鼠标的提示「点一下鼠标继续」（`title_click_hint`） |
| d328 | `D2A12F1EF7A3` | 会话内 F9 手动刷新（客人丢弃未确认 Update 并重发 RESYNC；房主广播 SNAP 强制应用）＋自动刷新兜底；SNAP 旧 rev 拒绝/同 rev 跳过修正；限流回归；多人同步稳定性修复（d319–d328） |
| d318 | `36C5DDCA8917` | 静默版成品：默认零日志（`Mods\RoomPreviewV2.log` 或 `RPV2_LOG=1` 开启）；可移植备份目录；4 人联机；房主保存修复 |

## 开发笔记

- [docs/PITFALLS.md](docs/PITFALLS.md)：开发**全史**的**踩坑与死路**记录——从 2026-12-01 的 T-102「联机装修取证」起步、读档预览器 / 槽位注入（T 系列）、进房/退出链与 `结论总表`（C 系列）、旧单文件版 V1（d1–d280）到重写版 V2（d284–d318），含团队各工位的通用踩坑、游戏 4.1.2 侧硬事实、被证伪的旧结论、52+ 条走不通的方案、分类问题清单与版本编年。想改这个 Mod 或从旧版迁移，先看这份。
