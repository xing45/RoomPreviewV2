# 踩坑与死路大全（RoomPreview 联机装修 Mod 开发记录）

> 适用游戏：`gogh Focus with Your Avatar` 4.1.2；整理时对应版本：RoomPreviewV2 **d318**。
> 本文根据 d261 → d318 的开发日志、问题单、实机日志与反汇编结论整理，目的是把**走过的弯路、证伪过的结论、试过但走不通的方案**全部留下来，后来者别再重走。
> 每条尽量写成「现象 → 根因 → 处理 / 教训」，括号里的 `dNNN` 是对应的开发迭代序号（不是发布号）。日志关键字都来自源码，排障时可 grep。

---

## 0. 先看这十条

1. **别猜，拿数据说话。** 静态"看着对"不算数：dump.cs / GameAssembly.dll 反汇编 / 真机日志，至少要有两样对得上。历史上多次出现"静态推理通过、真机翻车"。
2. **场景只做投影，永远不要用全场景扫描当删除依据。** 旧版 `ghost_sweep` 按"读不到 id"删物体，把玩家真家具删过；V2 的文档里删除只来自显式 Delete 补丁。
3. **不要重新实现游戏已有的机制。** 自己写 Ctrl+Z 撤回 → 和游戏原生撤回同时跑 → 幽灵家具 / 点不了；正确做法是让游戏原生撤回干活，mod 只监听数据变化再同步。
4. **不要往游戏热路径挂钩子。** 诊断用的 `undo_trace` 钩子打在 `RestoreAsync` / `LoadPrefabAsync` 等加载热路径上，直接把客人进房搞坏（只出 5~10 个 handler，卡死在「正在进入…」）。诊断钩子默认必须关闭。
5. **IL2CPP interop 的"C# 看着理所当然"很多不成立**：`as RectTransform` 可能返回 null；`GetType().Name` 和真实类型名不一致；`Nullable<T>` 包装类不能直接强转；`Invoke` 调用 `UniTask` 方法丢弃返回值等于吞异常。
6. **数据结构只留一个事实来源。** V1 双通道（P4 move + RT2S set + digest）状态分裂；V2 用 `RoomDocument` + 主机唯一写者 + 单调 rev + PATCH 广播。
7. **状态机要有门。** 未开房/未加入不扫描不传输（全局看门狗）；`_armed`、`_snapReceived`、`_flow`、epoch 都要有进入/离开的成对清理，否则残留状态会自激（退出后还开房、自己加入自己、反复推编辑）。
8. **网络包不要放大、不要抢跑。** 每次 HELLO 都重发头像 + 全量快照 → 把可靠通道打爆冻结两分钟；收齐快照前就确认 → 白重发。凡是"收到就重发/收到就 arm"的地方都要有去重和节流。
9. **可移植性**：不要写死盘符、个人用户名、固定账号目录、固定槽号；备份放 `%LocalLow%`；找不到就回退。**客人永远不写自己的房间存档**。
10. **发布与分享**：两端必须同一份 DLL（握手校验构建 SHA）；旧 `RoomPreview.dll` 必须删掉；日志默认关闭、可一键开启；公开仓库不要带个人路径和本地开发日志原文。

---

## 1. 架构层面：为什么从 V1 重写成 V2

### 1.1 V1（单文件、多通道）的死路

- V1 同步同时存在多条逻辑：`P4`（move/rotate/update 的文本段协议，12 段 / 15 段两种格式）、`RT2S`（set 状态）、摘要/digest、自定义材质 `RT2C`，再叠加 `FurnitureSync.cs` 自己的撤回栈。
- 结果：**同一件家具多套状态互相覆盖**；撤回同时改本地和历史；每修一个症状就多一个补丁，代码膨胀到 10,836 行。
- d284 真机事故（客机日志 9801 行）后决定**重写**：旧工程冻结，新建工程，唯一事实来源 `RoomDocument`（`id → PlacementRecord`），主机唯一写者，版本化补丁，场景只做投影。
- 重写范围：只换同步引擎（`Sync2/FurnitureSync.cs` + `Sync2/FurnitureSync.GameIO.cs`），进房/注入/UI 层沿用旧代码逐步清理（d285x、d299、d306 才把旧面板/旧链路/死代码删干净）。

### 1.2 V2 的架构决定（已证明有效，别改回去）

| 决定 | 原因 |
|---|---|
| `RoomDocument` 唯一事实来源 | 场景、URD、文档三者只以文档为准；其它都是投影 |
| 客机 `OP(clientId, seq)` → 主机校验 → 全局 `rev++` → `PATCH` 广播 | 单一通道；按 `(clientId,seq)` 幂等去重；无第二条写通道 |
| 客机不乐观改文档 | 本地操作先进 pending，收到主机 PATCH 才落文档；不连续 rev 触发 `RESYNC`（补丁或快照） |
| 每 4s 轻量 `REV` 校验；主机 epoch 变化自动拉快照 | 应对重进编辑/重建文档 |
| 场景只做投影（`SceneBinder` 按 id 操作） | 不再全场景扫描；删除只走官方 deleter + 精确 id 捕获的 GO |
| 坐标口径 = 直接存 URD 的 `PlacedPosition`（父/zone 局部）+ `PlacedRotation` + `VerticalOffset/Scale/RotationSpeed` + parent/zone | 不做 transform→data 回写，两端执行同一套原生更新函数 |
| 本地改动捕获：命令钩子 + URD 轮询 + 自定义材质轮询 | 只读数据，不靠场景扫描；带 `in_sync` 保护，未应用成功的材质不会被当成"本地清除"回写 |
| 并发冲突 = 整条 LWW（按主机到达顺序） | 不做字段级合并；不产生幽灵/重复 |
| 两端都必须进入编辑场景才交换/应用 PATCH | 与进房流程一致（d285b） |

### 1.3 V1 的其它死路（别再捡回来）

- **12 段格式补 `UpdateRotation`**：guard 在 12 段解析之前就因 `segs==12` 提前 return，`R1 修了`是假象，代码在死分支里（d245/d246 误判，d261 才放行）。
- **`UpdateParentPlacementId + UpdatePosition` 当真重挂**：`UpdatePosition` 只 `set_localPosition`（含 VerticalOffset），
  真正挂父级必须 `SetParentAsync`（`d__95.MoveNext` 里 `SetParentApplyingScale` + `UpdateRotation` + `UpdatePosition`）。
- **`RetryOp` 把失败的包 `SendRt(raw)` 发回给原发送端**：两端 `_msgId` 都从 1 递增，`_seenMid`/`_lastSeq` 混进对方 mid/seq，真包被当重复丢；改为本地延迟重放 + 发送端自己重试。
- **`Ack()` 顺手清本端同号 pending**：mid 空间没分域 → 撞号清掉在途 op；Ack 只回包，不碰本端 pending。
- **move 节流放在 `SendOne` 里且先更新 cache 再丢**：同帧多件变化第 2 件永久丢；节流只能放在 MoveWatch 按 id+dirty 排队。
- **读 `transform.localPosition` 当 `PlacedPosition`**：VOffset≠0 的件（真实存档 101/13296 件）每次同步漂移一个 VOffset，形成回显环；一律读写 data 坐标。
- **`float.TryParse` 用当前 culture**：非 zh-CN 系统坐标 ×10 / 归 0；协议解析统一 `InvariantCulture`。
- **`if (rot != 0) UpdateRotation`**：转回 0° 时视觉不回退，watcher 再把旧角度发回去 → 旋转回不到 0。
- **自测掩盖真问题**：自测 op（`TEST0001`）在 `NeedPeerToken` 时被当成 peerToken 放行，真会话 HELLO 后被 `TokOk` 拒；测试路径不能绕过真实校验。

---

## 2. 已证伪 / 被推翻的结论（别再引用）

| 曾经的结论 | 真相 |
|---|---|
| d245/d246 "12 段补 UpdateRotation 修了 R1" | guard 在 12 段前 return，改的是死代码；d261 放行 12 段后才真正生效 |
| d245 "15 段 move 先写 data rot 对" | 15 段只写 `PlacedPosition`，从不写 `PlacedRotation` |
| d254 "UpdateParentPlacementId + UpdatePosition = 真重挂" | 必须 `SetParentAsync`；UpdatePosition 只改 localPosition |
| d284 初版 "把子件挂到父 handler 根节点即可" | 根节点相对坐标会把子件甩到地面（"强制地面"）；必须用父 handler 的 `GetRoomItemParentTransform(zone)` 锚点 |
| "根件也用 `handler.GetRoomItemParentTransform`" | 那是该家具的子件挂点；根件要用 `RoomObjectInfo.GetRoomItemParentTransform(zone)` |
| "收到 HELLO 就重发头像 + 快照没问题" | 单条 reliable channel 被 295 帧 / 176KB 打爆，两端通道冻结 ≈2 分钟 |
| "mod 自己实现 Ctrl+Z 撤回可以更快" | 与游戏原生撤回同时触发，UndoTask 与反向 op 交错，产生原点幽灵 + 重复 handler，点选坏掉 |
| "撤回后等 10s 游戏自己会恢复 handler" | 游戏 restorer 会卡死无 handler；mod 需要在 2.5s 窗口后自己补建视觉（d297）；且不能假写 `_rendered` |
| "跳过原 `UndoAsync` 让它别动就行" | 它是返回 `UniTask` 的方法，Harmony 前缀返回 false 会让 il2cpp 调用方拿到零值 → NRE 闪退（d309） |
| "用 rIdx 相等就能判断撤回完成" | 撤回后新放一件把 rIdx 顶回同值 → 真撤回被误吞；要签名 + 效果计数器（d307/d308） |
| "save 按钮是看有没有改动" | 4.1.2 的保存 interactable = `CanRoomEditUndo` = `RoomEditCommandHistory.CanUndo()` = `_currentUndoIndex.HasValue`；远程 op 不进游戏命令历史（d313） |
| "运行时 `InputField` 收不到键，那就只喂键" | 喂键解决后，原生通道也开始能收键 → Ctrl+V 被贴两遍双份（d295）；必须 wait-and-see，原生能用就停喂 |
| "`GetType().Name` 在我这边是 Button，就能按白名单过滤" | IL2CPP interop 包装体类型名不匹配，白名单把 Button/TMP 全删了（d285d） |
| "客人改动保存按钮只要 host 在编辑里就行" | host 在编辑里点面板「关闭房间」触发 `link_end` 会清掉远程脏标记，导致仅客人改过时保存按钮又变灰（d317 修正：`link_end` 不清） |
| "写死 D:\gogh_backup 没事，我机器有" | 没 D 盘的玩家 `PreinjectBackup` 建目录抛异常 → 返回 false → 客人无法进房（发布阻断级，d317） |
| "旧 d280 仓库 README 里那些描述就是当前代码" | 旧仓库已被 V2 替换；旧 d280 的描述/路径都已过期 |

---

## 3. 游戏侧硬事实（4.1.2；来自 dump.cs + GameAssembly.dll 反汇编 + 日志，省得你重查）

- **`UserRoomItemPlacementData`** 原生布局：`id@0x10`、`parent@0x18`、`zone@0x20`、`PlacedPosition@0x28`（`Nullable<Vector3>`：hasValue 0x28 / x 0x2C / y 0x30 / z 0x34）、`PlacedRotation@0x38`（float，度）、`RoomItemId@0x40`、`VerticalOffset@0x48`（hasValue@0x48,float@0x4C）、`RotationSpeed@0x50`、`Scale@0x58`。
  - interop 的 `Nullable<Vector3>` 是包装对象，直接强转/构造不可靠 → **一律按原生偏移读写**（`ReadDataPos` / `SetNullableVector3`）。
- **`RoomItemObjectHandler`**：`_userRoomItemPlacementData@0xC8`、`_parentPlaceZoneObjectInfo@0xD8`、`UserCustomRoomItemData@0xA0`、`_isDragging@0x99`。
  - `UpdatePosition()` 只 `set_localPosition = PlacedPosition + (0, VerticalOffset, 0)`（并**不挂父级**）。
  - `UpdateRotation(float)` 只改 `transform.localRotation`，不写 data；非拖拽分支 = `LookRotation(up, up) * (Euler(90,0,0) * Euler(0, PlacedRotation, 0))`；`Invoke` 会静默吞异常。
  - 真正挂父级 = `SetParentAsync(Transform, CancellationToken)`（UniTask，await 后 `SetParentApplyingScale` + UpdateRotation + UpdatePosition）。
- **`RoomItemObjectRestorer.RestoreAsync`** 会把传入的 placement `List.Add` 进实时 `URD+0x18` 列表；而 mod 的 `EnsureRecordInGame` 又同步 `ListAdd` → **同一 id 在 URD 出现两条**。游戏 `ApplyToUserRoomItem` / `PlacedRoomItemDeleter.Delete` 只改**第一条** → 必须 `DedupeUrdList`（保留第一条 first-wins）。
- **`PlacedRoomItemDeleter.Delete`** 先按 id 在 URD 找 data，找到才从 list/custom/计数移除；**无子件级联**（级联由 `CreateDeleteCommand` 收集子孙）。`DeleteAll` 逐个 Delete。
- **`RoomObjectInfo.GetRoomItemParentTransform(zone)`**（RVA 0x12E0E00）才是房间级/父级 zone 锚点；`Grid` 的 `ParentPlaceZoneObjectInfo.PlaceZoneType` 在 `+0xD8→+0x30`（回退读）。
- **`RoomEditCommandHistory`**：`UndoAsync` / `RedoAsync` 返回 `UniTask`，**只在 await UndoTask 完成后才减 index，不可重入**；快速连按 → 同一 UndoTask 并发重入死锁 → 请求循环停摆（点不了、移不动、放不了）。
  - 移动命令顶部的命令是 display class `<>c__DisplayClass18_0`（`CreateMoveCommand → CreateDraftRoomItemAsync`）；`beforeMove` 指针需要 `Retype(UserRoomItemPlacementData)` 读。
  - `UndoAsync` 不完成/异常 ⇒ `RoomEditSceneSequence` 的请求循环不再消费任何编辑请求。
- **保存按钮 interactable** = `CanRoomEditUndo` 的 `CanUndo()`（`_currentUndoIndex.HasValue`）；远程 op 不经过游戏命令历史。
- **`DOTween.KillAll(false, null)`** = `TweenManager.DespawnAll()`，会 despawn **整个游戏当前所有 tween**（不回调），IL2CPP 下还可能 NRE。别碰。
- **`S_RoomEditScene` 是叠加场景**：`SceneManager.GetActiveScene()` 仍是 `S_RoomScene`；判断"是否在编辑场景"必须检查 `S_RoomEditScene` 是否已加载，不能用 active scene。
- **原生联机头像 prefab**（`P_RoomMultiUserIcon`，40x40）：`BGImage`(Image+Mask)+`IconImage/DummyImage`(RawImage)；本地头像来自 `AvatarSlotThumbnailImage\{slot}_at.png`（slot 来自 `CurrentAvatarCustomsSlotData.bin` 解密）；运行时新建的 `Texture2D/Sprite` 要 `HideFlags.HideAndDontSave`，否则跨场景被回收。
- **房间右侧菜单** `Layout_Room`：VerticalLayoutGroup（spacing=5, padding.top=14, 原高 212）；加一个 56 高的入口要同步把背景拉长（212→273）并设 `Sliced + pixelsPerUnitMultiplier=3.0`（Sprite `Sidebar_BG`，193x512，border 上下 120.75）。
- **原生 UI 过渡依赖**：编辑输入/按钮可交互由 `RoomUIVisibleObserver` / `RoomSceneState` / `IsModalWindowShown` 等 observable 驱动，任何杀死 tween 的行为都可能把门留在"不可交互"态。
- **真实存档统计**：27 个房间 13,296 件，父子 80.79%（最大深度 37），VOffset 非空 101，RotationSpeed 非空 27，Scale 非空 0。
- 进房流程硬要求：客人必须先在自己房间（`S_RoomScene`，非编辑、非主界面）执行加入；编辑场景里 `P20.ArmBytes` 直接拒绝（`p20_arm skip reason=not_home`）。

---

## 4. 堵死的路 / 被否决的方案（别再来一遍）

| # | 试过的路 | 为什么堵死 | 现在 / 正确做法 |
|---|---|---|---|
| 1 | mod 自建 Ctrl+Z 撤回（热键/反向 op） | 与游戏原生撤回同时触发，UndoTask 与反向 op 交错 → 原点幽灵、重复 handler、点选坏掉 | 停用 mod 撤回；用游戏原生撤回，watcher 捕获 URD 变化同步（d284f） |
| 2 | 全场景扫描 handler，按"读不到 id / 数量不符"删物体（ghost sweep） | 误删真家具、把正在恢复/未进字典的合法件删掉 | 文档 + 显式补丁；删除只走官方 deleter + 精确 id 捕获 GO（d283/d284 教训） |
| 3 | 客人底部克隆一个原生按钮做「离开」 | 克隆按钮的 RectTransform 被模板根节点的 anchor/pivot 覆盖、根/子激活分离 → 永远不显示（d311） | 原地复用原生取消按钮：隐藏保存、保留取消、每 0.15s 重绑 onClick 剥掉原生丢弃监听，文案「离开」（d312） |
| 4 | 收尾时 `DOTween.KillAll(false, null)` 清 tween | 杀全游戏 tween → 编辑界面保存/取消/选中全没反应（d289） | 绝不再调；只清自己的对象（d311 连保存点击路径里的 `KillUiTweens` 也去掉） |
| 5 | `undo_trace` 用 Harmony 钩 `RestoreAsync/InitRoomItemObjectAsync/Instantiate/LoadPrefabAsync` 并默认开启 | 打在房间预览加载热路径上 → 客人进房只出 5→10 个 handler、placed=0，卡死在「正在进入…」（d298） | 热路径钩子一律默认关闭，只有 `RPV2_UNDO_TRACE=1` 才装；可见性修复不依赖钩子 |
| 6 | HELLO 每次都强制重发 20 帧头像 + 全量 SNAP | 13 秒 295 帧 / 176KB 塞进单条 reliable channel 0 → 两端冻结约 2 分钟，互看不见（d286） | 头像按 hash 去重；SNAP 间隔去重；HELLO 退避 900→1500→2500→4000ms；SNAP/ICON 放低优先级最新覆盖队列（40ms 1 帧）；等快照时不超时（d287） |
| 7 | 主机只看 Steam lobby 成员数，人掉了就当离开 | lobby 成员视图会失真（host 看 1、guest 46 秒后才看 0），但 P2P 还活着 → 把活会话拆了，用户看到「自己退出」（d316） | 以 P2P 收包活性为准：`_peerRxAt` 按 peer 记时，8s 宽限（`member_left_keep` / `lobby_lost_keep`），静默 >8s 才驱逐；真实离开检测 ~8–12s |
| 8 | 双通道（P4 move + RT2S set + digest） | 状态分裂、互相覆盖；越修越乱 | V2 单通道文档 + rev + PATCH |
| 9 | 客机乐观改本地文档 / 本地回滚 | 主机 rev 与本地不一致时不可收敛 | 客机不乐观改文档；pending → 等 PATCH；不连续触发 RESYNC/快照 |
| 10 | 每次收齐 SNAP 都重新 `ArmBytes` | 重复 SNAP 在转场中触发 `arm_block slot_empty` / `not_home` → 误报「接收房主房间数据失败」（d290） | `P3Link` 记 `_armedCrc`，重复 SNAP 直接 `p3_snap_dup ignored=1`；陈旧失败条在编辑就绪后自清 |
| 11 | 运行时新建的 legacy `InputField` 指望游戏输入管线给键 | 收不到键盘事件（点得到、渲染正常、就是没字）（d292） | 用 `Keyboard.current` 自己喂键 + 打开面板自动聚焦（d292/d293：不依赖 EventSystem 选中比较） |
| 12 | 喂键的同时不管原生通道 | d293 后原生通道也能收键 → Ctrl+V 被贴两遍，首次粘贴出现 28 字双份（d295） | wait-and-see：`onValueChanged` 探到非我方写入就停喂；同帧重复 trim；粘贴后比对（d295/d296 加聚焦宽限） |
| 13 | `GetType().Name` 白名单过滤克隆出来的组件 | IL2CPP 包装体类型名 ≠ 托管名，把 Button/TMP 全删了，UI 控件全 0（d285d） | 用 `NuStripLogic` 精确处理逻辑组件（或按 `GetComponent<Type>()` 判），别按名字猜 |
| 14 | `transform as RectTransform` | IL2CPP interop 下可能返回 null（d285p） | `GetComponent<RectTransform>()` |
| 15 | 子件挂到父 handler 根节点 / 根件用 `handler.GetRoomItemParentTransform` | 子件被甩到地面；根件挂到自己后代/自环 | 子件：父 handler 的 `GetRoomItemParentTransform(zone)`（无锚点退回 zone）；根件：`RoomObjectInfo.GetRoomItemParentTransform(zone)`；都带环检查 |
| 16 | 绑定 `EnterRoom.CurrentFriendUrd`（或任何副本）当实时 URD | 副本/旧对象与游戏实际写入的列表不是同一个 → 同步写了没人看 | 实时绑定优先：工厂 reader（`_currentUserRoomDataReader@0x10`）→ `RoomSceneVariables.CurrentUserRoomData` → friend 兜底；定期比较指针，变了重绑；列表被换 → 重建引擎 |
| 17 | 在原生撤回恢复窗里抢先调 applier / 用墓碑清掉恢复出来的东西 | 与游戏 restorer/initializer 并发，把恢复打断（d284k）；墓碑把原生"撤回删除"恢复的件当迟到幽灵删掉（d284f） | 恢复窗内只做 RefreshVisual，不抢 applier；墓碑只在确实有在途创建（`_createdByUs`/`_pendingCreates`）时记，且只清无 URD data 的孤儿 |
| 18 | 客人退出/取消编辑时，把 discard 回滚当本地改动逐条上报 | 游戏 discard 回滚 = 把本次新增删掉、改过的还原 → 被当"客人的删除/修改"发给主机 → 客人退出后他放的家具被删（d295） | `guest_dialog` 缓冲窗口：见到确认对话框后暂存 op，按"确认退出 / 取消"决定冲刷或丢弃；不能简单"2.2s 全丢"——会把正常删除确认也吞掉变幽灵（d296） |
| 19 | 依赖"改完 10s 游戏会自己恢复 handler，否则给 up" | 游戏 restorer 卡死 → 永久无视觉且 `_rendered` 被假写成已渲染（d297） | 2.5s 窗后 `pl != null && h == null` 就自己 `RestoreWorldAsync` 补建（`v2_game_restore_stalled action=mod_restore`），不假写 `_rendered` |
| 20 | 空房加入/退出沿用 `>0` 件数条件 | 0 件房间：`num9 > 0` 永不进编辑；`p26_exit_own` 的 `num29 > 0` 永远超时 → `exit_fail_soft` → 状态残留 → 循环推编辑 / 重复 SetExiting（d303/d307） | 空房合法：`>= 0`；`expect+4`；`placed=0,handlers=4`；退出条件接受 `placed>=0` |
| 21 | 在 mod 里留本地测试按钮/热键/离线测试入口 | 残留热键、调试开关混在发布代码里，清理两轮才干净（d284m/n/o） | 测试逻辑不进发布 mod；真需要就单独写独立 mod（见下条） |
| 22 | 把本地双开的"让路"逻辑（跳过伙伴毕业信场景）塞进联机 mod | 只有本机双开需要，污染发布代码（d285z） | 单独做 GuestYield mod；联机 mod 零改动 |
| 23 | 用了 `D:\gogh_backup` 固定路径 | 无 D 盘玩家 `PreinjectBackup` 建目录抛异常 → 返回 false → **客人无法进房**（d317） | `SaveStore.BackupRoot()` = `%LocalLow%\RoomPreviewV2\backup`（不可写回退 `%TEMP%\RoomPreviewV2_backup`） |
| 24 | `LocalApplicationData.Replace("Local","LocalLow")` | Windows 用户名里含 "Local" 时路径被改坏 | `LocalLowDir()`：取 `LocalApplicationData` 父目录 + `LocalLow`（兜底 `UserProfile\AppData\LocalLow`） |
| 25 | 扫描所有 `SteamCloudSynced\*\SaveData` 取第一个 | 同一 Windows 用户多个 Steam 账号会取错槽 | 优先 `SteamCloudSynced\<SelfId>\SaveData`（via=self），Steam 未就绪才回退旧扫描 |
| 26 | 用大厅成员数/`_syncPeer` 判定一切；`SnapP2P.HasPeer` 在 host 走后不清 | 客机永不触发 watchdog；host 单人时 `syncPeer=self`，自己给自己发 ICON → 双头像（d285l/d288/d291） | `HasRealPeer()` 排除 self；`HostPeerLeft` 清 `_syncPeer`/icon/hello 状态；guest 看 `LastRxAt` 静默 + `PollJoinedMembers` |
| 27 | 开房后退出编辑不管；面板关房只清 UI 不清 lobby | 退出编辑房间还开着；还能自己加入自己；失败后残留"已加入/等待房主"（d285t） | 编辑场景离开 2 帧 → `AutoCloseSessionOnEditExit`；`ResetRoomState` 全清（含 `_joinedLobbyId/_joinFailed/...`）；`JoinStateSanity` 自愈；禁止开房中加入/重复加入 |
| 28 | 未开房就启动扫描存档 / 装钩子 / 每帧 Tick | 启动即扫 27 个房间存档 + 反射扫钩子 + 10s `v2_stat`，纯浪费（d285u） | `WatchdogActive` 门控一切（P20.Tick/FurnitureSync.Tick/SnapP2P.Tick；`SafeScan` 延后到开房时；`Ensure()` 钩子延后到首次开房/加入） |
| 29 | 隐藏原生取消/保存后自己画一套底部按钮 | 克隆按钮不可见（见 #3）；隐藏原生控件容易破坏原生绑定 | 客人：隐藏原生保存，原地复用原生取消当「离开」；房主：原生两键完全不动，只 `HostRemoteDirty` 时强制保存可点（d312/d313） |
| 30 | 把 `RoomItemTransformUI` 的值用 `transform.localPosition` 兜底 / 不处理失焦 | 客机精调"一刷新就退回"（d294）；输入框失焦/关面板不提交，数值留框里但没写回（d304） | 本地编辑优先窗口 + 超范围大小保真 + 应用后 URD 回写；RITUI 失焦提交 + `PlacedPosition` 原生偏移读写兜底（v1.6.10-d1） |
| 31 | host 保存按钮只在游戏检测到本地 Undo 时可用 | 远程 op 不进命令历史 → 保存永久灰（d313） | `HostRemoteDirty`（host 收到 OP 即置位）+ tick 里强制 `interactable=true` + `SaveIntent.Ensure()`；`link_end` 不清，只 `edit_scene_lost`/`session_reset`/`native_ui_reset` 清（d317） |
| 32 | 用 `S_RoomEditScene` 当 `GetActiveScene()` | 编辑场景是叠加场景，active 仍是 `S_RoomScene`（d285c） | `IsEditSceneLoaded()`（看场景是否加载） |
| 33 | 在房间/主界面/选房显示旧徽章或旧面板 | 用户看到"为什么在房间就显示"（d285h） | 只保留编辑场景顶栏入口 + 房间右侧《联机》加入入口 |
| 34 | 面板对齐用父级 `rect` 算 anchoredPosition | 受父级 pivot 影响算出 -790，面板跑到屏幕外（d285s） | 用世界坐标对齐（`layoutRt.TransformPoint(xMin-24, yMax, 0)`） |
| 35 | 直接把贴图 `Simple` 拉长 / 9-slice 乱设 ppuMult | 圆端变尖 / 星星被压扁（d285q/d285r） | Sliced + `pixelsPerUnitMultiplier = sprite.rect.height / rectHeight`（或原生值 3.0），只拉中间段 |
| 36 | 改 `Layout_Room` 高度但不改背景图类型 | 摆位槽被顶出灰底；Simple 拉伸变尖 | 背景改 Sliced+ppuMult=3.0；高度 212→273；持久化 `_ruLayoutRt/_ruLayoutBaseH` 防重置 |
| 37 | 运行时贴图不设 HideFlags | 退出再进编辑后圆形底/占位图丢失变方块（d285h） | `HideFlags.HideAndDontSave` + 按 null 检测重载（不要一次性锁） |
| 38 | 面板里放"加入"入口在编辑场景 | 编辑场景里 `ArmBytes` 必拒（not_home）；加入必须在自己房间 `S_RoomScene` | 加入只放房间右侧菜单《联机》；编辑面板只做开房/状态/断开/复位 |
| 39 | 用 `ExitFlow` 里再 `CaptureOrigSelect` 之类临时补 | `_origSelect` 恒 -1 → `exit_select=-1` → 生成 `RoomSaveDataV2_-1.bin` 多一张房卡（d288） | 进入前 `CaptureOrigSelect()`（`>=0` 才记）；`SelectMemory` 改 `num>=0`；`SlotInjector.RestoreBin` 只在 `_binWrittenByUs` 时删 select 文件 |
| 40 | 断线后只重置 mod 状态，不把客人带离注入场景 | 客人留在房主房间场景；GuestSession 已清 → 盘保护失效 → 游戏保存把房主 14 件写进客人槽 1/2（d305） | `P20.ReturnToOwnRoom/OwnReturnTick`（确认框→关编辑→回标题→选自己槽→进房）+ `SaveFileGuard.ShieldSnapshot/ShieldTick/ShieldOff` 盘保护直到自己房间加载完 |
| 41 | 退出/重进编辑后继续用缓存的 DI 服务/字典 | 旧场景代理悬空，getter 指向已销毁对象（d284h） | `ClearSceneApiCache()`（在 `edit_scene_lost`/`SessionReset`/`OnLinkEnd`/`ResetAll`）；`GetRoomObjectInfo` 校验对象属于已加载场景 |
| 42 | `if (now < _watchAt)` 之类的"节流" | Tick 刚把 `_watchAt` 设为 now+100ms → 恒真 → watcher 从未运行，移动/旋转/缩放全不上报（d284e） | 删掉该判断；任何节流都要有"首轮必跑"和真机日志证据 |
| 43 | 同一 UI 删除被两个钩子各发一条 Delete | 撤回栈/补丁噪声（d284e） | 1s 内按 id 去重（`v2_local_del_dup`），收到合法补丁解除 |
| 44 | 自定义材质应用失败后 PollCustom 把旧色当本地改动发出去 | applier 缺/失败时旧值≠文档值 → 被误判"本地修改"覆盖全房（d284d） | `_customTarget[id]=doc 期望 payload`，失败每 800ms 重试；成功前不回写 |
| 45 | 把"撤回/重做"同步逻辑挂在自己的命令历史/按钮上 | 重复实现 = 打架（d284f） | 原生撤回 → URD 被改 → watcher 捕获 → 正常 OP/PATCH；`mod_undo_move` 只对卡死的 move 撤回做最小接管（d308） |
| 46 | 用 skip 前缀让原 `UndoAsync` 不执行 | 返回 `UniTask` 的 il2cpp 调用方拿到零值 → NRE 闪退（d309） | 保持原方法执行（把 index 指到 0 → 无操作返回完成 UniTask），postfix 恢复新 rIdx；日志 `native=noop_restore=1` |
| 47 | 用 `P20.Tick` 等延迟重置立即执行 | 在 `edit_left_autoclose` 时抢在 `ExitFlow` 中间执行，把 `_flow` 清零 → 返房流程走不完 → 12s `exit_timeout`（d310） | 延迟重置条件加 `P20._flow == P20.Flow.None` |
| 48 | 用 `link_stat peers=0`（guest）等旧统计 | 误读 guest 没 peer（d315 改 1） | guest 端 `peers=1`；host 端真实 peer 数 |
| 49 | 单 peer 时代留下的提前 return / 去重字段 | 多 guest 下第 2/3 个客人永远不被 accept/推快照（d315） | 删 `TickHostFallback` 的 `_lastSentPeer != 0` 早退；按 peer 节流；`ClearAcceptQueues` 防上局 guest id 泄漏 |
| 50 | 代码里留大量"只写不读"字段、死方法、旧面板、旧链路 | 越积越多、打架、看日志以为在工作（d299/d306/d317 清理） | 审计一次删一次（d299 −6,676 行；d306 P20 −1,087 行；d317 清 `_lastSentPeer/_lastSnapAt/ClearPeerIcons` 等）；保留的只有 Harmony 反射/override |
| 51 | 日志全开刷屏 | 用户：一直刷屏看着不太好（d318） | 3 个出口统一 `GameBridge.VerboseLog` 门（默认关）；`RPV2_LOG=1` 或 `Mods\RoomPreviewV2.log` 空文件开启；只保留旧 DLL 冲突的 `MelonLogger.Error` |
| 52 | 在公开仓库放带个人路径/开发日志的旧仓库快照 | 个人信息泄露 + 内容过期误导（旧 README 还是 d280） | 新仓库 `RoomPreviewV2`：单初始提交、简版 README、csproj 用 `GameDir` 属性（默认通用 Steam 路径，本机路径放未提交的 `Directory.Build.props`） |

---

## 5. 分类踩坑清单（现象 → 根因 → 处理）

### 5.1 同步引擎 / 数据面

- **d281 朋友进不来（快照头被当 HELLO）**：`SnapP2P.cs` 里一个 `if` 缺大括号，导致快照头被当成 HELLO 处理；修复后还要注意第二个阻塞点——进场校验 handler 数要求严格 `items+4`，多出来的 handler 是合法的，改 `>=`。
- **d282 双向看不见（`err=pos`）**：远端 add 写 `PlacedPosition` 用 interop `Activator.CreateInstance(Nullable<Vector3>)` 失败 → 位置写不进；改为原生偏移读写 `ReadDataPos`/`ReadNullableF`。
- **d284b 首测双方看不见**：游戏 `CreatePlaceCommand` 在客机只把新件放进 handler 的 `UserRoomItemPlacementData`，绑定 URD 列表不增长 → V2 初版 watcher 看不到；加 `QueueAddEvent` 从 handler data 读记录，稳定 180ms 后 Add，并把 data 对象 `ListAdd` 进绑定 URD（`v2_adopt_urd`）。
- **d284d 最坏情况护栏**：URD 瞬时清空/部分掉落 → `v2_watch_empty_guard` / `v2_watch_mass_guard`；删除候选必须 `GetHandlerById(id)==null`；父子顺序（父未进文档子等待）；失败材质重试。
- **d284e 移动不同步**：`WatchLocalEdits` 开头 `now < _watchAt` 恒真，watcher 从未运行。子件挂到父根节点导致"强制地面"。双钩子重复 Delete。延迟销毁前检查是否已成为当前 handler（`v2_deferred_destroy_skip`）。
- **d284f 撤回幽灵**：mod 自己实现撤回 + 原生撤回并发（见 §2）。URD 抓错对象（要 live/factory reader）。根件挂接用错方法。墓碑误杀原生恢复。
- **d284h 玄学 30 项审计**：URD 重复条目（`DedupeUrdList` first-wins）；子件 zone fallback 自环（用 `RoomObjectInfo.GetRoomItemParentTransform`）；场景切换后 DI 缓存悬空（`ClearSceneApiCache`）；`ResolveLiveUrd` 加工厂 reader 第 0 优先；`GetRoomObjectInfo` 要求对象在当前已加载场景。
- **d284k 连续撤回丢件/不能动**：原生 restorer 先写 URD、后初始化 handler；mod 在回执时立即对带材质的子件调 applier，与游戏 initializer 并发 → 竞态；加恢复窗（等游戏初始化完再动材质/视觉）。
- **d284l 恢复窗 3 个逻辑洞**：d284k 新代码复查发现，离线模拟 R1–R3 复现并修掉。
- **d285l 双头像**：host 单人 `BindP2P` 把 `syncPeer` 设成自己 → 给自己发 ICON 又收到；`HasRealPeer()` 排除 `syncPeer==SelfId()`；`HandleIconMessage` 忽略 `from==SelfId()`。
- **d285v 朝向相反/偏转**：数据两端一致，问题在视觉施加：原生 `UpdateRotation()` 取隐藏状态 `_isDragging`/`_parentPlaceZoneObjectInfo` 分支，且 `Invoke` 吞异常、`SetParentAsync` 下一帧会再调它覆盖；修：`CanonicalLocalRotation` 复刻非拖拽分支 + `RefreshVisual` 后校正 + 2s 内 150ms 轮询校验（`rot_fix`），拖拽中不抢。
- **d286/d287 通道打爆**：见 §4 #6。补：`_snapReceived` 前不丢弃早放家具，改为 `v2_add_hold why=wait_snap`，超时 8s→15s；待发队列分高/低优先级，低优先级每 40ms 1 帧。
- **d294 适配 RoomItemTransformUI**：客人精调后"一刷新就退回"：RITUI 面板写值后刷新被服务器 patch/本地刷新覆盖；加"本地编辑优先窗口"、服务器范围外大小保真（超范围 clamp）、应用后 URD 回写。
- **d295/d296 退出删家具 + 幽灵**：取消编辑的 discard 回滚被当本地删除/修改发出；先加 `guest_dialog` 2.2s 全丢 → 把正常删除确认（也用 `S_DialogScene`）吞了 → 主机保留、客人已删，hold 过后 PollCustom 又把幽灵写活。正确：**缓冲后按确认/取消去留冲刷**（`v2_hold_buf`/`v2_hold_drop`），只丢 discard 回滚产生的那批。
- **d297 撤回删除后不显示、要房主转一下**：游戏 `UndoAsync` 走 restorer 卡住（`h=0`），mod 等 10s 放弃还假写 `_rendered`；改为 2.5s 后 `mod_restore` 补建视觉 + 5s 慢重试；`_rendered` 只在真正有 handler/视觉后写。
- **d301 从家具移到地面悬空/坐标乱**：接收端 `TryReattachRootToZone` 静默失败（`RoomObjectInfo` DI 拿不到/未 `Retype`），handler 仍挂旧家具锚点 → 世界位置 = 旧锚点 + 地面局部坐标；修 `ResolveRoomObjectInfo` 多路兜底 + `Retype` + `root_attach_fail` 诊断。
- **d302 快速连按撤回死锁**：`UndoAsync` 不可重入，连按使同一 `UndoTask` 重入 → 请求循环停摆（之后点不了/移不动/放不了）；加撤回重入闸门（未完成时后续撤回排队/抑制），`undo_probe` 记 `topKind/dtCls`。
- **d308 移动撤回卡死**：显示类 `<>c__DisplayClass18_0`（`CreateMoveCommand`）的 `UndoAsync` 挂死；只对这种顶部命令：读 `beforeMove` → `Retype` → `ReadUrdRecord` → mod 写回 URD + `RefreshVisual` + `EmitLocal(Update,"mod_undo_move")` + 手工做历史记账，并让原 `UndoAsync` 空跑（见 d309）。
- **d308 撤回误吞**：单靠 `rIdx` 签名会被"撤回后新放一件把 rIdx 顶回同值"欺骗；加 `_effectN` 效果计数（`EmitLocal`、`OnGameUrdApplyPostfix` 自增）一起判。
- **d308 子件看不见**：`RefreshVisual` 末尾若 handler GO `!activeSelf` 则 `SetActive(true)`（`v2_visual_activate`）；d307 日志实证子件 `active=0` 挂在 `Floor_00_Constraint`。
- **d317 关房后保存按钮又变灰**：`ResetEngineState` 在 `link_end` 清了 `HostRemoteDirty`；改为只在 `edit_scene_lost`/`session_reset` 清（另有 `NuResetState` 兜底）。

### 5.2 原生撤回 / 重做（贯穿版本）

- 时间线：d284f 停用 mod 撤回 → d297 撤回删除后视觉不出现 → d298 诊断钩子搞坏进房 → d301 探针换 `__instance` 才拿到 `RoomEditCommandHistory`（DI 容器/SceneContext 解析不到）→ d302 连按死锁 → d304 RITUI 失焦 → d307 撤回重入闸门签名误抑制 → d308 移动撤回挂死 + 效果计数 + 子件 active → d309 跳过 UndoAsync 零 UniTask 闪退 → d310 延迟重置打架。
- **最容易走的死路**：试图"绕过/接管"原生撤回。实际可行的是**最小接管**：只对确认卡死的 move 撤回做 noop 恢复 + mod 自己写回，其它全部交还游戏，watcher 同步。
- `undo_probe` 解析 `RoomEditCommandHistory` 必须走 `UnityEngine.Object` 的 `__instance`（`Retype`），Zenject 容器里直接 Resolve 拿不到（d301/d302）。
- `RoomEditSceneSequence` 的请求循环通过 await `UndoAsync` 推进——任何让 `UndoAsync` 不完成或返回零值的改法都会让编辑输入整体停摆（d297/d302/d309）。

### 5.3 进房 / 退出 / 会话状态机

- **d285b 加入顺序**：只能在房间 `S_RoomScene` 加入；编辑场景 `ArmBytes` 拒绝；主界面/选房 `need_room`。
- **d285c 叠加场景**：见 §4 #32。
- **d285t 退出编辑不关房 / 自己加入自己 / 残留"已加入"**：见 §4 #27。另外 `StartJoinFromRoom` 的 Busy 检查要在 `GuestSession.BeginHost` 之前；`ForceIdle` 必须走全量 `ResetRoomState`，否则 `Guest=true/_joinedLobbyId/_p2pActive` 残留让 `WatchdogActive` 永真（d285x）。
- **d285u 看门狗**：见 §4 #28。
- **d285w `SetIdle` 归档顺序**：原先把 `Move(Idle)` 放在 `VerifySlots()` 之前 → `GuestSession.Guest` 被清 false → 盘保护以 `not_guest` 拒绝并丢快照；改为先 `VerifySlots` 再 `Move`。同类：启动日志两个分支自相矛盾、`SnapP2P.Reset` 先清 `_sendBuf` 再算 chunks 永远打 1、30s 遗留 `UpdateProbe` 还在扫存档。
- **d288 host 关房客机不感知**：`Watchdog` Guesting 只认 `!HasPeer`，但 `HasPeer => _syncPeer != 0`，host 走后不清 → 永不触发；且 guest 从不看 `_joinedLobbyId`。修：guest 对端静默 15s（`LastRxAt`）+ 每 2s `PollJoinedMembers`（`<2` 或 owner 变自己/不在 → 连续 2 次 → `PeerLost("host_left")`）+ toast。**同一批**：`_origSelect` 未赋值 → `exit_select=-1` → 写出 `RoomSaveDataV2_-1.bin` 多出房卡；`SlotInjector.RestoreBin` 删掉游戏原生 `CurrentSelectUserRoomId.bin`。
- **d290 失败条卡死**：见 §4 #10。
- **d291 host 侧 peer 清理**：`PollMembers` 只改人数；补 `HostPeerLeft → SnapP2P.HostPeerLeft → FurnitureSync.OnPeerLeft`（清 `_syncPeer`/icon/hello/`_lastSnapAt` 等，保留 host 监听）；`NuApplyState` 的「P2P 已启用」只在 `HasRealPeer()` 时显示。
- **d303 进一次→退出→再进卡死**：五环：空房 `p26_exit_own` 永远超时 → `_editSeen/_exitDone/_editPushed/_expectItems` 残留 → `ExitFlow` 重复 `SetExiting` 161 次 → watchdog `exit_timeout` 踢下线 → `AutoEditTick` 未门控残留 `_expectItems` 反复推编辑。修：`ResetEntryState`、`OwnExpect` 不再伪造 fallback、`ExitFlow` 先判 `_exitDone`、`AutoEditTick` 门控（`_armed && !_exitDone && _irStage<=0 && 非 Exit* flow && SessionGate.Active`）、`ClearExitResidue+Disarm`、`HostUrdTick` 客机优先 friend URD、`ResetFromWatchdog` 客机 `PushMoveToTitleRequest`。
- **d305 关房后客人留在房主房间 + 写盘覆盖槽**：见 §4 #40。修后实测：9 秒回自己空房、槽 2 保持 0 件未覆盖。
- **d306/d307 空房加入慢**：`InjectReenterTick` 的 `num9 > 0` 拒绝 0 件房；`ArmPendingNow` 未设 `_expectHandlers`（空房=-1）；`TriggerEditAuto` 只在 `_expectItems>0` 设；`EnterGateNow` 的 `num5==0` 恒 fail → 全改 `>=0`/`<=0` 放行。`ResetRoomState` 统一停用 ConfigHook/EditForce/CommandPatch/SaveFileGuard/EnterOverlay，并反射 `P20.ResetRuntimeState`（248 个静态字段复位，保留返房必需的 `_ownRetSlot/_origSelect/_armSlot`）。
- **d309 闪退**：见 §4 #46。
- **d310 延迟重置与 ExitFlow 打架**：见 §4 #47。
- **d316 联机不稳自己退出**：见 §4 #7。实测 d316：4 分钟稳定（67 guest op + 36 host op，两端 doc=24 一致，103 patch），客人主动离开后 host 8s 宽限内 `member_left_keep` → ~9.9s 驱逐。

### 5.4 网络 / Steam / P2P

- **d281 缺大括号**（见上）。
- **d287**：HELLO 放大修复（见 §4 #6）。
- **d290**：`SnapP2P` 发完最后 chunk 下一 tick 才发 end；guest 收齐即回 `SNAP_OK`，host 在 `PumpSend` 完成块无条件重置 `_resendLeft=2` 白重发两次；加 `_ackSeen` + `snap_resend_skip reason=acked`。
- **d314 4 人联机（host + 最多 3 guest）**：`ManagedSteam.MaxPlayers=4` + accept FIFO 队列；`SnapP2P` `_peers` 表（MaxGuests=3）、按 peer 快照发送队列、10s/peer 节流、per-peer ack/resend、广播心跳（单人时不再空转）；`FurnitureSync` `_chunkByFrom` 按来源分桶、`TxFrame{To,Key}` 定向/广播、SNAP/ICON 按目标去重、HELLO 按 peer 回 SNAP/ICON、RESYNC/REV/PONG 定向、`_peerIcons` 多头像 + 离开空 ICON 广播移除、`OnPeerLeft(peer)`；`NativeUi` 3 个 peer 头像槽（-220/-266/-312，bar 360）、人数 `/4`、满员文案。
- **d315 多 peer 审计修正**：`TickHostFallback` 去掉 `_lastSentPeer!=0` 早退；`ManagedSteam.ClearAcceptQueues()`（防上局 guest id 从 `LastAcceptedPeer` 泄漏到新局 `BindP2P`/`HasRealPeer`）；host 定时 SNAP 加 `PeerCount>0`（solo 不再 `v2_snap_tx timer*` + `rt2_tx_fail nopeer`）；`OnPeerLeft(peer)` 清 `_chunkByFrom[key]`；guest 端 `link_stat peers=1`。
- **d316 活性判定**：见 §4 #7。`SnapP2P._peerRxAt` 按 remote 记时，`PeerRxAgeSec/IsKnownPeer/AlivePeerCount`；host `PollMembers` 对 Steam 已消失但 `IsKnownPeer && rx_age<=8s` 的 peer 保留（`member_left_keep`），静默 >8s 才驱逐；guest `PollJoinedMembers` 同理 `lobby_lost_keep`。真实离开检测 8–12s。
- **房间满员**：`EnterResponse==2` → `join_fail response=2 full`，UI 文案「房间已满（最多 4 人：房主 + 3 位客人）」。
- **已知边界**：Steam lobby 真失效时新客人加不进来（已入房者继续）；无主机迁移（房主离开 = 房间解散）。

### 5.5 UI / 输入 / 原生界面

- **d285 原生 UI 拼接**：克隆原生 TMP/按钮/关闭按钮；strip 掉模板上的逻辑组件（`NuStripLogic`）并 `SetSiblingIndex`。
- **d285d** 见 §4 #13；**d285h** 见 §4 #37；**d285i** 红框实际是 `Body/Header/TopRightLayout` 里“恢复房间”左侧，不是左上标题条；**d285j** 未开房时显示状态文字不显示头像；**d285k** 按钮与恢复房间同尺寸 166x56、状态/头像放按钮左侧；**d285l** 胶囊用 `Simple`（Sliced ppuMult 4.61 把 80px 圆角压成 17px 显胖）。
- **d285m/n** 房间右侧《联机》入口 + 仅加入面板；编辑面板去掉加入区。
- **d285o/p/q/r/s**：右侧菜单溢出（拉高 212→273）→ `as RectTransform` null → Sliced ppuMult=3.0 → 面板与「房间」齐平 + `RuStyleTmp` 重置换行/行距/overflow/字号（克隆来的 TMP 是单行 12px 模板，提示文字"少一半"）+ 输入框/按钮星星端帽用 Sliced+ppuMult 保形 + 世界坐标对齐（-790 事故）。
- **d289 DOTween.KillAll**：见 §4 #4。保留只读探针 `EditGateTick`（每 2s，节流）与 `IsModalWindowShown==true && handlers==0` 的自愈（最多 3 次）。
- **d292/293/295/296 配对码输入**：运行时 legacy InputField 收不到键 → `Keyboard.current` 喂键（0-9/A-Z/Backspace/Esc/Enter/Ctrl+V/Ctrl+A）→ EventSystem 选中比较恒 false（`input_focus sel=0 focus=1`）→ `_ruKeyArmed` 面板打开即武装 → 原生通道能收键后重复粘贴双份 → `onValueChanged` 探到原生写入即停喂（`_ruLegacyWorks`）+ 同帧 trim → 面板关闭/退出编辑清武装、清输入。
- **d311/312 客人底部**：见 §4 #3。`P20.ReturnInProgress`；`NuOnGuestLeaveClicked → OnManualReset → own_return`；每 0.15s 重绑 onClick 剥掉原取消监听（防游戏晚绑定把客人送回丢弃确认框）。
- **d313 host 保存**：见 §4 #31。`NuGuestFooterTick` host 分支 `SaveIntent.Ensure()` + dirty 时强制 `_nuSaveButton.interactable=true`（`save_force on=1 why=host_remote_dirty`）；实测 07:58:43 host 点保存 → `save_intent=1 via=button` + `fs_write path=RoomSaveDataV2_2.bin size=12528` 落盘。
- **d314 头像**：3 个 peer 槽 + `GetPeerIcons` 填槽 + `avatar_peer_slot active=<n> connected=<n>` + `entry mode=avatars self=1 peers=<n>`。
- **TMP/面板/输入框通用坑**：克隆来的 TMP 要显式重置 `enableAutoSizing/fontSize/enableWordWrapping/overflowMode/lineSpacing/margin/alignment/color/raycastTarget`；`raycastTarget` 对装饰文字要关。

### 5.6 存档 / 写盘 / 路径

- **客人不写盘**：`SaveFileGuard`/`SaveBlockPatch`/`GuestSession` 拦截 `RoomSaveDataV2*`；客人自己的房间靠进房前 `PreinjectBackup` + 退出 `ReturnToOwnRoom` + 盘保护（`ShieldSnapshot/ShieldTick` 300ms 回滚直到自己房间加载完）。
- **临时槽注入**：`SlotInjector` 改 select 文件 + 槽位，退出后恢复；`_binWrittenByUs` 只在本局真写过 select 文件时才删（d288）。
- **d305 盘保护**：见 §4 #40。
- **d317 可移植性**：备份根 `%LocalLow%\RoomPreviewV2\backup`（`preinject\`、`slotinject_<stamp>\`、`session_dirty.flag`），不可写回退 `%TEMP%\RoomPreviewV2_backup`；`LocalLowDir()` 修 `.Replace("Local","LocalLow")`；`DefaultDir()/TrySelectWriteDir()` 优先 `SteamCloudSynced\<SelfId>\SaveData`（via=self），Steam 未就绪回退旧扫描/ambiguous 逻辑。旧 `D:\gogh_backup` 不再写入。
- **删除范围**：`File.Delete/Directory.Delete` 只作用于 mod 自己的 temp/shield/snap/slot/backup 文件与 `CurrentSelectUserRoomId.bin` 回滚（且仅本局写过）——审计脚本每次都扫这一点。

### 5.7 构建 / 发布 / 分享

- **同名旧 DLL 冲突**：`Mods\RoomPreview.dll` 还在 → mod 自禁用并打 `MelonLogger.Error`（`v2_conflict old_roompreview_dll_loaded=1`）；发布包说明里必须写“删掉旧 `RoomPreview.dll`”。
- **同 DLL 握手**：`BuildSha8`（MVID 前 8 位）不一致 → `handshake_fail` / `hello_abort`，配对码也救不了；所有玩家必须同一份 DLL。
- **MVID/版本识别**：启动首行 `v2_build=<MVID8> proto=2 engine=coredoc rel=dNNN`；发布记录同时记 SHA256 前 12 位、文件大小、MVID；同一源码在不同目录/干净克隆构建出的字节可能不同（文件枚举顺序等），功能相同，但不同构建的 DLL 不能混用。
- **d318 静默**：全源码只有 3 个 `MelonLogger.Msg` 出口：`GameBridge.Log`（所有子模块）、`RoomPreviewMod.MLog`（NuLog/NuWarn）、`SteamInterop.Log`；统一走 `GameBridge.VerboseLog`（默认 false；`RPV2_LOG=1/true/on` 或 DLL 同目录空文件 `RoomPreviewV2.log` 开启，判定一次缓存）。排障文件 `MelonLoader\Latest.log` 里由 mod 产生的行会完全消失。
- **构建可移植**：csproj 用 `GameDir` 属性（`-p:GameDir=...` > 环境变量 `GOGH_GAME_DIR` > 默认 `C:\Program Files (x86)\Steam\steamapps\common\gogh Focus with Your Avatar`）；`GameDirCheck` 找不到 `MelonLoader\net6\MelonLoader.dll` 时直接报错；本机路径只放未提交的 `Directory.Build.props`。
- **分享**：`RoomPreviewV2.dll` + 简短 `联机装修_说明.txt`；上限 4 人、gogh 4.1.2、房主必须点保存、客人不写盘、备份路径；日志默认关。
- **公开仓库**：干净单提交、无旧历史、无个人路径/用户名/QQ、README 面向使用者，详细数据留在本地。

### 5.8 测试 / 取证方法的坑

- **自测绕过真实校验**（见 §1.3），历史上有过"自测能进 Apply、真会话被拒"。
- **本地双开客机黑屏不一定是 mod**：d285y 查到客机卡在游戏自己的「读伙伴信」场景 `S_ReadLetterScene`（沙盒存档刚触发伙伴毕业流程）；这类"本地原因"不要往联机/P2P 上查。让路逻辑另做成 GuestYield，不进联机 mod。
- **双开环境**：Sandboxie 客机日志/存档在沙盒目录（`SandboxData\...\drive\E\...`），不在原游戏目录；两端时间戳时钟不同，对时间线要按相对顺序。
- **PowerShell 控制台中文乱码**：只影响显示，文件本身 UTF-8；写脚本输出到文件再读。
- **反汇编/偏移工具**：RVA = VA - 0x180000000；dump.cs 里 `Nullable<T>` 字段要看原生布局，不要凭 C# 类型。il2cpp 方法返回 `UniTask` 时 Harmony 前缀返回 false 会被当成 async 跳过，探针要 patch 公开桩而不是状态机 `MoveNext`。
- **"模拟通过"≠"真机通过"**：d284、d285、d297、d302、d308 都是模拟过了真机还出问题——每次修完必须给真机日志判据。
- **不要只看单一证据**：d284g 要求每个结论有真实数据，自己纠正过两条错结论；日志里的 `ok=1` 可能是假象（如 `move_verify` 自己比自己、`v2_visual_giveup` 把 `_rendered` 写成功）。
- **"归零"要看哪一端**：d300 的 host→guest 通、guest→host 从撤回后归零 → 不是丢包，是游戏请求循环停摆；别急着改网络代码。

---

## 6. 版本编年（简表）

### V1 时代（d261–d283，旧单文件工程）

| 版本 | 一句话 |
|---|---|
| d261–d279 | 多轮问题单+数据核对：12/15 段格式、Nullable 写入、RetryOp 回弹、Ack 撞号、VOffset 漂移、节流吞 move、culture、PendingAttach 等 |
| d280 | 24 项修复 + 全环节模拟，旧版最终"成品"（`709F5D8B5625`，后被 d281 实测打脸） |
| d281 | 朋友进不来：SnapP2P 缺大括号把快照头当 HELLO + handler 数严格相等 |
| d282 | 双向看不见：远端 add `err=pos`（interop Nullable 构造失败）→ 原生偏移读写 |
| d283 | 父子挂接失败/删除残影/主机权威坐标；客机日志事故 → 决定重写 |

### V2 时代（d284–d318，新工程）

| 版本 | 主题 | 根因 / 关键词 |
|---|---|---|
| d284 | V2 重写：RoomDocument + HostAuthority + ClientSession + 场景投影 | V1 双通道状态分裂；`ghost_sweep` 教训 |
| d284b | 首测双方看不见 | 本地新增只在 handler data，不在 URD 列表 |
| d284c | 撤回/重做（后于 d284f 停用） | mod 撤回 vs 原生撤回 |
| d284d | 最坏情况审计护栏 | 空列表/大批缺失守卫、材质重试、父子顺序 |
| d284e | 移动不同步 / 强制地面 / 撤回幽灵 / 双 Delete | `now<_watchAt` 恒真；挂父根节点；双钩子 |
| d284f | 停用 mod 撤回；live URD；根挂接；墓碑误杀 | 与原生 Undo 冲突；URD 抓错对象 |
| d284g | 只读探针 `ApplyToUserRoomItem` / `UndoAsync` | 用数据核对结论 |
| d284h | 玄学 30 项 | URD 重复条目、zone fallback 自环、缓存悬空 |
| d284i–j | 日志核对 + interop 元数据审计 | 节流修复、未跑分支复查 |
| d284k–l | 原生恢复竞态（连续撤回） | restorer 先写 URD 后初始化 handler vs mod 抢先调 applier |
| d284m–o | 删本地测试按钮/热键/离线测试 | 两轮清理 + 对照备份审计 |
| d285–e | 编辑场景原生 UI 入口 | 叠加场景 active≠edit；`GetType().Name` 白名单误删；嵌入贴图 HideFlags |
| d285f–l | 头像入口/ICON 同步/布局 | 自己发自己 ICON→双头像；按钮尺寸/胶囊形状 |
| d285m–n | 房间右侧菜单《联机》加入入口 | 加入只能在房间；编辑面板去掉加入 |
| d285o–s | 右侧菜单灰底/面板对齐/文字/星星 | `as RectTransform` null；Sliced+ppuMult；-790 屏外 |
| d285t–u | 退出编辑自动关房；看门狗 | 残留加入态、自己加入自己；未开房不扫描 |
| d285v | 朝向 | `UpdateRotation` 非拖拽分支规范化 + 旋转校验 |
| d285w–x | 源码复查/大清理 | `SetIdle` 顺序、旧面板/旧链路死代码、ForceIdle 全清 |
| d285y–z | 双开黑屏（伙伴毕业信）→ GuestYield 独立 mod | 不污染联机 mod |
| d286–d287 | 真机双方互相看不见 | HELLO 放大打爆通道 → 去重/限流/低优先级队列/退避 |
| d288 | 关房客机不感知；exit_select=-1 多房卡；误删 select 文件 | `_origSelect` 未赋值；`RestoreBin` 删原生文件 |
| d289 | 关房后编辑界面点不了 | `DOTween.KillAll(false,null)`=DespawnAll 杀全游戏 tween |
| d290 | 接收成功却弹失败 | 重发 SNAP 抢跑 ACK + 重复 SNAP arm_fail + 失败条不自清 |
| d291 | 对方退出主机仍显示头像 | PollMembers 只改人数不清 peer/icon/hello |
| d292–d293 | 配对码输入框打不了字 | 运行时 InputField 收不到键 → Keyboard 喂键；选中门恒 false → 面板打开即武装 |
| d294 | 适配 RoomItemTransformUI | 本地编辑优先窗口 + 超范围大小保真 + URD 回写 |
| d295–d296 | 客人退出被删家具 / 幽灵家具 / 粘贴双份 | discard 回滚被转发；盲 hold 吞删除；喂键与原生重复 |
| d297–d298 | 撤回删除后不显示；进不去卡「正在进入…」 | 游戏 restorer 卡 10s → mod 2.5s 补建；undo_trace 热路径钩子搞坏加载 → 默认关闭 |
| d299 | 全面审计删 6,676 行 | `SetSelectRoomObject` 三重挂钩、死 SaveBlockPatch、第二套 undo、缓存 |
| d300–d302 | 撤回请求循环停摆/root_attach/连按死锁 | `UndoAsync` 不可重入；探针 `__instance`；Retype |
| d303 | 进一次退再进卡死 | 空房 exit_own 超时 + 状态残留 + ExitFlow 重复 + AutoEditTick 未门控 |
| d304 | RITUI 位置改完不生效 | 失焦不提交 + `(Vector3)Nullable` 强转失败（v1.6.10-d1） |
| d305 | 关房客人留房主场景 + 写盘覆盖槽 | 不返房 → 盘保护失效 → 14 件写进客人槽；`ReturnToOwnRoom` + 盘保护 |
| d306–d307 | 全量审计/空房加入慢/撤回误抑制/退出全量重置 | `>0` 拒绝空房；`ResetRoomState` + `P20.ResetRuntimeState`；`UndoGateSig` |
| d308 | 移动撤回卡死接管 + 误吞 + 子件 active=0 | DisplayClass 18_0；`_effectN`；`SetActive(true)` |
| d309–d310 | 闪退 + 延迟重置打架 | 跳过 `UndoAsync` 零 UniTask → NRE；等 `P20._flow==None` |
| d311–d313 | 客人「离开」按钮；房主保存按钮 | 克隆不可见 → 原地复用原生取消；保存 = CanUndo → HostRemoteDirty |
| d314–d315 | 4 人联机 | MaxPlayers=4、accept 队列、多 peer 发送队列、分桶、定向/广播、头像槽；5 处审计修正 |
| d316 | 联机一会儿自己退出 | lobby 成员视图掉但 P2P 活着 → P2P 活性 8s 宽限 |
| d317 | 成品前审计 | 去硬编码 `D:\gogh_backup`、LocalLowDir、SelfId 账号目录、`link_end` 不清 dirty、清死代码 |
| d318 | 静默版成品 | 3 个日志出口统一门控；默认零日志；`RPV2_LOG`/`RoomPreviewV2.log` 开启 |

---

## 7. 复测 / 守则（每次改完照这个查）

1. **看门狗**：未开房/未加入时不应有 `scan dir=`、`v2_stat`、`p4_hook/v2_hook`、`rt2_rx_total`；开房/加入才 `watchdog=on` 并装钩子。
2. **握手**：`v2_build=<MVID8> ... rel=dNNN`；`handshake sha=.. peer=.. ok=1`；`v2_snap_ok`；`v2_reconcile created=0 updated=0 removed=0`。
3. **双人流程**：客人新增见 `v2_op_tx kind=add` → host `v2_op_rx` → `v2_patch_rx`；两端 `v2_stat` 的 `doc/rendered/hosturd` 一致；无 `v2_visual_giveup`、`v2_add_timeout`、`v2_watch_empty_guard` 刷屏。
4. **撤回**：只用游戏原生撤回；host 的 Undo 历史不含远程 op（远程改动由客人自己撤回或 host 删除），这是已知边界。
5. **保存**：客人底部只有「离开」；房主底部原生「取消 / 保存」；客人改过后 `save_force on=1`，点保存出 `fs_write path=RoomSaveDataV2_<slot>.bin`；退出编辑 `v2_host_dirty=0 why=native_ui_reset`。
6. **离开/断线**：客人点「离开」`own_return ok=1`；房主关房/退出后客人 ~8–12s 回自己房间（`disk_shield off restored_total=0`），host 端 ~10s 内清 peer/头像。
7. **日志**：发布版默认 0 行 `[PV]`；排障时 `RPV2_LOG=1` 或 `Mods\RoomPreviewV2.log` 空文件重启，首行应出现 `v2_build=... rel=d318`。
8. **已知边界**（不属于 bug）：只同步家具摆放与自定义材质（墙纸/地板/天花板/灯光/BGM 不同步）；无主机迁移；Steam lobby 真失效时新客人进不来；host Undo 不含远程操作；4 人（3 guest）的满员场景在 d314 后只做过 2 人实测，3 客人并发尚未实测。
