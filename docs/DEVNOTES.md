# RoomPreviewV2（联机装修）开发笔记

> 玩家向的说明见仓库根目录的 `README.md`；踩坑全史见 [PITFALLS.md](PITFALLS.md)。

## 安装位置与存档

- 客人不写自己的房间存档，退出重进仍是自己的房间。
- 本地备份目录：`%USERPROFILE%\AppData\LocalLow\RoomPreviewV2\backup\`（`preinject\` 客人进房前的自己房间备份、`slotinject_*\`、`session_dirty.flag`）。
- 需要排障时才开日志：在 `Mods\` 放一个空文件 `RoomPreviewV2.log`（或设环境变量 `RPV2_LOG=1`），日志输出到 `MelonLoader\Latest.log`，前缀 `[RoomPreviewV2] [PV]`；删掉该文件重启即恢复安静。其它可选环境变量：`GOGH_PREINJECT_OFF`、`RPV2_UNDO_TRACE`、`STEAM_API64_PATH`。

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

- [docs/PITFALLS.md](PITFALLS.md)：开发**全史**的**踩坑与死路**记录——从 2026-12-01 的 T-102「联机装修取证」起步、读档预览器 / 槽位注入（T 系列）、进房/退出链与 `结论总表`（C 系列）、旧单文件版 V1（d1–d280）到重写版 V2（d284–d318），含团队各工位的通用踩坑、游戏 4.1.2 侧硬事实、被证伪的旧结论、52+ 条走不通的方案、分类问题清单与版本编年。想改这个 Mod 或从旧版迁移，先看这份。
