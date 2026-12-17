# 踩坑与死路大全（RoomPreview 联机装修 Mod · 全史版）

> 适用游戏：`gogh Focus with Your Avatar` 4.1.2；整理时对应版本：RoomPreviewV2 **d318**。
> 覆盖范围：整个 Mod 从零到成品——**2026-12-01 22:27 的 T-102「联机装修取证」起步**，到读档预览器 / 槽位注入（T 系列，12-01~12-03）→ 进房/退出链、`结论总表`（C 系列，12-04~12-09）→ 旧单文件版 V1（d1–d280）→ 重写版 V2（d284–d318），以及团队各工位（lead / code / research / qa / ui / supervisor）的记录与跨 mod 通用踩坑。
> 每条尽量写成「现象 → 根因 → 处理 / 教训」，括号里的 `T-xxx`、`Cxx`、`dNNN` 是当时的任务号 / 开发迭代序号（不是发布号）。日志关键字来自源码，排障时可直接 grep。
> 来源：团队进度与交接记录、`【失败教训】踩坑记录`、各角色 `*_踩坑`、旧工程 README、d261–d318 的 MEMORY / 进度文档 / 实机日志。已去掉个人路径与账号信息。

---

## 0. 先看这十二条

1. **别猜，拿数据说话。** 静态"看着对"不算数：dump.cs / GameAssembly.dll 反汇编 / 真机日志，至少两样对得上。历史上多次"静态推理通过、真机翻车"。写进记录的每个结论都要有证据行。
2. **场景只做投影，永远不要用全场景扫描当删除依据。** 旧版 `ghost_sweep` 按"读不到 id"删物体，把玩家真家具删过；V2 的文档里删除只来自显式 Delete 补丁。
3. **不要重新实现游戏已有的机制。** 自己写 Ctrl+Z 撤回 → 和游戏原生撤回同时跑 → 幽灵家具 / 点不了；正确做法是让原生撤回干活，mod 只监听数据变化再同步。同理：不要自己用 `SceneManager` 重载场景来"换房"。
4. **不要往游戏热路径挂钩子。** 诊断用 `undo_trace` 钩在 `RestoreAsync` / `LoadPrefabAsync` 等加载热路径，直接把客人进房搞坏（只出 5~10 个 handler，卡死「正在进入…」）。诊断钩子默认必须关闭。
5. **IL2CPP interop 的"C# 看着理所当然"很多不成立**：`GetComponent(Il2CppType)` 预热前恒 null；`as RectTransform` 返回 null；`GetType().Name` 不等于真实类型名；`Nullable<T>` 包装类不能直接强转/构造；`Invoke` 调 `UniTask` 方法丢弃返回值等于吞异常；包装类之间不能 `as`。
6. **数据结构只留一个事实来源。** V1 双通道（P4 move + RT2S set + digest）状态分裂；V2 用 `RoomDocument` + 主机唯一写者 + 单调 rev + PATCH 广播。
7. **状态机要有门。** 未开房/未加入不扫描不传输（全局看门狗）；`_armed`、`_snapReceived`、`_flow`、epoch 都要有进入/离开的成对清理，否则残留状态会自激（退出后还开房、自己加入自己、反复推编辑）。
8. **网络包不要放大、不要抢跑。** 每次 HELLO 都重发头像 + 全量快照 → 把可靠通道打爆冻结两分钟；收齐快照前就确认 → 白重发。凡是"收到就重发/收到就 arm"的地方都要有去重和节流。
9. **可移植性**：不要写死盘符、个人用户名、固定账号目录、固定槽号、固定游戏路径；备份放 `%LocalLow%`；找不到就回退。**客人永远不写自己的房间存档**。运行时新建的房间槽，游戏启动缓存可能根本看不到。
10. **发布与分享**：两端必须同一份 DLL（握手校验构建 SHA/MVID）；旧 `RoomPreview.dll` 必须删掉；日志默认关闭、可一键开启；公开仓库不带个人路径和本地开发日志原文。
11. **先验证验证手段本身，再去验证功能。** 探针没预热会把"其实正常"报成"没写进去"；本机装了 UnityExplorer 会掩盖整类"未预热"bug（必须有一台 mod 很少的对照机）；`patch 挂上了` ≠ `会触发`（内联/零调用者），必须有命中计数。
12. **"没生效"先查测试条件是否撞车**（值本来就一样、场景不对、选了看不出差异的用例）；**成功路径也要打日志**；截图要成对并标注状态。

---

## 1. 全史四阶段：每一步为什么走到下一步

### 1.1 阶段 A：起步与 T 系列（**2026-12-01 22:27** ~ 12-03）——从"联机装修可行性取证"到"客人真的进了房主编辑界面"

- **起点（2026-12-01 22:27，`qa_T-102 / research_T-102 / code_T-102 / ui_T-102`）**：任务 T-102「联机装修取证 + mod 兼容性」（当时游戏 **4.1.0**，dump `dump_20261123`，RVA−Offset 0x1800）。结论：家具布置全部走「房间快照」（`UserRoomDataV2` / `room_data.json`），只有玩家主头像与子头像走实时 P2P；多人房（`S_RoomMultiScene`）**没有**编辑场景加载器也没有 `MoveRoomEditRequest` 消费 → "直接进原生多人房装修"不可行；X-Z 倾斜是纯本地字段。同日/次日补各工位调查：`qa_T-102` 最小验证矩阵（备份 27 槽、只观察不保存）、`code_T-102` 工具链探明（系统只有 .NET 6 runtime、无 SDK，用便携 `dotnet8` SDK 8.0.428 编 net6.0；MelonLoader 0.7.3 net6）、`ui_T-102`、`research_T-102_r2/r3`。
- **12-02 前夜连续任务**：T-104 重 dump 4.1.1（`dump_20261202`，RVA−Offset 0x1000）；T-105 Scale 字段；**T-107「装修场景双人实时」五问** → Q1 否定（只有单人 `RoomSceneSequence` 消费 `MoveRoomEditRequest`；`RoomMultiSceneSequence` 没有 `IRoomEditSceneLoader`）→ "在原生多人房一起装修"这条路当场判死，改走自建进房；T-108 `LoadRoomEditSceneAsync` 取数；T-110；T-113 存档结构（`/UserRoomId/Index` + `/LocalFileSlot/SlotId`）；**T-115 独立房间预览器三问**（选中项可改；列表不是实时扫盘——`UserRoomDataCache` 缓存、`GetSlots` 只在 `Init`；导入导出 = 只拷 `.bin`）。
- **T-109 / T-112 / T-117 / T-118 / T-119 只读工具 + 预览器**：
  - `SteamPairProbe`（T-109）：证明能建私有 lobby、不 Init/Shutdown Steam；`RoomClone`（T-112）：只写空槽不覆盖已有；
  - `RoomPeek`（T-118）：读并解密 27 个 `RoomSaveDataV2_*.bin`（单行 JSON；**AES-128-CBC/PKCS7 + PBKDF2-SHA1(1000) 16B key**，`salt16 + iv16`，密码 `PASSWORD_NOT_IN_USE_<slot>`；无 MAC），**27/27 解析成功**；`CurrentSelectUserRoomId.bin` 48B，明文 `01 01 <i32 roomId LE>`（同加密格式）；
  - `RoomPreview` UGUI 27 行可点预览器（T-119/120~129）：注入前保存 `_origUrd`，失败 / desync / 超时回滚；按钮仅在有 `S_RoomScene` 时可用；反序列化后三条自检（件数/ID/baseId）不一致就 `PREVIEW_ABORT reason=desync`。零写盘已证（编辑序列只有 `IVariableSetter<CurrentUserRoomData>@0x90`，ctor 无 repo/getter）。
- **12-02 讨论/口径**：`lead_ux_20261202` 定稿 UX（房主开房 → 配对码 → 客人入厅拉快照 → 内存注入进编辑 → 双方 delta；客人全程不落盘）；T-241/T-243 路线评估（A 主 / B 降级 / C 后 PoC / D 不投入 / E 实验 / F 过渡）；之后 T-155（32 位名表/缓存）、T-156（客人成员数=0 修复）、T-157、T-158。
- **T-157 槽位注入进别人房间**：流程钉死为 `CloseRoomEdit → 写 max+1 空槽（绝不覆盖已有槽）→ 直写 CurrentSelectUserRoomId.bin → 备份/读回校验 → installer 的 MoveToRoomRequest pusher → MoveToRoom → handle/handlers 重载判定 → MoveRoomEdit`；失败删临时槽 + 还原 select。`T-157` 前身 T-171~T-176 走过 S_RoomScene 直切、写 select 文件、接口 `PushRequest`、半自动、`RoomSceneInstaller._moveToRoomRequestPusher@0xB0`。
  - 死路：在 consumer 上调 `IRequestPusher<T>.PushRequest` → `TargetException`（显式接口实现，且对象不对）；只写 select 文件游戏不认（内存里另有数据）；房内直接发 `MoveToRoomRequest` 是 noop。
- **T-158 P2P 快照**：`RP1` 头（槽/长度/CRC）、16KB 分片、HELLO 重发、accept 多源；实测 `p2p_recv bytes=11152` 传输已证。
- **T-221（12-03 05:01）第一次真正进入房主编辑界面**：674 件可见可选（`enter_edit=ok scene=S_RoomEditScene`、`reload_ready=1 handlers=674 placed=674`）。
- **T-222 ~ T-228 退出闭环 & 三真因**：
  1. **`RoomSceneSequence.IRoomSceneHandler.Unload` 不卸载场景**：反汇编只有一条 `mov byte [rcx+0x4e9], 1`（置标志位）。所以 `reload_unload=ok` 是假的 → 旧 `S_RoomScene` 没卸，两个 handle 交替、`installer_instances=2→3`、地图融合。必须 `SceneManager.UnloadSceneAsync(oldHandle)` 并等 `!isLoaded` 再 load。
  2. **原生已装配又 Restore 一遍**：`config_count=674` 原生装好 674，mod 又 restore 674 → `handler_scene=719`；而 `clear_handlers` 只清到了 `Resources.FindObjectsOfTypeAll` 里的 prefab asset（25 个），场景里 live=0。规则：原生 `handlers>0` 且与 `config_count` 一致就跳过 `RestoreAsync`，3s 后仍为 0 才兜底。
  3. **`PlacedRoomObjectCount` 读旧 installer 的 vars**：`FindAll(...).First()` 在多个 installer 时命中旧对象（vars 恒 674）。改按当前 active scene.handle / 当前 installer 读。
  4. **游戏没有 `MouseCursor` 实例**（实例数 0）→ 只能自绘 32×32 箭头（OnGUI `Repaint`，不 `Event.Use`，成功才隐藏系统光标）。
  5. **T-229 ~ T-239**：4.1.2 程序集搬家（按名 + 晚加载）；DI 接口路线（`SceneContext`/registry/probe）；`b__2` 容器 / `global_reject`；`ConfigHook` 按签名定位；`Initialize` 前缀注入 + `restore_lists`；失败态（`ShowFailure` 两按钮同名"退出"点不动 → 左「重试」右「退出」）；`8E7D58A7`（299,520 B，12-03 21:15）。

### 1.2 阶段 B：C 系列（2026-12-04 ~ 12-09）——注入链、退出链、换房、保存、把 P2P 接进房

- **4.1.2 dump 换版**：`dump_20261203_412`，metadata 39，**RVA − Offset = 0x1A00**（4.1.1 的 0x1000 作废）。`RoomSceneInstaller / RoomSceneSequence` 搬到 Il2CppInstaller / SequenceAssembly，运行时实例常为 0 → 不再按字段找 installer，改走 **`RoomSceneInstaller.Initialize` 前缀注入**（`init_hook=ok`）+ config 路线（`ConfigHook.LastConfig` → `restore_src=config`）。
- **Config 路线关键数据**：`RoomSceneConfig.RoomData`（4.1.2 `set_RoomData` 0xD6F840 / Off 0xD6DE40）；`RoomSceneVariables` 的 `b__2` 时 setter 还没绑定（`var_unknown`），不能只写它；`RoomEditSceneInstaller` setter@0x80；`LoadRoomEditSceneAsync` 0xEC02F0 / Off 0xEBE8F0（6 参）。
- **进编辑就绪判据**：按 `placed / edit_handlers / edit_ud` 判断，不用固定 unlock 计时；`ready_hold` 硬停、push 失败立即卸编辑。
- **退出链**：`edit_close_detect` → `exit_wait remain=1 handlers=6 placed=6` → `exit_to_origin=ok slot=24 placed=6 handlers=6 sha_same=1`（C42，12-04 15:35）。**C48 装机后 17:59 coreclr 崩溃**；之后 C 系列在 B2clean 继续。
- **移动角色闪退**：`RestoreEditItems` 的 native 回退是 fire-and-forget 的 `RestoreAsync`（UniTask 丢弃）→ `UnobservedTaskException` + `IndexOutOfRangeException` + DOTween NRE；C43 直接删掉 native 回退（`managed_fail native=skipped`）。
- **保存 P0**：用户点保存后游戏备份文件已生成（8,144 B），但正式 `RoomSaveDataV2_24.bin` 仍是 7,664 B（`save_async=0`、`blocked_n=0`、`intent=-`）。**"备份文件出现"≠"保存成功"**；C35/C36 补 `save_intent/save_req/save_pass/save_readback` 取证。
- **房间列表缓存（12-07 实锤）**：`GetSlots` 只在 `Init` 扫目录，`LoadAll` 用启动时 `_datas`；运行时新写槽 29 游戏根本看不到，走 `CreateDefaultRoom` 并回写覆盖（4,048 B / 5 件）。这否定了"每次扫目录"的推断。
- **换房 / 角色编辑（注入态下）**：官方换房必须先回 Home；房内 `MoveToRoomRequest` 被 `_alreadyRoomSceneHandler@0x160` 吃成 noop；`MoveToResetRoomRequest` 会进 `S_SelectRoomStyleScene` 软锁（按钮无响应）；回 Home 的可行路线是 `MoveToTitleRequest`（HomeSeq）/ ResetRoomRequest channel；`RoomSceneSequence` 的 handler `Unload` 不卸载（见上）。
- **确认框**：是 `S_DialogScene`（叠加场景，非独立场景），两个按钮 `P_DialogButtonObject(Clone)`，`CloseRoomEditConfirmSceneConfig` 走 OnAccept/OnCancel TCS；**确认链不会置位 onCloseTask**，检测应用「`S_RoomEditScene` unloaded」。
- **12-09 `结论总表_20261209.md`（阶段 B 的最终定论，必读）**：
  - **唯一可行路线 A1 = "不换场景、只换数据"**：Home 选房 → arm → 点房卡进房一次 → config 层注入房主 URD → 官方编辑 UI → 只同步 delta。
  - **四条"重新加载房间"的路线全部死过**：换槽（C50）、Restore 热替换（C42–C48）、官方换房（C49）、清 `0x160` 重载。新场景（D）11–15 人日且失去原生 DI/UI。
  - **卸载**：`IRoomSceneHandler.Unload()` 只置 `[this+0x4E9]=1`（4.1.2 RVA 0x65A83F0）不卸场景；`RoomSceneSequence` 不持有 `ICurrentSceneUnLoader`；合法只有 V1 不卸（主）/ V2 置标志等场景消失 / V3 回标题。**禁止**：`ICurrentSceneUnLoader.UnloadAsync` 裸卸、`MoveToResetRoomRequest`、清 `0x160`、房内 push `MoveToRoomRequest`。卸载必须保住：select 写回内存变量、URD 快照留内存不还原、保存锁先释放。V3 回标题会清 select（实测 `select=-1 + cells=0`）。
  - **K1–K10 明确否定**（见 §4 表 #1–#10）：换槽/运行期造槽、清 `0x160`、房内 push `MoveToRoomRequest`、`ICurrentSceneUnLoader.UnloadAsync` 裸卸、`MoveToResetRoomRequest` 当离房、`LoadRoomObjectAsync` 换房（双底模）、`RestoreAsync` 当替换（只增不删）、`RewriteBaseId` 改底模保平安（base16 房丢 29% 摆位）、房里 arm（必须 Home）、`select=-1` 时无限重试 enter。
  - **进场叠场景（C 系列 12-09 实测）**：一次进场叠出 **4 个 `S_RoomScene`**、`installer total=4`、`handlers 11→22`；根因 = `p26_enter` 每 130ms push + `SceneLoader` 不按 key 去重 + 成功判据只看 active；成功后队列剩余请求仍被消费。600 次/策略模拟：现状 4.06 场景/100% 重复；单发 9.7% 失败；**C 策略（一次 + 3s 无加载确认 + ≤3 次）1.00/0%**；固定冷却在大房 54.5% 叠 2 层。成功判据必须加数量：`IsSceneLoaded && S_RoomScene 计数==1 && installer_instances==1 && placed>=0`；多余场景按 handle 卸；`p26_exit_own` 同样毛病；**`arm` 硬性要求 `S_HomeScene`**（房里加入必被拒）。
  - **数据/底模/家具树**：单件 369.5 B（placements 70.7% / customs 26.4%）；674 件 = 246,793 B / 23 片，1,249 件 = 422,011 B / 39 片；delta：MOVE 151 B / ADD 197 B / DEL 84 B / CUSTOM 324 B；`PlacedPosition` 13,715 件 null=0；URD 没有 roomId（在包装层）；zone id 跨底模共用；27 房只有 8 种底模（slot 24 = base 10）。**跨底模"大套小"必炸**（23→10 出界 29.1%、18→10 74.7%、18→2 80.2%），同底模恒 0% → 预检：0 ok / ≤5% warn / >5% reject。家具树最大深度 37；**存档顺序不是拓扑序**（23 有 49/674 子先于父）→ 必须按深度排序；子角色最多 8 要清空；DLC 缺件（0/5）逐件跳过；`IsRoomItemLitList` 兜底全亮。
  - **编辑/保存**：官方编辑 UI 只吃 `CurrentUserRoomData` + `CurrentPlacedRoomObjects`；`PlacedRoomItemCommandFactory.CreatePlaceCommand/CreateMoveCommand/CreateDeleteCommand` 走官方自动一致；`RoomItemPlaceableValidator` 只校验数量不校验归属（客人可动房主家具）；`RestoreAsync` 只增不删（先 `DeleteAll` 再 Restore）；`DeleteAll` 删除非瞬时（1–2 帧）；**同场景换数据禁止 `LoadRoomObjectAsync`（会再实例化一个 base prefab）**；客人保存要三处一起拦（`RepoSavePatch + SaveBlockPatch + IRoomSaver.SaveRoomAsync`）；退出用同一套 API 反向还原（27 槽 SHA 未变）；`p20_restore_urd err=not_in_room` 会让 `_urdPending=1` 永久挂起 → 保存锁永远不放。
  - **工具/口径**：收包 CRC 与 mod 对齐（slot 25 = f74ee961 一致）；PS 5.1 `ConvertFrom-Json` 大小写不敏感（存档 `OfficialMultiRoomTagIds[]` 同时有 `Value`/`value` 81 处 → 要 `-creplace '"value":'`）；UTF-8 无 BOM 的 `.ps1` 带中文注释在 PS 5.1 可能解析失败（加 BOM 或英文注释）；自检计数用 `"RoomPlaceZoneId"` 而不是 `"RoomItemPlacementId"`（后者多算 customs/avatar）；**handler 基线 = items + 4**（7/11、39/43）。27 个槽全部被占，没有空槽 → "临时槽"天然要动别人的房；多账号且 select mtime 相同 → `dir_ambiguous` 必须中止。
- **C50.2（`008B1F86`，12-06）** 之后进入 d1 起的 V1 大迭代（12-09 ~ 12-15）。

### 1.3 阶段 C：V1（d1 ~ d280）——单文件、多通道时代

- **协议面**：`P4` 12 段（move）/ 15 段（add/del/upd）文本协议（验证 15 段最长 189 < 200）；`RT2S` 状态 set；`RT2H/RT2Q/RT2M` 摘要对账；`RT2C` 自定义材质文本流；`RT2_ACK`；`SnapP2P` 的 `RP1/RP2` 分片快照 + HELLO + 重发 + CRC。后来 `HELLO|...|sha=` 握手校验构建 MVID。
- **d51–d60（12-10）**：
  - **`RoomItemId` 只有 `ctor(int)`，没有 `ctor(string)`**：`SetIdField(pl,"RoomItemId","...")` 必失败 → `err=build`；要么 int ctor，要么按原生 int 字段写。
  - **`op=x` 是硬编码日志文案，不是解析错位**：`ApplySingleDel/Add` 开头 `ItemsNow()==-1` 时打的 `p4_apply op=x ... err=no_count` 里的 `op=x` 是写死的字符串。别被日志骗去改 15 段解析。
  - **`HostUrd` 指向对象列表 null** → `d51_gap field=list type=null` → `items_now fail urd=list_null dict=list_null`。
  - **自测包掩盖真问题**：`TEST0001` 在 `NeedPeerToken` 时被当 peerToken 放行；真实会话 HELLO 后被 `TokOk` 拒。
- **d245–d260（12-11~12-15）多轮"复核问题清单"**：协议字段、位置/旋转写入、父子挂接、删除级联、自定义材质、保存保护、摘要对账——大量问题单与数据核对（详见 §2、§4、§5.1）。
- **原生硬事实（d280 修复依据）**：`RoomItemObjectHandler.UpdateRotation(float)` 内部虚调 `<Clone>$`（vtable slot 8）克隆出一份新 data 写回 `handler+0xC8` → **每次调用都让 handler 数据脱离 URD 元素**；无参 `UpdateRotation()` 才直接读 `[data+0x38]`。d280 统一「URD 数据 + `SetUserRoomItemPlacementData`（relink，纯写 0xC8）+ 无参 `UpdateRotation()`」（X1/X2）。
- **d280（`709F5D8B5625`，824,320 B）24 项修复**：X1–X24（见 §6 编年），离线模拟 15/15 PASS，**但没覆盖 `SnapP2P` 解析器**——d281 真机第一秒就被一个缺的大括号打脸。
- **d281–d283（12-16 凌晨）**：真机三连——`SnapP2P.cs` 缺大括号把快照头当 HELLO；`PlacedPosition` 原生偏移错 4 字节（interop `Nullable<Vector3>` 构造左移）；父子挂接/删除残影/主机权威坐标。**d283 真机 `ghost_sweep` 删了 8 个真家具 + 双通道坐标互相覆盖 + 53/26/14 数据分裂** → 决定推倒重写 V2。

### 1.4 阶段 D：V2（d284 ~ d318）——共享房间文档架构

（见下文 §2、§3、§4、§5、§6 中所有 d284–d318 条目。）

---

## 2. 已证伪 / 被推翻的结论（别再引用）

### 2.1 早期（T / C 系列）

| 曾经的结论 | 真相 |
|---|---|
| "可以借原生多人房（S_RoomMultiScene）一起进编辑装修" | `RoomMultiSceneSequence` 没有 `IRoomEditSceneLoader`、没有 `MoveRoomEditRequest` consumer；只有单人 `RoomSceneSequence` 装配了编辑入口（T-107） |
| "运行时往 SaveData 目录放/写一个房间槽，游戏就能看到" | `GetSlots` 只在 `Init` 扫一次，`LoadAll` 用启动 `_datas`；新槽不可见，会被 `CreateDefaultRoom` 回写覆盖（12-07 实锤，K1） |
| "清 `0x160` / 房内 push `MoveToRoomRequest` 能换房" | `already_room=1` 短路（noop）或重载不卸旧场景 → installer×2/3 → 黑屏（K2/K3） |
| "`MoveToResetRoomRequest` 就是退出房间" | 它是「部屋移動」，进 `S_SelectRoomStyleScene` → foreign tick 冻结软锁（K5） |
| "`LoadRoomObjectAsync` 可以直接换房数据" | 会再实例化一个 base prefab → 双底模（K6） |
| "用 `RestoreAsync` 做替换" | 只增不删，必须先 `DeleteAll`（K7） |
| "改 `RewriteBaseId` 到 slot24 的底模最稳" | base16 房间直接丢 29% 摆位（K8）；跨底模"大套小"必炸（18→2 出界 80.2%） |
| "在房里点加入/arm 也行" | `arm` 硬性要求 `S_HomeScene`，房里必被拒（`p20_arm skip reason=not_home`，K9） |
| "`handler.Unload` 说 reload_unload=ok 就是卸掉了" | 只置标志位；必须 `SceneManager.UnloadSceneAsync` 等 `!isLoaded`（T-228） |
| "存档顺序就是父子顺序" | 存档不是拓扑序（23 有 49/674 子先于父），必须按深度排序 |
| "所有房间底模通用，随便套" | 同底模 0% 出界，但"大套小" 29.1%~80.2%；必须逐房预检（0 ok / ≤5% warn / >5% reject） |
| "`RestoreEditItems` 失败可以调 native 兜底 / 保存时备份文件在就没问题" | native 兜底 fire-and-forget → Unobserved/IndexOutOfRange/AV；备份出现≠正式档写入（见下） |
| `RoomSceneSequence` 的 `IRoomSceneHandler.Unload()` 能卸载旧场景（`reload_unload=ok`） | 反汇编只有 `[rcx+0x4e9]=1` 置标志，不卸任何场景；必须 `SceneManager.UnloadSceneAsync` 等 `!isLoaded` |
| 注入后房内直接发 `MoveToRoomRequest` 能换房 | `_alreadyRoomSceneHandler@0x160` 把它变 noop |
| `MoveToResetRoomRequest` 可以当"离房" | 会进入 `S_SelectRoomStyleScene` 软锁（按钮无响应） |
| 游戏每次都会重新扫 SaveData 目录 | `GetSlots` 只在 `Init` 扫，`LoadAll` 用启动 `_datas`；运行时新写的槽看不到，会被 `CreateDefaultRoom` 回写覆盖 |
| 点保存后备份文件出现 = 保存成功 | 备份有了但正式档没变（`save_async=0` / `intent=-`），要 `save_readback` |
| `RestoreEditItems` 失败可以调 native 兜底 | fire-and-forget `RestoreAsync` → UnobservedTaskException / IndexOutOfRange / AV（C43 删） |
| `RoomSceneVariables` 写一次就行 | `b__2` 时 setter 未绑定（`var_unknown`），要写 `Config.RoomData` |
| `HomeSceneSequence` 总能拿到 | 拿不到 = Home 未常驻（HomeSeq 的 StartSequence 才 arm 等待窗口） |
| `RoomItemId` 和 PlacementId 一样用字符串构造 | `RoomItemId` 只有 `ctor(int Id)` |
| `p4_apply op=x` 说明解析错位 | `op=x` 是硬编码文案，真因是 `ItemsNow()==-1`（`err=no_count`） |
| 自测 `TEST0001` 能进 Apply 就代表真实链路能通 | `NeedPeerToken` 把 TEST0001 当 peerToken 放行；真实会话被 `TokOk` 拒 |
| 原生已装配后 mod 再 Restore 一次更保险 | 674→719 叠加；必须"原生已装且数量一致就跳过" |

### 2.2 V1（d245–d283）

| 曾经的结论 | 真相 |
|---|---|
| 12 段补 `UpdateRotation` 修好了 R1 | guard 在 12 段解析前就 return，改的是死代码；d261 放行 12 段后才生效 |
| 15 段 move 会先写 data rot | 15 段只写 `PlacedPosition`，从不写 `PlacedRotation` |
| `UpdateParentPlacementId + UpdatePosition` = 真重挂 | `UpdatePosition` 只 `set_localPosition`（含 VerticalOffset）；真挂父级要 `SetParentAsync` |
| `UpdateRotation(float)` 写角度没问题 | 它内部克隆新 data 并替换 `handler+0xC8`，handler 数据脱离 URD → 移动/保存/删除都对不上；要用 URD 数据 + relink + 无参 `UpdateRotation()` |
| 把子件挂到父 handler 根节点就行 | 根节点相对坐标把子件甩到地面（"强制地面"）；要用父 handler 的 `GetRoomItemParentTransform(zone)` 锚点 |
| 根件也用 `handler.GetRoomItemParentTransform` | 那是该家具的子件挂点；根件用 `RoomObjectInfo.GetRoomItemParentTransform(zone)` |
| 把 `transform.localPosition` 当 `PlacedPosition` 用 | VOffset≠0 的件每次漂移一个 VOffset（真实存档 101/13296），形成回显环 |
| `if (rot != 0)` 才调 `UpdateRotation` | 转回 0° 时视觉不回退，watcher 把旧角度发回去 |
| 收到 HELLO 就重发头像 + 快照没问题 | 单条 reliable channel 被 295 帧 / 176KB 打爆，两端冻结约 2 分钟 |
| 快照解析自测过就没事 | `SnapP2P.SelfTest` 时跳过整个非测试解析（`if (!_selfTest && n>4)`），缺的大括号自测抓不到 |
| mod 自己实现 Ctrl+Z 撤回"更快" | 与游戏原生撤回同时触发：UndoTask 与反向 op 交错、原点幽灵、重复 handler、点选坏 |
| 场景扫描能清幽灵 | `ghost_sweep` 把玩家真家具删了（d283） |

### 2.3 V2（d284–d318）

| 曾经的结论 | 真相 |
|---|---|
| d284 初版 "子件挂父 handler 根节点即可" | 见上；必须挂父件的 zone 锚点 |
| "撤回后等 10s 游戏自己会恢复 handler" | 游戏 restorer 会卡死无 handler；2.5s 窗后要 mod 自己补建视觉，且不能假写 `_rendered` |
| "跳过原 `UndoAsync` 让它别动" | 它返回 `UniTask`，前缀返回 false → il2cpp 调用方拿到零值 → NRE 闪退（d309） |
| "用 rIdx 相等就能判断撤回完成" | 撤回后新放一件把 rIdx 顶回同值 → 真撤回被误吞；要签名 + 效果计数器（d307/d308） |
| "保存按钮看有没有改动" | 4.1.2 保存 interactable = `CanRoomEditUndo` = `RoomEditCommandHistory.CanUndo()`（`_currentUndoIndex.HasValue`）；远程 op 不进游戏命令历史 |
| "运行时 InputField 收不到键，那就一直喂键" | 原生通道恢复后 Ctrl+V 贴两遍（28 字双份，d295）；必须 wait-and-see |
| "`GetType().Name` 能按白名单过滤组件" | IL2CPP 包装体类型名不匹配，把 Button/TMP 全删了（d285d） |
| "`transform as RectTransform` 没问题" | IL2CPP interop 下返回 null（d285p） |
| "编辑场景就是 GetActiveScene()==S_RoomEditScene" | 叠加场景，active 仍是 S_RoomScene（d285c） |
| "host 在编辑里点面板关闭房间清 dirty 没关系" | `link_end` 清掉 `HostRemoteDirty` 会让"仅客人改过"时保存按钮又变灰（d317） |
| "写死 `D:\gogh_backup` 没事" | 没 D 盘的玩家 `PreinjectBackup` 建目录抛异常 → 客人无法进房（d317，发布阻断级） |
| "lobby 人数 = 会话活性" | lobby 成员视图会失真但 P2P 活着 → 把活会话拆掉（d316） |
| "一个 HUD 按钮隐藏原生控件就行" | 克隆按钮不可见 / 原生绑定被破坏（d311/d312） |
| "旧 d280 仓库 README 描述的就是当前代码" | 旧仓库已被 V2 替换，旧描述/路径都过期 |

---

## 3. 游戏侧硬事实（4.1.2；dump.cs + GameAssembly.dll 反汇编 + 实机日志）

### 3.1 存档 / 选择文件 / 房间列表

- `RoomSaveDataV2_<slot>.bin`：单行 JSON；格式 `salt16 + iv16 + AES-128-CBC/PKCS7`，PBKDF2-SHA1(1000) 派生 16B key；密码 `PASSWORD_NOT_IN_USE_<slot>`；**无 MAC**。
- `CurrentSelectUserRoomId.bin`：同加密格式，48B；明文 `01 01 <i32 roomId LE>`；只表示"上次选中"，不等于当前房。
- 房间列表/存档数据**启动时缓存**：`GetSlots` 只在 `Init` 扫目录，`LoadAll` 用启动 `_datas`；运行时新写槽不被看到，游戏可能走 `CreateDefaultRoom` 并回写覆盖。
- 真实存档统计：27 个房间 13,296 件（d261 时代）/ 13,136 件（d280 抽样）；父子 79.75%~80.79%（最大深度 37）；VOffset 非空 101~103；RotationSpeed 27；Scale 0~47；Rotation 单位度（存在 <0 与 >360）；最大房 1,249 件、custom 最多 453。
- `UserRoomItemPlacementData` 原生布局：`id@0x10`、`parent@0x18`、`zone@0x20`、`PlacedPosition@0x28`（`Nullable<Vector3>`：hasValue@0x28 / x@0x2C / y@0x30 / z@0x34）、`PlacedRotation@0x38`（float 度）、`RoomItemId@0x40`、`VerticalOffset@0x48`（hasValue@0x48, float@0x4C）、`RotationSpeed@0x50`、`Scale@0x58`。
  - interop 的 `Nullable<T>` 读写会错位 → **一律原生偏移读写**（d282 教训）。

### 3.2 场景 / 进房 / 注入

- `S_RoomEditScene` 是**叠加场景**：`SceneManager.GetActiveScene()` 仍是 `S_RoomScene`；判断"在编辑场景"要看 `S_RoomEditScene` 是否已加载。
- `RoomSceneSequence.IRoomSceneHandler.Unload()` 只置标志位 `[rcx+0x4e9]=1`，**不卸载场景**；卸载必须 `SceneManager.UnloadSceneAsync(oldHandle)` 并等 `!isLoaded`。
- `S_DialogScene` 也是叠加场景（确认框）；两按钮 `P_DialogButtonObject(Clone)`；`CloseRoomEditConfirmSceneConfig` 走 OnAccept/OnCancel TCS；确认链不置位 onCloseTask。
- `RoomSceneInstaller / RoomSceneSequence` 在 4.1.2 搬到 Il2CppInstaller / SequenceAssembly，运行时实例常为 0 → 用 `Initialize` 前缀注入。
- `RoomSceneConfig.RoomData`（4.1.2 `set_RoomData` 0xD6F840 / Off 0xD6DE40）；`RoomSceneVariables.CurrentUserRoomData`（getter RVA 0x127ECD0）；`RoomSceneVariables` 的 b__2 时 setter 未绑定（`var_unknown`）。
- `RoomEditSceneInstaller` setter@0x80；`LoadRoomEditSceneAsync` 0xEC02F0 / Off 0xEBE8F0（6 参）。
- `RoomSceneSequence` 结构：壳 + 请求循环；呈现 = ViewingSeq，编辑 = RoomEditSeq；state=Default 才可编辑；房内无返回大厅，唯一回主界面 = 设置 → `MoveToTitleRequest` → HomeSeq。
- 换房：官方换房必须先回 Home；`MoveToRoomRequest` 的 pusher 在 `SceneInstaller._moveToRoomRequestPusher@0xB0`（及 `MoveToRoomMultiProcessProvider.MoveToRoomRequestPusher@0x120`）；房内直接发会被 `_alreadyRoomSceneHandler@0x160` noop；`MoveToResetRoomRequest` 会进 `S_SelectRoomStyleScene` 软锁。
- 进房两条路线：**槽位注入**（写临时槽 + select 文件 + 请求切换）与 **ConfigHook 路线**（`LastConfig` + `restore_src=config`）；V2 沿用后者/临时槽注入层，已做 `P20` 注入（`ArmBytes → ArmPendingNow/TryConfigArm → 自动进编辑`）。
- 客人必须先在自己房间 `S_RoomScene`（非编辑、非主界面、非选房）执行加入；编辑场景 `ArmBytes` 直接拒绝（`p20_arm skip reason=not_home`）。

### 3.3 家具对象 / 原生操作

- `RoomItemObjectHandler`：`_userRoomItemPlacementData@0xC8`、`_parentPlaceZoneObjectInfo@0xD8`、`UserCustomRoomItemData@0xA0`、`_isDragging@0x99`；全 private，反射要 `Instance|Public|NonPublic`。
- `UpdatePosition()`：只 `set_localPosition(PlacedPosition + (0, VerticalOffset, 0))`；不挂父级。
- `UpdateRotation()`（无参）：只改 `transform.localRotation`，不写 data；非拖拽分支 = `LookRotation(up, up) * (Euler(90,0,0) * Euler(0, PlacedRotation, 0))`；基旋转取自 `_isDragging`/`_parentPlaceZoneObjectInfo`；`Invoke` 静默吞异常。
- `UpdateRotation(float)`：内部 `<Clone>$` 克隆新 data 并写回 `handler+0xC8` → **让 handler 数据脱离 URD 元素**；d280 起改用 URD 数据 + `SetUserRoomItemPlacementData` RVA 0xDBE110（relink，纯写 0xC8）+ 无参 `UpdateRotation()`。
- 真正挂父级 = `SetParentAsync(Transform, CancellationToken)`（UniTask）：`SetParentApplyingScale` → `UpdatePosition` → `SetActive(true)` → `await NextFrame` → `UpdateRotation` → `SetActive(true)`；`parent==null` 会 `Debug.LogError` 不走挂接。
- `ApplyScale` 0x11F0D90（按 `data+0x58`）；`SetRotationSpeed` 0x11F4820（写 `data+0x50`）；`SetParentPlaceZone` 0x11F42A0（写 `handler+0xD8` + UpdateRotation）；`GetRoomItemParentTransform`(handler) 0x11F26E0 → `CreateParentTransformIfNecessary` 0x125B400。
- `RoomObjectInfo.GetRoomItemParentTransform(zone)`（RVA 0x12E0E00）才是房间级/父级 zone 锚点；`ParentPlaceZoneObjectInfo.PlaceZoneType` 在 `+0xD8→+0x30`（回退读）。
- `RoomItemObjectRestorer.RestoreAsync` 会把传入 placement `List.Add` 进实时 `URD+0x18` 列表 → 与 mod 自己同步 `ListAdd` 撞成重复条目 → 必须去重（first-wins）。
- `PlacedRoomItemDeleter.Delete`：按 id 在 URD 找 data，找到才从 list/custom/计数移除；**无子件级联**（级联由 `CreateDeleteCommand` 收集子孙）。
- `RoomEditCommandHistory.UndoAsync/RedoAsync` 返回 `UniTask`，只在 await UndoTask 完成后才减 index，**不可重入**；快速连按 → 同一 UndoTask 重入死锁 → 请求循环停摆（点不了/移不动/放不了）。
  - 移动命令顶部是 display class `<>c__DisplayClass18_0`（`CreateMoveCommand → CreateDraftRoomItemAsync`）；`beforeMove` 需要 `Retype(UserRoomItemPlacementData)` 读。
  - 保存按钮 interactable = `CanRoomEditUndo` 的 `CanUndo()`（`_currentUndoIndex.HasValue`）；远程 op 不进命令历史。
- `DOTween.KillAll(false, null)` = `TweenManager.DespawnAll()`：despawn **整个游戏当前所有 tween**（不回调），IL2CPP 下还可能 NRE。绝不再调。
- `RoomUIVisibleObserver`：无拖拽 && state!=RoomItemRotation && !IsModalWindowShown && CurrentRoomUIVisibleFlag → 驱动保存/取消按钮 `CommonButtonBehaviour.SetInteractable`；家具点选走 `RoomRaycastManagerObjectView`（`IsPointerOverUi` + tap UniTask 循环）。
- 原生联机头像 prefab `P_RoomMultiUserIcon`（40×40）：`BGImage`(Mask)+`IconImage`/`DummyImage`(RawImage)；本地头像 `AvatarSlotThumbnailImage\{slot}_at.png`（slot 来自 `CurrentAvatarCustomsSlotData.bin`，密码 `Cjzhc!...`，明文 `01 <i32 SlotId>`）；运行时 Texture2D/Sprite 要 `HideFlags.HideAndDontSave`。
- 右侧菜单 `Layout_Room`：VLG spacing=5 / padding.top=14 / 原高 212；加 56 高入口 → 212→273 并把背景 `Sidebar_BG` 设 `Sliced + ppuMult=3.0`（border 上下 120.75）。
- `RoomSceneVariables.CurrentUserRoomData` / `PlacedRoomObjects` 字典等引用要在场景切换后清缓存（d284h）。

### 3.4 版本与偏移（每次游戏更新都要复核）

- `RVA − Offset` 每版会变：4.0.2 = 0x1000；4.1.0 = 0x1800；4.1.1 = 0x1000；**4.1.2 = 0x1A00**。引用任何 RVA 前先确认该 dump 的版本与差值；旧 RVA 全部"待核"。
- 4.0.2 之后 dump 工具要支持 metadata v39（`Il2CppDumperEx`）；4.1.0 的 dump.cs 是 `RVA / Offset / VA` 三列（旧两列正则会静默解析错）。
- 4.1.0 起 `UserRoomItemPlacementData` 新增 `Scale@0x58`，ctor 8→9 参；按旧布局硬读会错位。

---

## 4. 堵死的路 / 被否决的方案（别再来一遍）

### 4.1 早期（T / C 系列）与 V1

| # | 试过的路 | 为什么堵死 | 现在 / 正确做法 |
|---|---|---|---|
| 1 | 调 `RoomSceneSequence.IRoomSceneHandler.Unload()` 卸场景 | 只置标志位 `0x4e9=1`，不卸载 → 双场景叠加 | `SceneManager.UnloadSceneAsync(oldHandle)` 等 `!isLoaded` 再 load（T-228） |
| 2 | 在房内直接 `MoveToRoomRequest` / 清 `0x160` 硬 push 换房 | `_alreadyRoomSceneHandler@0x160` noop；硬 push 引发 push 风暴/双场景 | 官方换房必须先回 Home（`MoveToTitleRequest`/ResetRoom 通道）；注入态换房/角色编辑需 foreign 白名单暂停 |
| 3 | `MoveToResetRoomRequest` 当"离房" | 进 `S_SelectRoomStyleScene` 软锁 | 走游戏自己的关闭编辑流程 + `S_RoomEditScene unloaded` 检测 |
| 4 | 自己用 `SceneManager` 建/卸 `S_RoomScene` 当换房 | 地图融合、选槽场景软锁、EventSystem/ModalEffectManager 泄漏 | 只用官方请求链；确认框/对话框用 `ClickDialogAccept` |
| 5 | 在消费方对象上 `Invoke(IRequestPusher<T>.PushRequest)` | 显式接口实现，反射找不到/`TargetException` | 拿真正实现接口的实例（`SceneInstaller._moveToRoomRequestPusher@0xB0`）或容器 Resolve |
| 6 | 只写 `CurrentSelectUserRoomId.bin` 就切房 | 游戏内存里另有状态，不认 | select 文件 + 请求链 + 读回校验 |
| 7 | 运行时新写一个房间槽让游戏加载 | 启动时缓存了 `_datas`，新槽看不到，还会 `CreateDefaultRoom` 回写覆盖 | 不依赖新槽；走 config 路线（`ConfigHook.LastConfig`）；真要槽位必须处理缓存/重启 |
| 8 | 原生已装配后再 `RestoreAsync` 一遍 | 674→719 叠加 | `handlers>0 && count==config_count` 就跳过；3s 后仍 0 才兜底 |
| 9 | `Resources.FindObjectsOfTypeAll(...).First()` 取 installer / vars | 多个 installer 时读到旧的（placed 恒 674） | 按 active scene / 当前 installer 读 |
| 10 | `RestoreEditItems` 失败时调 native 兜底 | fire-and-forget UniTask → UnobservedTaskException / IndexOutOfRange / AV | 删 native 回退（C43），失败走 managed 重试 |
| 11 | 把快照写进槽 24 / 覆盖已有槽 | 会弄坏玩家存档（禁令） | 只写新建临时槽或 config；客人零写盘、`PreinjectBackup` |
| 12 | 写 `RoomSceneVariables` 代替 config（b__2 时） | setter 未绑定（`var_unknown`） | 写 `Config.RoomData`（`ConfigHook.LastConfig`） |
| 13 | 把 `handler.Unload` 的 `reload_unload=ok` 当卸载成功 | 只是日志假象 | 以 `SceneManager` 场景状态为准 |
| 14 | `UpdateRotation(float)` 改角度 | 克隆新 data 替换 `handler+0xC8`，URD 断链 | URD 原生写 + `SetUserRoomItemPlacementData` relink + 无参 `UpdateRotation()` |
| 15 | 用 `transform.localPosition` 回写 `PlacedPosition` | VOffset/父局部坐标 → 漂移回显环 | 只读写 URD 的 data 坐标 |
| 16 | 用 `RoomItemId` 的 `ctor(string)` 构造 | 只有 `ctor(int Id)` | int ctor / 原生 int 字段写 |
| 17 | 被 `p4_apply op=x ... err=no_count` 当成解析错位去改协议 | `op=x` 是硬编码日志文案 | 看 `err=` 后面的真原因 |
| 18 | 自测 `TEST0001` 绕过鉴权 | `NeedPeerToken` 把 TEST0001 当 peerToken，真会话被拒 | 自测走真实 token/握手路径，或至少覆盖 parser |
| 19 | 摘要对账 + 状态 set + 双通道并行（V1） | 多条写通道互相覆盖（坐标/旋转来回跳），状态分裂 53/26/14 | V2：单通道 RoomDocument + 主机唯一写者 + rev/PATCH |
| 20 | 全场景扫描按"读不到 id"删物体（ghost_sweep） | 误删真家具（d283） | 文档 + 显式补丁；删除只走官方 deleter + 精确 id 捕获 GO |
| 21 | mod 自建 Ctrl+Z 撤回（热键/反向 op） | 与原生撤回同时触发，UndoTask 与反向 op 交错 → 原点幽灵、重复 handler、点选坏 | 停用 mod 撤回；用原生撤回，watcher 捕获 URD 变化同步（d284f） |
| 22 | 用 `Resources.FindObjectsOfTypeAll` 找纯 C# 服务（如 `AppQuitProcessInterceptor`、`IRequestPusher`） | 它只能找 Unity 对象，纯 C# 类一枚都抓不到 | 反射走 `ProjectContext/SceneContext` 容器 Resolve |
| 23 | 偷玩场景后不还全局记账 | Additive 场景的 EventSystem 被禁不恢复；ModalEffectManager handler 计数栈泄漏；RequestForceHideAsync NRE 把信号量永久占死；退出中断键泄漏导致"退出游戏"被静默挡掉 | 只在自己借用时动；用官方关闭序列；释放信号量 Rescue；Zenject 清 `IAppQuitProcessInterruptor` |
| 24 | 把 `MelonPreferences.cfg` 手改成裸值（`Hotkey = F11`） | `TomlInvalidValueException` → 整份 cfg 加载失败 → 所有 mod 回默认，像"代码没生效" | 字符串带引号；优先 mod 自建条目；先查 `Error while Loading Preferences` |
| 25 | 对返回 `UniTask` 等自定义值类型的 async 方法打 Harmony patch | AccessViolationException（trampoline 被破坏，且潜伏） | 不 patch；改表现层/盖层；用日志/轮询 |
| 26 | patch `JoinRoomAsync / JoinLobbyAsync`、手写 native 指针偏移读 | 三次 AV；不可修，只能重启 | 永久禁令；只走公共 getter/反射/Field |
| 27 | 把编译器 lambda 当 hook 点（`<StartLifeCycle>b__13_1`） | IL2CPP 可能内联，patch 后零命中 | 不换第三个点，直接判不可行；hook 后必须有命中计数 |
| 28 | 克隆原生输入框当显示用 | 原生输入框在本作"打字能收到但文字画不出来"，或显示两遍 | 原生只当输入后端（聚焦/收键/取 text），显示用自制 TMP；每帧压住原生文字/占位 |
| 29 | 给组件类型白名单按 `GetType().Name` 过滤 | IL2CPP 包装体名字是基类名/不一致，全被误删 | 按 `GetComponent(Il2CppType.From(t))` 或 il2cpp class name 自省 |
| 30 | `Il2CppType.From` 后直接 `GetComponent(Il2CppType)` | 类型未预热时恒 null（本机装 UnityExplorer 会掩盖） | 先 `Resources.FindObjectsOfTypeAll(Il2CppType.From(t))` 预热 + 查找表 + `Retype`，`GetComponent` 只作兜底 |
| 31 | 一次性 `_tried` 标志 | 第一次没拿到就永远不再试 | `if (got != null) return;`（真拿到才停手） |
| 32 | `FindObjectsOfTypeAll` 每帧调用 / 无节流 | 166–201ms/次；曾每帧全场景扫描把帧率拖死 | 缓存/节流/active-only；诊断日志不进每帧路径 |

#### 4.1.1 `结论总表_20261209` 的 K1–K10（阶段 B 末"明确否定、不要再做"）

| # | 做法 | 死因 |
|---|---|---|
| K1 | 换槽注入 / 运行期造槽 | repository 启动 `Init` 一次性读入 `_datas`，运行期新建槽游戏看不见（会被 `CreateDefaultRoom` 回写覆盖） |
| K2 | 清 `_alreadyRoomSceneHandler@0x160` | 重载不卸旧场景 → installer×2/3 → Zenject 多绑定 → 黑屏 |
| K3 | 房内 push `MoveToRoomRequest` | `already_room=1` 短路，`ok=1` 但 handle 不变（noop） |
| K4 | `ICurrentSceneUnLoader.UnloadAsync` 裸卸 | 序列被腰斩 → `vars_missing_all`、`select=-1` |
| K5 | `MoveToResetRoomRequest` 当"退出房间" | 它是「部屋移動」→ 进风格场景 → foreign tick 冻结（软锁） |
| K6 | `LoadRoomObjectAsync` 换房 | 会再实例化一个 base prefab → 双底模 |
| K7 | 用 `RestoreAsync` 做"替换" | 只增不删（必须先 `DeleteAll`） |
| K8 | 改 `RewriteBaseId` 保平安 | 把房主房型改成 slot24 的 base10，base16 房间直接丢 29% 摆位 |
| K9 | 在房里 arm | `arm` 硬性要求 `S_HomeScene`（`P20.cs`），一定被拒 `p20_arm skip reason=not_home` |
| K10 | `select=-1` 时无限重试 enter | 永远不可能成功，只会刷屏 + 锁保存 |

**阶段 B 的四条"重新加载房间"路线（全部死过）**：换槽（C50）、Restore 热替换（C42–C48）、官方换房（C49）、清 `0x160` 重载。

### 4.2 V2（d284–d318）

| # | 试过的路 | 为什么堵死 | 现在 / 正确做法 |
|---|---|---|---|
| 33 | 客人底部克隆一个原生按钮做「离开」 | 克隆按钮 RectTransform 被模板根 anchor/pivot 覆盖、根/子激活分离 → 永远不显示（d311） | 原地复用原生取消按钮：隐藏保存、保留取消、每 0.15s 重绑 onClick 剥掉原生丢弃监听，文案「离开」（d312） |
| 34 | 收尾 `DOTween.KillAll(false, null)` 清 tween | 杀全游戏 tween → 保存/取消/选中全没反应（d289） | 绝不再调；保存点击路径也不调（d311） |
| 35 | `undo_trace` Harmony 钩 `RestoreAsync/InitRoomObjectAsync/Instantiate/LoadPrefabAsync` 默认开启 | 压在房间预览加载热路径 → 客人只出 5→10 个 handler、placed=0、卡「正在进入…」（d298） | 热路径钩子一律默认关闭，仅 `RPV2_UNDO_TRACE=1` 才装 |
| 36 | HELLO 每次都强制重发 20 帧头像 + 全量 SNAP | 13 秒 295 帧 / 176KB 塞进单条 reliable channel 0 → 两端冻结约 2 分钟（d286） | 头像按 hash 去重；SNAP 间隔去重；HELLO 退避；SNAP/ICON 低优先级最新覆盖队列（40ms 1 帧）；等快照不超时（d287） |
| 37 | 主机只看 Steam lobby 成员数，人掉了就当离开 | lobby 成员视图失真（host 看 1、guest 46s 后才看 0）但 P2P 还活着 → 拆掉活会话（d316） | 以 P2P 收包活性为准：`_peerRxAt` 按 peer 记时，8s 宽限（`member_left_keep`/`lobby_lost_keep`），静默 >8s 才驱逐 |
| 38 | 双通道（P4 move + RT2S set + digest） | 状态分裂、互相覆盖 | V2 单通道文档 + rev + PATCH |
| 39 | 客机乐观改本地文档 / 本地回滚 | 主机 rev 与本地不一致时不可收敛 | 客机不乐观改文档；pending → 等 PATCH；不连续触发 RESYNC/快照 |
| 40 | 每次收齐 SNAP 都重新 `ArmBytes` | 重复 SNAP 在转场中触发 `arm_block slot_empty` / `not_home` → 误报「接收房主房间数据失败」（d290） | `P3Link` 记 `_armedCrc`，重复 SNAP 直接 `p3_snap_dup ignored=1`；陈旧失败条在编辑就绪后自清 |
| 41 | 运行时 legacy `InputField` 指望游戏输入管线给键 | 收不到键盘事件（d292） | `Keyboard.current` 自己喂键 + 打开面板自动聚焦（d292/d293：不依赖 EventSystem 选中比较） |
| 42 | 喂键的同时不管原生通道 | 原生通道恢复后 Ctrl+V 贴两遍（28 字双份，d295） | wait-and-see：`onValueChanged` 探到非我方写入就停喂；同帧重复 trim；粘贴比对（d295/d296） |
| 43 | 子件挂到父 handler 根节点 / 根件用 `handler.GetRoomItemParentTransform` | 子件被甩到地面；根件挂到自己后代/自环 | 子件：父 handler 的 `GetRoomItemParentTransform(zone)`（无锚点退回 zone）；根件：`RoomObjectInfo.GetRoomItemParentTransform(zone)`；带环检查 |
| 44 | 绑定 friend URD 副本当实时 URD | 副本/旧对象不是游戏实际写入的列表 | 实时绑定优先：工厂 reader（`_currentUserRoomDataReader@0x10`）→ `RoomSceneVariables.CurrentUserRoomData` → friend 兜底；指针变了重绑 |
| 45 | 原生撤回恢复窗里抢先调 applier / 用墓碑清恢复件 | 与 restorer/initializer 并发（d284k）；墓碑把原生恢复当幽灵删掉（d284f） | 恢复窗内只 RefreshVisual；墓碑仅在确有在途创建时记、只清无 URD data 的孤儿 |
| 46 | 客人退出/取消编辑时把 discard 回滚当本地改动上报 | 游戏 discard 回滚（删本次新增/还原改动）被当"客人的删除/修改"发给主机 → 客人退出后他放的家具被删（d295） | `guest_dialog` 缓冲窗口：确认退出→丢弃；取消→冲刷；不能"2.2s 全丢"（会把正常删除吞成幽灵，d296） |
| 47 | 依赖"改完 10s 游戏会自己恢复 handler，否则放弃" | 游戏 restorer 卡死 → 永久无视觉且 `_rendered` 被假写（d297） | 2.5s 窗后 `pl!=null && h==null` 自己 `RestoreWorldAsync` 补建，不假写 `_rendered` |
| 48 | 空房加入/退出沿用 `>0` 件数条件 | 0 件房：`num9 > 0` 永不进编辑；`p26_exit_own` 的 `num29 > 0` 永远超时 → 状态残留 → 循环（d303/d307） | 空房合法：`>= 0`；`expect+4`；`placed=0,handlers=4`；退出条件接受 `placed>=0` |
| 49 | 在 mod 里留本地测试按钮/热键/离线测试 | 残留热键、调试开关混在发布代码里，清理两轮才干净（d284m/n/o） | 测试逻辑不进发布 mod；真需要就单独 mod |
| 50 | 把本地双开"让路"逻辑塞进联机 mod | 只有本机双开需要（伙伴毕业信 `S_ReadLetterScene` 卡死），污染发布代码（d285y/z） | 单独做 GuestYield mod；联机 mod 零改动 |
| 51 | 用 `D:\gogh_backup` 固定路径 | 无 D 盘玩家 `PreinjectBackup` 抛异常 → 返回 false → 客人无法进房（d317） | `SaveStore.BackupRoot()` = `%LocalLow%\RoomPreviewV2\backup`（回退 `%TEMP%\RoomPreviewV2_backup`） |
| 52 | `LocalApplicationData.Replace("Local","LocalLow")` | 用户名含 "Local" 时路径被改坏 | `LocalLowDir()`：取父目录 + `LocalLow`（兜底 `UserProfile\AppData\LocalLow`） |
| 53 | 扫描所有 `SteamCloudSynced\*\SaveData` 取第一个 | 同 Windows 多 Steam 账号会取错槽 | 优先 `SteamCloudSynced\<SelfId>\SaveData`（via=self），Steam 未就绪才回退旧扫描 |
| 54 | 用大厅成员数/`_syncPeer` 判定一切；`HasPeer` 在 host 走后不清 | 客机永不触发 watchdog；host 单人时 `syncPeer=self`，自己给自己发 ICON → 双头像（d285l/d288/d291） | `HasRealPeer()` 排除 self；`HostPeerLeft` 清 `_syncPeer`/icon/hello；guest 看 `LastRxAt` 静默 + `PollJoinedMembers` |
| 55 | 开房后退出编辑不管；面板关房只清 UI 不清 lobby | 退出编辑房间还开着；还能自己加入自己；残留"已加入/等待房主"（d285t） | 离开编辑 2 帧 → `AutoCloseSessionOnEditExit`；`ResetRoomState` 全清；`JoinStateSanity` 自愈；禁开房中加入/重复加入 |
| 56 | 未开房就启动扫描存档 / 装钩子 / 每帧 Tick | 启动即扫 27 个房间存档 + 反射装钩子 + 10s `v2_stat`（d285u） | `WatchdogActive` 门控一切（P20.Tick/FurnitureSync.Tick/SnapP2P.Tick；`SafeScan` 延后开房；`Ensure()` 延后首次开房/加入） |
| 57 | 隐藏原生取消/保存后自己画一套底部按钮 | 克隆按钮不可见（#33）；破坏原生绑定 | 客人：藏原生保存、原地复用原生取消当「离开」；房主：原生两键不动，`HostRemoteDirty` 时强制保存可点（d312/d313） |
| 58 | `RoomItemTransformUI` 值用 `transform.localPosition` 兜底 / 不处理失焦 | 客机精调"一刷新就退回"（d294）；输入框失焦不提交（d304） | 本地编辑优先窗口 + 超范围大小保真 + 应用后 URD 回写；RITUI 失焦提交 + `PlacedPosition` 原生偏移读写兜底（v1.6.10-d1） |
| 59 | host 保存按钮只在游戏检测到本地 Undo 时可用 | 远程 op 不进命令历史 → 保存永久灰（d313） | `HostRemoteDirty`（host 收到 OP 即置位）+ tick 强制 `interactable=true` + `SaveIntent.Ensure()`；`link_end` 不清，只 `edit_scene_lost`/`session_reset`/`native_ui_reset` 清（d317） |
| 60 | 用 `S_RoomEditScene` 当 `GetActiveScene()` | 叠加场景，active 仍是 `S_RoomScene`（d285c） | `IsEditSceneLoaded()`（看场景是否加载） |
| 61 | 在房间/主界面/选房显示旧徽章或旧面板 | "为什么在房间就显示"（d285h） | 只保留编辑场景顶栏入口 + 房间右侧《联机》加入入口 |
| 62 | 面板对齐用父级 `rect` 算 anchoredPosition | 受父级 pivot 影响算出 -790，面板跑到屏幕外（d285s） | 世界坐标对齐（`layoutRt.TransformPoint(xMin-24, yMax, 0)`） |
| 63 | 直接把贴图 `Simple` 拉长 / 9-slice 乱设 ppuMult | 圆端变尖 / 星星被压扁（d285q/d285r） | Sliced + `pixelsPerUnitMultiplier = sprite.rect.height / rectHeight`（或原生值 3.0），只拉中间段 |
| 64 | 改 `Layout_Room` 高度但不改背景图类型 | 摆位槽被顶出灰底；Simple 拉伸变尖 | 背景改 Sliced+ppuMult=3.0；高度 212→273；持久化 `_ruLayoutRt/_ruLayoutBaseH` 防重置 |
| 65 | 运行时贴图不设 HideFlags | 退出再进编辑后圆形底/占位图丢失变方块（d285h） | `HideFlags.HideAndDontSave` + 按 null 检测重载（不要一次性锁） |
| 66 | 面板里放"加入"入口在编辑场景 | 编辑场景 `ArmBytes` 必拒（not_home） | 加入只放房间右侧菜单《联机》；编辑面板只做开房/状态/断开/复位 |
| 67 | `SlotInjector.RestoreBin` 无条件删 select 文件 | 本局没写过 select 文件也会把游戏原生 `CurrentSelectUserRoomId.bin` 删掉（d288） | `_binWrittenByUs` 只在本局真写过时才删 |
| 68 | 断线后只重置 mod 状态，不把客人带离注入场景 | 客人留在房主房间场景；GuestSession 已清 → 盘保护失效 → 游戏保存把房主 14 件写进客人槽 1/2（d305） | `ReturnToOwnRoom/OwnReturnTick` + `SaveFileGuard.ShieldSnapshot/ShieldTick/ShieldOff` 直到自己房间加载完 |
| 69 | 换/退编辑场景后继续用缓存的 DI 服务/字典 | 旧场景代理悬空（d284h） | `ClearSceneApiCache()`（`edit_scene_lost`/`SessionReset`/`OnLinkEnd`/`ResetAll`）；`GetRoomObjectInfo` 校验场景 |
| 70 | `if (now < _watchAt)` 之类的"节流" | Tick 刚把 `_watchAt` 设为 now+100ms → 恒真 → watcher 从未运行（d284e） | 删掉；节流要有"首轮必跑" + 日志证据 |
| 71 | 同一 UI 删除被两个钩子各发一条 Delete | 补丁噪声（d284e） | 1s 内按 id 去重（`v2_local_del_dup`） |
| 72 | 自定义材质应用失败时 PollCustom 把旧色当本地改动发出 | 旧值≠文档值 → 被误判"本地修改"覆盖全房（d284d） | `_customTarget[id]` + 800ms 重试；成功前不回写 |
| 73 | 用 skip 前缀让原 `UndoAsync` 不执行 | 返回 `UniTask` 的调用方拿到零值 → NRE 闪退（d309） | 让原方法空跑（index=0），postfix 恢复新 rIdx；`native=noop_restore=1` |
| 74 | 用 `P20.Tick` 等延迟重置立即执行 | 在 `edit_left_autoclose` 抢在 `ExitFlow` 中间清零 `_flow` → 返房流程走不完 → 12s `exit_timeout`（d310） | 延迟重置条件加 `P20._flow == P20.Flow.None` |
| 75 | 单 peer 时代留下的提前 return / 去重字段 | 多 guest 下第 2/3 个客人永远不被 accept/推快照（d315） | 删 `TickHostFallback` 的 `_lastSentPeer != 0` 早退；按 peer 节流；`ClearAcceptQueues` 防上局 guest id 泄漏 |
| 76 | 代码里留大量"只写不读"字段、死方法、旧面板、旧链路 | 越积越多、打架、看日志以为在工作（d299/d306/d317 清理） | 审计一次删一次（d299 −6,676 行；d306 P20 −1,087 行；d317 清 `_lastSentPeer/_lastSnapAt/ClearPeerIcons`）；保留的只有 Harmony 反射/override |
| 77 | 日志全开刷屏 | 一直刷屏看着不好（d318） | 3 个出口统一 `GameBridge.VerboseLog` 门（默认关）；`RPV2_LOG=1` 或 `Mods\RoomPreviewV2.log` 空文件开启；只保留旧 DLL 冲突的 `MelonLogger.Error` |
| 78 | 公开仓库放带个人路径/旧开发日志的快照 | 个人路径泄露 + 旧 README 过期误导（旧仓库还是 d280） | 新仓库 `RoomPreviewV2`：单初始提交、简版 README、csproj 用 `GameDir` 属性（默认通用 Steam 路径，本机路径放未提交的 `Directory.Build.props`） |

---

## 5. 分类踩坑清单（现象 → 根因 → 处理）

### 5.0 早期团队阶段（T / C 系列 + V1 起步 d51–d60）

- **起点 2026-12-01 22:27（T-102，游戏 4.1.0）**：家具全部走「房间快照」；多人房（`S_RoomMultiScene`）没有编辑场景加载器、没有 `MoveRoomEditRequest` 消费 → "原生多人房一起装修"判死；X-Z 倾斜纯本地；`research_T-102` 的偏移/结论是后面一切的起点。同批 `qa_T-102` 做了最小验证矩阵（先备份 27 槽、只观察不保存——"测试前先备份存档"的纪律从这里开始）；`code_T-102` 探明系统只有 .NET 6 runtime 没 SDK，用便携 `dotnet8`（SDK 8.0.428）编 net6.0（MelonLoader 0.7.3 net6），`ManagedRoomId` 冒烟 0/0。
- **12-02 凌晨连环任务**：T-104 重 dump 4.1.1（RVA−Offset 0x1000）；T-105 Scale；**T-107 判死"原生多人房"**（见上）；T-108 `LoadRoomEditSceneAsync` 取数；T-113 存档结构（`/UserRoomId/Index` + `/LocalFileSlot/SlotId`）；**T-115 预览器三问**（选中项可改但只 set 不重载当前房；列表不是实时扫盘——`UserRoomDataCache` 缓存、`GetSlots` 只在 `Init`；导入导出 = 只拷 `.bin`）；T-117 三项守卫（`RoomSceneState`、select 落盘链、`RoomSlotListRefresher.Refresh`）。
- **T-109 / T-112 / T-118 / T-119 只读工具 + 预览器**：`SteamPairProbe`（建私有 lobby、不 Init/Shutdown）；`RoomClone`（只写空槽）；`RoomPeek` 解密 27 个房间档 27/27；`RoomPreview` UGUI 27 行预览器 + 注入前保存 `_origUrd`，失败 / desync / 超时回滚；反序列化三条自检（件数/ID/baseId）不一致 `PREVIEW_ABORT reason=desync`；零写盘已证（编辑序列只有 `IVariableSetter<CurrentUserRoomData>@0x90`，ctor 无 repo/getter）。
- **`lead_ux_20261202` UX 定稿**：房主开房 → 配对码 → 客人在家入厅拉快照（P2P 分片 ≤425KB）→ 内存注入 → 进编辑 → 双端 delta；客人全程不落盘，退出即丢弃。
- **T-155 / T-156（12-02）**：slot/roomId 混淆修复（名字表 `roomId→(name,slot)`）；存档件数缓存；客人成员数=0 修复（托管 `Callback<LobbyEnter_t>` + `_joinedLobbyId` 人数 + 1s×10 重试）。
- **T-157 槽位注入**：写 `max+1` 新槽（绝不覆盖已有）→ 备份 select 文件 → 直写 → 读回校验 → pusher → MoveToRoom → 等重载 → MoveRoomEdit；失败删临时槽 + 还原 select。踩过：在 consumer 上 Invoke `IRequestPusher<T>.PushRequest` → `TargetException`；pusher 在 `SceneInstaller._moveToRoomRequestPusher@0xB0`（另有 `MoveToRoomMultiProcessProvider.MoveToRoomRequestPusher@0x120`）；只写 select 文件游戏不认。
- **T-158 P2P 快照**：RP1 头 / 16KB 分片 / CRC / HELLO 重发 / accept 多源；`p2p_recv bytes=11152` 传输已证。
- **T-221（12-03 05:01）与 T-228**：首次进入房主编辑界面（674 件）；真因：handler.Unload 假卸载（只置 0x4e9）、674→719 叠加、installer 取第一个读旧 vars、`MouseCursor` 零实例→自绘箭头；跨 Canvas 用固定 `sortingOrder`（32760）/同 Canvas `SetAsLastSibling`；修完 `8E7D58A7`（299,520 B，12-03 21:15）。
- **T-229 ~ T-239（12-03）**：4.1.2 程序集搬家（`RoomSceneInstaller/Sequence` 到 Il2CppInstaller/SequenceAssembly，运行时实例常 0）→ `Initialize` 前缀注入；DI 接口路线（`SceneContext`/registry/probe）；`b__2` 容器 / `global_reject`；`ConfigHook` 按签名定位；`init_inject + init_roundtrip ok=1`；`restore_lists p=.. c=.. matched=..` 打印具体 null 层；失败态 `ShowFailure` 两按钮同名"退出"点不动 → 左「重试」右「退出」。
- **C 系列（12-04，4.1.2 / dump_20261203_412 / 0x1A00）**：`RoomSceneInstaller.Initialize` 前缀 + `ConfigHook.LastConfig`（`restore_src=config`）；`Config.RoomData` `set_RoomData` 0xD6F840 / Off 0xD6DE40；`RoomSceneVariables` b__2 setter `var_unknown`；`RoomEditSceneInstaller` setter@0x80；`LoadRoomEditSceneAsync` 0xEC02F0 / Off 0xEBE8F0（6 参）；编辑就绪按 `placed/edit_handlers/edit_ud`（禁 `unlock_hold`）；`ready_hold` 硬停 + push 失败立即卸编辑；`S_SelectRoomSlotScene` 白名单暂停；输入锁/暂停泛化；foreign 白名单（Avatar/SelectRoomSlot/Style，Home 排除）；退出等 `remain<=1 && handlers>0` ×2；`abort` 后先回 24；`RestoreEditItems` 删 native 回退（C43 `5CF5374D` 238,592 B）；C48 装机 17:59 coreclr 0x1d4089 崩溃。
- **确认框**：`S_DialogScene` 叠加场景，两按钮 `P_DialogButtonObject(Clone)`，`CloseRoomEditConfirmSceneConfig` OnAccept/OnCancel；确认链不置位 onCloseTask → 用 `S_RoomEditScene unloaded` 检测。
- **保存 P0（12-04）**：备份 8,144 B 生成但正式档 7,664 B 未变、`save_async=0`、`blocked_n=0`、`intent=-`；C35/C36 的 `save_intent/save_req/save_pass/save_readback` 取证。
- **房间列表缓存（12-07 实锤）**：`GetSlots` 只在 `Init` 扫目录，`LoadAll` 用 `_datas`；运行时新槽 29 不可见 → `CreateDefaultRoom` 回写覆盖（4,048 B / 5 件）。
- **12-09 `结论总表`**：A1 唯一路线（不换场景只换数据）；4 条重载路线全死；K1–K10 否定清单；C 策略（一次 + 3s 无加载确认 + ≤3 次）与数量判据；叠场景根因（`p26_enter` 130ms push / SceneLoader 不去重 / 成功判据只看 active）；数据形态（单件 369.5 B、件数分片、delta 大小）；跨底模出界预检；家具树排序/子角色/DLC；`RestoreAsync` 只增不删；`LoadRoomObjectAsync` 双底模；保存三处一起拦；`p20_restore_urd err=not_in_room` → `_urdPending=1` 挂死保存锁；PS 5.1 JSON 大小写 / 自检计数 / handler=items+4；多账号 `dir_ambiguous`。
- **d51–d60（12-10）**：`RoomItemId` 只有 `ctor(int)`；`op=x` 是硬编码文案（真因 `HostUrd` 列表 null）；`d51_gap field=RoomItemId/list`；`TEST0001` 自测绕过鉴权；`d54` 日志复核（`op=x` / `err=no_count`）；`d55` 自测包（NaN + 空 id）；`d60` `deleter_null`。
- **截图/定位**：Object Explorer 截图给运行时路径（`SceneContext/CommonCanvas/UIPartsGroup/Body/P_RoomCenterRightMenuObject/Body/Layout_Room/RoomEditButtonLayout`）；UI 撤回探针 `h1=-` 是 `Scene` 值类型未 cast 取 name 抛异常，不是证据。

### 5.1 同步引擎 / 数据面（V1 d245–d283 + V2）

- **d281 朋友进不来（快照头被当 HELLO）**：`SnapP2P.cs` 里一个 `if` 缺大括号，任何非前缀包都进 HELLO 解析；快照头 `RP2|...` 被当 HELLO → `sha_absent` → `_helloMismatch` → 整个 SNAP 被丢弃，循环重发。修复后再撞第二个阻塞点：进场校验 handler 数严格 `items+4`，实际 19 > 18 → 改 `>=`。
- **d282 双向看不见（`err=pos`）**：远端 add 写 `PlacedPosition` 用了错 4 字节的偏移 + interop `Activator.CreateInstance(Nullable<Vector3>)` 失败 → 位置读回 `(y,z,0)`；改原生偏移读写 `ReadDataPos`/`ReadNullableF`（hasValue@0x28, x@0x2C, y@0x30, z@0x34）。
- **d284b 首测双方看不见**：游戏 `CreatePlaceCommand` 在客机只把新件放进 handler 的 `UserRoomItemPlacementData`，绑定 URD 列表不增长 → `QueueAddEvent` 从 handler data 读记录，稳定 180ms 后 Add（`v2_adopt_urd`）；远端 Add 若 handler 已存在则采纳其 data（`v2_adopt_urd via=ensure`），绝不重复 restore。
- **d284d 最坏情况护栏**：URD 瞬时清空/部分掉落 → `v2_watch_empty_guard` / `v2_watch_mass_guard`；删除候选必须 `GetHandlerById(id)==null`；父子顺序（父未进文档子等待）；失败材质重试。
- **d284e 移动不同步**：`WatchLocalEdits` 开头 `now < _watchAt` 恒真，watcher 从未运行。子件挂到父根节点导致"强制地面"。双钩子重复 Delete。延迟销毁前检查是否已成为当前 handler（`v2_deferred_destroy_skip`）。
- **d284f 撤回幽灵**：mod 自建撤回 + 原生撤回并发（见 §2.2）。URD 抓错对象（要 live/factory reader）。根件挂接用错方法。墓碑误杀原生恢复。
- **d284h 玄学 30 项审计**：URD 重复条目（restorer List.Add + mod ListAdd → `DedupeUrdList` first-wins）；子件 zone fallback 自环（用 `RoomObjectInfo.GetRoomItemParentTransform`）；场景切换后 DI 缓存悬空（`ClearSceneApiCache`）；`ResolveLiveUrd` 工厂 reader 第 0 优先；`GetRoomObjectInfo` 要求对象在当前已加载场景。
- **d284k 连续撤回丢件/不能动**：原生 restorer 先写 URD、后初始化 handler；mod 在回执时立即对带材质的子件调 applier，与游戏 initializer 并发 → 竞态；加恢复窗。
- **d284l 恢复窗 3 个逻辑洞**：d284k 新代码复查发现，离线模拟 R1–R3 复现并修掉。
- **d285l 双头像**：host 单人 `BindP2P` 把 `syncPeer` 设成自己 → 给自己发 ICON 又收到；`HasRealPeer()` 排除 `syncPeer==SelfId()`；`HandleIconMessage` 忽略 `from==SelfId()`。
- **d285v 朝向相反/偏转**：数据两端一致，问题在视觉施加：原生 `UpdateRotation()` 取隐藏状态 `_isDragging`/`_parentPlaceZoneObjectInfo` 分支，`Invoke` 吞异常、`SetParentAsync` 下一帧再调它覆盖；修：`CanonicalLocalRotation` 复刻非拖拽分支 + `RefreshVisual` 后校正 + 2s 内 150ms 轮询校验（`rot_fix`），拖拽中不抢。
- **d286/d287 通道打爆**：见 §4 #36。补：`_snapReceived` 前不丢弃早放家具，改为 `v2_add_hold why=wait_snap`，超时 8s→15s；待发队列分高/低优先级，低优先级每 40ms 1 帧。
- **d294 适配 RoomItemTransformUI**：客人精调"一刷新就退回"：`VerifyCanonicalRotations` 在 echo 回来前用旧 doc rot 强写（`rot_fix`）；大小 5.035 超官方范围被原生夹断（`scale_fix`）；`ApplyScale/UpdatePosition` 改写 URD 后没回写 → watcher 误判本地改动（`v2_reassert`）。修：本地编辑优先窗口 + 大小保真 + URD 回写。
- **d295/d296 退出删家具 + 幽灵**：取消编辑的 discard 回滚被当本地删除/修改发出（d295）；先加 2.2s 全丢 hold → 把正常删除确认（同样用 `S_DialogScene`）吞了 → 主机保留、客人已删，hold 过后 PollCustom 又把幽灵写活（d296）。正确：**缓冲后按确认/取消去留冲刷**，只丢 discard 回滚产生的那批。
- **d297 撤回删除后不显示、要房主转一下**：游戏 `UndoAsync` 走 restorer 卡住（`h=0`），mod 等 10s 放弃还假写 `_rendered`；改为 2.5s 后 `mod_restore` 补建视觉 + 5s 慢重试；`_rendered` 只在真正有 handler 后写。
- **d301 从家具移到地面悬空/坐标乱**：接收端 `TryReattachRootToZone` 静默失败（`RoomObjectInfo` DI 拿不到/未 `Retype`），handler 仍挂旧家具锚点 → 世界位置 = 旧锚点 + 地面局部坐标；修 `ResolveRoomObjectInfo` 多路兜底 + `Retype` + `root_attach_fail` 诊断。
- **d302 快速连按撤回死锁**：`UndoAsync` 不可重入；加撤回重入闸门；`undo_probe` 记 `topKind/dtCls`。
- **d308 移动撤回卡死**：显示类 `<>c__DisplayClass18_0`（`CreateMoveCommand`）的 `UndoAsync` 挂死；只对这种顶部命令：读 `beforeMove` → `Retype` → `ReadUrdRecord` → mod 写回 URD + `RefreshVisual` + `EmitLocal(Update,"mod_undo_move")` + 手工历史记账，并让原 `UndoAsync` 空跑。
- **d308 撤回误吞**：单靠 `rIdx` 签名会被"撤回后新放一件把 rIdx 顶回同值"欺骗；加 `_effectN` 效果计数一起判。
- **d308 子件看不见**：`RefreshVisual` 末尾若 handler GO `!activeSelf` 则 `SetActive(true)`（`v2_visual_activate`）。
- **d317 关房后保存按钮又变灰**：`ResetEngineState` 在 `link_end` 清了 `HostRemoteDirty`；改为只在 `edit_scene_lost`/`session_reset` 清。

### 5.2 原生撤回 / 重做（贯穿版本）

- 时间线：d284f 停用 mod 撤回 → d297 撤回删除后视觉不出现 → d298 诊断钩子搞坏进房 → d301 探针换 `__instance` 才拿到 `RoomEditCommandHistory`（DI 容器/SceneContext 解析不到）→ d302 连按死锁 → d304 RITUI 失焦 → d307 撤回重入闸门签名误抑制 → d308 移动撤回挂死 + 效果计数 + 子件 active → d309 跳过 UndoAsync 零 UniTask 闪退 → d310 延迟重置打架。
- **最容易走的死路**：试图"绕过/接管"原生撤回。实际可行的是**最小接管**：只对确认卡死的 move 撤回做 noop 恢复 + mod 自己写回，其它全部交还游戏，watcher 同步。
- `undo_probe` 解析 `RoomEditCommandHistory` 必须走 `UnityEngine.Object` 的 `__instance`（`Retype`），Zenject 容器里直接 Resolve 拿不到（d301/d302）。
- `RoomEditSceneSequence` 的请求循环通过 await `UndoAsync` 推进——任何让 `UndoAsync` 不完成或返回零值的改法都会让编辑输入整体停摆（d297/d302/d309）。

### 5.3 进房 / 退出 / 会话状态机

- **d285b 加入顺序**：只能在房间 `S_RoomScene` 加入；编辑场景 `ArmBytes` 拒绝；主界面/选房 `need_room`。
- **d285c 叠加场景**：见 §4 #60。
- **d285t 退出编辑不关房 / 自己加入自己 / 残留"已加入"**：见 §4 #55。另外 `StartJoinFromRoom` 的 Busy 检查要在 `GuestSession.BeginHost` 之前；`ForceIdle` 必须走全量 `ResetRoomState`，否则 `Guest=true/_joinedLobbyId/_p2pActive` 残留让 `WatchdogActive` 永真（d285x）。
- **d285u 看门狗**：见 §4 #56。
- **d285w `SetIdle` 归档顺序**：原先把 `Move(Idle)` 放在 `VerifySlots()` 之前 → `GuestSession.Guest` 被清 false → 盘保护以 `not_guest` 拒绝并丢快照；改为先 `VerifySlots` 再 `Move`。同类：启动日志两个分支自相矛盾、`SnapP2P.Reset` 先清 `_sendBuf` 再算 chunks 永远打 1、30s 遗留 `UpdateProbe` 还在扫存档。
- **d288 host 关房客机不感知**：`Watchdog` Guesting 只认 `!HasPeer`，但 `HasPeer => _syncPeer != 0`，host 走后不清 → 永不触发；且 guest 从不看 `_joinedLobbyId`。修：guest 对端静默 15s（`LastRxAt`）+ 每 2s `PollJoinedMembers` + toast。**同一批**：`_origSelect` 未赋值 → `exit_select=-1` → 写出 `RoomSaveDataV2_-1.bin` 多出房卡；`SlotInjector.RestoreBin` 删掉游戏原生 `CurrentSelectUserRoomId.bin`。
- **d290 失败条卡死**：见 §4 #40。
- **d291 host 侧 peer 清理**：`PollMembers` 只改人数；补 `HostPeerLeft → SnapP2P.HostPeerLeft → FurnitureSync.OnPeerLeft`；「P2P 已启用」只在 `HasRealPeer()` 时显示。
- **d303 进一次→退出→再进卡死**：五环：空房 `p26_exit_own` 永远超时 → `_editSeen/_exitDone/_editPushed/_expectItems` 残留 → `ExitFlow` 重复 `SetExiting` 161 次 → watchdog `exit_timeout` 踢下线 → `AutoEditTick` 未门控残留 `_expectItems` 反复推编辑。修：`ResetEntryState`、`OwnExpect` 不再伪造 fallback、`ExitFlow` 先判 `_exitDone`、`AutoEditTick` 门控、`ClearExitResidue+Disarm`、`HostUrdTick` 客机优先 friend URD、`ResetFromWatchdog` 客机 `PushMoveToTitleRequest`。
- **d305 关房后客人留在房主房间 + 写盘覆盖槽**：见 §4 #68。
- **d306/d307 空房加入慢**：`InjectReenterTick` 的 `num9 > 0` 拒绝 0 件房；`ArmPendingNow` 未设 `_expectHandlers`（空房=-1）；`TriggerEditAuto` 只在 `_expectItems>0` 设；`EnterGateNow` 的 `num5==0` 恒 fail → 全改 `>=0`/`<=0` 放行。`ResetRoomState` 统一停用 ConfigHook/EditForce/CommandPatch/SaveFileGuard/EnterOverlay，并反射 `P20.ResetRuntimeState`（248 个静态字段复位，保留返房必需的 `_ownRetSlot/_origSelect/_armSlot`）。
- **d309 闪退**：见 §4 #73。
- **d310 延迟重置与 ExitFlow 打架**：见 §4 #74。
- **d316 联机不稳自己退出**：见 §4 #37。实测 d316：4 分钟稳定（67 guest op + 36 host op，两端 doc=24 一致，103 patch），客人主动离开后 host 8s 宽限内 `member_left_keep` → ~9.9s 驱逐。

### 5.4 网络 / Steam / P2P

- **早期**：`SteamPairProbe` 只建私有 lobby 立即 Leave，不 Init/Shutdown；托管 `Il2CppSteamworks` 回调（`Callback<LobbyCreated_t>` 静态持有）；不自己调 `RunCallbacks/ManualDispatch`（游戏 `SteamManager` 每帧泵）；大厅线 native 泵全删（T-142/147/148/151）。
- **T-158**：RP1 头 / 16KB 分片 / CRC / HELLO 重发 / accept 多源。
- **d281 缺大括号**（见上）；**d287 HELLO 放大修复**（见 §4 #36）。
- **d290**：`SnapP2P` 发完最后 chunk 下一 tick 才发 end；guest 收齐即回 `SNAP_OK`，host 在 `PumpSend` 完成块无条件重置 `_resendLeft=2` 白重发两次；加 `_ackSeen` + `snap_resend_skip reason=acked`。
- **d314 4 人联机（host + 最多 3 guest）**：`ManagedSteam.MaxPlayers=4` + accept FIFO 队列；`SnapP2P` `_peers` 表（MaxGuests=3）、按 peer 快照发送队列、10s/peer 节流、per-peer ack/resend、广播心跳（单人时不空转）；`FurnitureSync` `_chunkByFrom` 按来源分桶、`TxFrame{To,Key}` 定向/广播、SNAP/ICON 按目标去重、HELLO 按 peer 回 SNAP/ICON、RESYNC/REV/PONG 定向、`_peerIcons` 多头像 + 离开空 ICON 广播、`OnPeerLeft(peer)`；`NativeUi` 3 个 peer 头像槽（-220/-266/-312，bar 360）、人数 `/4`、满员文案。
- **d315 多 peer 审计修正**：`TickHostFallback` 去掉 `_lastSentPeer!=0` 早退；`ManagedSteam.ClearAcceptQueues()`；host 定时 SNAP 加 `PeerCount>0`；`OnPeerLeft(peer)` 清 `_chunkByFrom[key]`；guest 端 `link_stat peers=1`。
- **d316 活性判定**：见 §4 #37。`SnapP2P._peerRxAt` + `PeerRxAgeSec/IsKnownPeer/AlivePeerCount`；host `member_left_keep` / guest `lobby_lost_keep`；真实离开检测 8–12s。
- **房间满员**：`EnterResponse==2` → `join_fail response=2 full`，文案「房间已满（最多 4 人：房主 + 3 位客人）」。
- **已知边界**：Steam lobby 真失效时新客人加不进来（已入房者继续）；无主机迁移（房主离开 = 房间解散）。

### 5.5 UI / 输入 / 原生界面

- **早期团队通用**（见 §5.9，全部适用）。
- **d285 原生 UI 拼接**：克隆原生 TMP/按钮/关闭按钮；strip 掉模板上的逻辑组件（`NuStripLogic`）并 `SetSiblingIndex`。
- **d285d** 见 §4 #29；**d285h** 见 §4 #65；**d285i** 红框实际是 `Body/Header/TopRightLayout` 里"恢复房间"左侧，不是左上标题条；**d285j** 未开房时显示状态文字不显示头像；**d285k** 按钮与恢复房间同尺寸 166x56、状态/头像放按钮左侧；**d285l** 胶囊用 `Simple`（Sliced ppuMult 4.61 把 80px 圆角压成 17px 显胖）。
- **d285m/n** 房间右侧《联机》入口 + 仅加入面板；编辑面板去掉加入区。
- **d285o/p/q/r/s**：右侧菜单溢出（拉高 212→273）→ `as RectTransform` null → Sliced ppuMult=3.0 → 面板与「房间」齐平 + `RuStyleTmp` 重置换行/行距/overflow/字号（克隆来的 TMP 是单行 12px 模板）+ 输入框/按钮星星端帽用 Sliced+ppuMult 保形 + 世界坐标对齐（-790 事故）。
- **d289 DOTween.KillAll**：见 §4 #34。只读探针 `EditGateTick`（每 2s，节流）与 `IsModalWindowShown==true && handlers==0` 自愈（最多 3 次）。
- **d292/293/295/296 配对码输入**：运行时 legacy InputField 收不到键 → `Keyboard.current` 喂键（0-9/A-Z/Backspace/Esc/Enter/Ctrl+V/Ctrl+A）→ EventSystem 选中比较恒 false（`input_focus sel=0 focus=1`）→ `_ruKeyArmed` 面板打开即武装 → 原生通道能收键后重复粘贴双份 → `onValueChanged` 探到原生写入即停喂（`_ruLegacyWorks`）+ 同帧 trim → 面板关闭/退出编辑清武装、清输入。
- **d311/312 客人底部**：见 §4 #33。`P20.ReturnInProgress`；`NuOnGuestLeaveClicked → OnManualReset → own_return`；每 0.15s 重绑 onClick 剥掉原取消监听（防游戏晚绑定把客人送回丢弃确认框）。
- **d313 host 保存**：见 §4 #59。`NuGuestFooterTick` host 分支 `SaveIntent.Ensure()` + dirty 时强制 `_nuSaveButton.interactable=true`；实测 host 点保存 → `save_intent=1 via=button` + `fs_write path=RoomSaveDataV2_2.bin size=12528` 落盘。
- **d314 头像**：3 个 peer 槽 + `GetPeerIcons` 填槽 + `avatar_peer_slot active=<n> connected=<n>` + `entry mode=avatars self=1 peers=<n>`。
- **TMP/面板/输入框通用坑**：克隆来的 TMP 要显式重置 `enableAutoSizing/fontSize/enableWordWrapping/overflowMode/lineSpacing/margin/alignment/color/raycastTarget`；装饰文字要关 `raycastTarget`；`Simple` 还是 `Sliced` 要看 border 与目标高度；`Sprite.Create` 默认 border=0；内嵌 sprite 与游戏内存 sprite 的 ppu 可能不同。

### 5.6 存档 / 写盘 / 路径

- **零写盘设计**：客人不写盘（`SaveFileGuard`/`SaveBlockPatch`/`GuestSession` 拦 `RoomSaveDataV2*`）；进房前 `PreinjectBackup`；退出 `ReturnToOwnRoom` + 盘保护（`ShieldSnapshot/ShieldTick` 300ms 回滚直到自己房间加载完）。
- **临时槽注入**：`SlotInjector` 改 select 文件 + 槽位，退出后恢复；`_binWrittenByUs` 只在本局真写过 select 文件时才删（d288）。
- **d305 盘保护**：见 §4 #68。
- **d317 可移植性**：备份根 `%LocalLow%\RoomPreviewV2\backup`（`preinject\`、`slotinject_<stamp>\`、`session_dirty.flag`），不可写回退 `%TEMP%\RoomPreviewV2_backup`；`LocalLowDir()` 修 `.Replace("Local","LocalLow")`；`DefaultDir()/TrySelectWriteDir()` 优先 `SteamCloudSynced\<SelfId>\SaveData`（via=self），Steam 未就绪回退旧扫描/ambiguous 逻辑。旧 `D:\gogh_backup` 不再写入。
- **删除范围**：`File.Delete/Directory.Delete` 只作用于 mod 自己的 temp/shield/snap/slot/backup 文件与 `CurrentSelectUserRoomId.bin` 回滚（且仅本局写过）——审计脚本每次都扫这一点。

### 5.7 构建 / 发布 / 分享

- **同名旧 DLL 冲突**：`Mods\RoomPreview.dll` 还在 → mod 自禁用并打 `MelonLogger.Error`（`v2_conflict old_roompreview_dll_loaded=1`）；发布包说明必须写"删掉旧 `RoomPreview.dll`"。
- **同 DLL 握手**：`BuildSha8`（MVID 前 8 位）不一致 → `handshake_fail` / `hello_abort`，配对码也救不了；所有玩家必须同一份 DLL。
- **MVID/版本识别**：启动首行 `v2_build=<MVID8> proto=2 engine=coredoc rel=dNNN`；发布记录同时记 SHA256 前 12 位、文件大小、MVID；同一源码在不同目录/干净克隆构建出的字节可能不同（文件枚举顺序等），功能相同，但不同构建的 DLL 不能混用。
- **交付/装机纪律（团队）**：产物按 SHA 命名放入 `artifacts\`（`bin` 会被下次构建覆盖）；装机四步 = 备份现役 → 关游戏 → 覆盖 → 核 SHA 一致；只构建不装时别动 `Mods`；源码 mtime > DLL = 有未构建改动；"已装/未装"只认 `Mods` 文件 SHA + 重启日志。
- **d318 静默**：全源码只有 3 个 `MelonLogger.Msg` 出口：`GameBridge.Log`（所有子模块）、`RoomPreviewMod.MLog`（NuLog/NuWarn）、`SteamInterop.Log`；统一走 `GameBridge.VerboseLog`（默认 false；`RPV2_LOG=1/true/on` 或 DLL 同目录空文件 `RoomPreviewV2.log` 开启，判定一次缓存）。排障文件 `MelonLoader\Latest.log` 里由 mod 产生的行会消失。
- **构建可移植**：csproj 用 `GameDir` 属性（`-p:GameDir=...` > 环境变量 `GOGH_GAME_DIR` > 默认 `C:\Program Files (x86)\Steam\steamapps\common\gogh Focus with Your Avatar`）；`GameDirCheck` 找不到 `MelonLoader\net6\MelonLoader.dll` 时直接报错；本机路径只放未提交的 `Directory.Build.props`。
- **分享**：`RoomPreviewV2.dll` + 简短 `联机装修_说明.txt`；上限 4 人、gogh 4.1.2、房主必须点保存、客人不写盘、备份路径；日志默认关。
- **公开仓库**：干净单提交、无旧历史、无个人路径/用户名/QQ、README 面向使用者，详细数据留在本地。

### 5.8 测试 / 取证方法的坑

- **自测绕过真实校验**（见 §1.3），历史上"自测能进 Apply、真会话被拒"。
- **本地双开客机黑屏不一定是 mod**：d285y 查到客机卡在游戏自己的「读伙伴信」场景 `S_ReadLetterScene`（沙盒存档刚触发伙伴毕业流程）；这类"本地原因"不要往联机/P2P 上查。让路逻辑另做成 GuestYield，不进联机 mod。
- **双开环境**：Sandboxie 客机日志/存档在沙盒目录（`SandboxData\...\drive\E\...`），不在原游戏目录；两端时间戳时钟不同，对时间线按相对顺序。
- **PowerShell 控制台中文乱码**：只影响显示，文件本身 UTF-8；写脚本输出到文件再读。
- **反汇编/偏移工具**：RVA = VA − 0x180000000；dump.cs 里 `Nullable<T>` 字段看原生布局；il2cpp 返回 `UniTask` 的方法 Harmony 前缀返回 false 会被当 async 跳过，探针要 patch 公开桩而不是状态机 `MoveNext`。
- **"模拟通过"≠"真机通过"**：d284、d285、d297、d302、d308 都是模拟过了真机还出问题——每次修完必须给真机日志判据。
- **不要只看单一证据**：d284g 要求每个结论有真实数据，自己纠正过两条错结论；日志 `ok=1` 可能是假象（`move_verify` 自己比自己、`v2_visual_giveup` 把 `_rendered` 写成功、`reload_unload=ok` 假卸载）。
- **"归零"要看哪一端**：d300 的 host→guest 通、guest→host 从撤回后归零 → 不是丢包，是游戏请求循环停摆。
- **旧日志/旧版本混淆**：每次重启覆盖 `Latest.log` → 装探针前先存旧日志；用版本号/构建 SHA 校验日志属于哪次构建（`v2_build=`）；不能用旧版本日志证明新版本行为。

### 5.9 团队通用坑（跨 mod，但这一条线全踩过）

#### 5.9.1 工具 / 文件
- **PowerShell 文本回环毁中文源码**（`Get-Content -replace | Set-Content -Encoding UTF8` 按 GBK 读 → 吞掉中文串尾字符+闭引号，几十个编译错）：含中文的源码/配置只用 `edit`/`write`/Python 或 .NET API；万一踩了可 `UTF8.GetString(GBK.GetBytes(...))` 恢复并校验每行引号偶数 + 无 U+FFFD + 0/0 构建。
- **PS 给原生命令传参会撕坏 `& ? ! ( ) < > |`**；PS 5.1 吞空串参数 `""`；PS 切片 `$b[0..15]` 是 `Object[]` 不是 `byte[]`（要显式强转）。
- 大二进制别用 `rg` 解析（用 .NET `IndexOf`）；中文输出乱码先写 UTF-8 文件再读；`edit` 工具的 `oldString` 不要带/吞掉行尾换行（会把下一行并进来）。
- **`MelonPreferences.CreateEntry` 重复会抛异常**（不是返回已有）：`CreateCategory` + `GetEntry<T> ?? CreateEntry`；手改 cfg 裸值（`Hotkey = F11`）会让整份 cfg 解析失败、所有 mod 回默认；先查 `Error while Loading Preferences`。

#### 5.9.2 IL2CPP / MelonLoader / Harmony
- **`GameObject.GetComponent(Il2CppType)` 在类型未预热前恒 null**（不抛异常）→ 文字全失败、剥离全失败、对齐没设上；修：`Il2CppType.From` 后立刻 `Resources.FindObjectsOfTypeAll(Il2CppType.From(t))` 预热（每类型一次+限频），组件查找优先用"全扫 + `Retype` 建指针表"，`GetComponent` 只兜底；**本机装 UnityExplorer 会掩盖，必须有一台 mod 很少的对照机**。
- **一次性标志把"这次没成功"变成"永远不试"** → `if (got != null) return;`。
- **`FindObjectsOfTypeAll` 返回的是 `Il2CppSystem.Object` 基类包装** → 读属性/调方法 `Object does not match target type` → 必须 `.Pointer` + `Activator.CreateInstance(具体类型, ptr)`（`Retype`）。
- **`GetComponents<T>()` / `GetComponentsInChildren<MonoBehaviour>()` 只给基类名** → "按类型名匹配组件再删/改"永远匹配不上（`stripped 0`）；按已知类型逐个 `GetComponent(Il2CppType.From(t))` 探，或用 il2cpp 类名自省。
- **`FindTypeByName("Image")` 会命中 `UnityEngine.UIElements.Image`** → 解析 Unity 类型带命名空间并校验可用；包装类型全名常带 `Il2Cpp` 前缀（`Il2CppTMPro.*`），按 FullName 后缀唯一匹配再优先 `Il2Cpp`；开放泛型 `Il2CppType.From` 抛异常 → 循环逐条 try/catch；枚举参数可能被包成类（`IsEnum=false`）→ 取同名静态字段兜底；`FindTypeFull` 多写一层 `.RoomItemObject` 就恒 null（真名 `Project.HomeScene.RoomScene.RoomItemObjectHandler`）。
- **IL2CPP 包装类之间不能 `as`/强转**（`transform as RectTransform` 恒 null）→ `GetComponent<T>()` / `TryCast<T>()`；`Component.transform` 有时回基类包装，`RectTransform` 自己存起来。
- **反射设 TMP 对齐在别人机器上整体不可用**（`Object does not match target type`，本机正常）→ 换成纯布局/纯数值（收成 `preferredWidth` 再居中）。
- **Harmony 不能 patch `.ctor`；方法名可能带前缀（显式接口实现）** → 用 `EndsWith`/全名匹配；不要用 `object[] __args` 改 il2cpp 参数，按参数名 `ref` 覆盖；prefix 别绑 `struct` 参数（`Unit`/`CSteamID`）。
- **不要 patch 返回 `UniTask`/自定义值类型的 async 方法**（`AccessViolationException`，且潜伏）；`UniTask` 方法的 postfix 读实例状态是旧值（要轮询/读 `__result`）；prefix 返回 false 跳过返回 `UniTask` 的方法 → 调用方拿零值 → NRE（d309）。
- **内联方法/零调用者**：`patch 挂上了` ≠ `会触发` → patch 前确认有调用者，patch 后必须有命中计数；**编译器 lambda 不能当 hook 点**（`<StartLifeCycle>b__13_1` 零命中）。
- **禁令**：禁 patch `JoinRoomAsync/JoinLobbyAsync`（AV）；禁手写 native 指针偏移读（AV）；禁 patch `IResetAvatarCustomize/IRestoreAvatarCustomize`（启动路径卡 logo）。
- 反射拿不到私有成员时按 dump 偏移直读，直读后必须 `Retype`；`RoomItemObjectHandler` 字段全 private（要 `NonPublic`）。
- `OnInitializeMelon` 时程序集可能未全载 → Harmony patch 按 label 记录，场景/2s 重试补挂，不要每次重置全部。
- `AssetBundle` 同步 API 本构建被裁 → 只用 `LoadFromFileAsync/LoadAssetAsync`。
- `Resources.FindObjectsOfTypeAll` 别放每帧路径（实测 166–201ms/次）；`new Canvas` 必须配 `GraphicRaycaster` 且 layer=UI（角色点击走 `Physics.Raycast` 不走 EventSystem）。

#### 5.9.3 原生 UI / 偷场景
- **偷 UI 模板要扫全部候选 + 打日志（名字/底图/路径）+ 按判据打分**，别随手拿内存里第一个同类组件。
- 克隆原生 UI 四坑：收起态先激活；`SetParent` 到 `CommonCanvas`；激活后 `ForceRebuildLayoutImmediate`；`CommonButtonBehaviour` 的 Zenject 注入 null（要剔组件或自己接管点击）；克隆体带 `CanvasGroup alpha=0` / 子节点 inactive → 遍历清零并 `SetActive(true)`。
- 偷来的底图分"白图靠上色"和"彩图"；`T_TextFieldBase` 是白胶囊，border≈半高（66/132）→ 塞进 27 高框必然椭圆/尖角；九宫 `ppuMult = 贴图高/控件高` 只适用于"缺上下边框的按钮图"；`Sprite.Create` 不传 border 时 Sliced 退化成直角/拉伸；`BG_Graphics` 整窗背景要 `Simple`（Sliced 上 150 固定会顶高标题栏）；星是贴图的一部分不是节点；游戏内存 sprite 与内嵌 sprite ppu 可能不同。
- **Additive 场景带来的全局账要还**：第二个 EventSystem 会禁掉原 EventSystem 且卸载不恢复；`ModalEffectManager` 是 handler 计数栈，提前退场永久泄漏；`RequestForceHideAsync` 场景卸载后必抛 NRE → 信号量永久占死（可用 `Release()` 救回）；全局模糊 Volume 要关；退出中断键 `Project.AppQuitProcessInterceptor._keys` 只 Zenject 能拿到并 Clear。
- 自建 UI 节点不要用原生节点名（别的 mod 按路径找节点会误中）；自己的前缀（本 mod `RPV2_`）。
- **用户交互纪律**：用户点名只修那一处，别"顺手"动侧栏/布局；连改 3、4 版 UI 没对就主动给选项/止损；画面问题要成对截图并标注状态；"没反应"先确认值是否本来就一样。

---

## 6. 版本编年（简表）

### 6.1 团队阶段（**2026-12-01** ~ 12-09）

| 时间 / 版本 | 事件 |
|---|---|
| **12-01 22:27 T-102（起点）** | 「联机装修取证 + mod 兼容性」（4.1.0）：家具全走房间快照、多人房无编辑入口、X-Z 倾斜本地；`qa_T-102` 最小验证矩阵；`code_T-102` 工具链（便携 dotnet8 SDK 8.0.428 编 net6.0）；`ui_T-102`；`research_T-102` |
| 12-02 凌晨 T-104/105/107/108/110/113/115/117 | 重 dump 4.1.1（0x1000）；T-107 判死"原生多人房一起装修"（无 edit loader）；T-115 预览器三问（列表缓存、只拷贝 bin）；T-117 守卫取证 |
| 12-02 T-109/112/118/119/155/156/157/158 | `SteamPairProbe`、`RoomClone`、`RoomPeek` 27/27 读档、UGUI 27 行预览器 + 回滚、槽位注入链（select 文件 + max+1 槽 + installer pusher）、P2P 快照 RP1（16KB 片/CRC/HELLO 重发）、`C2718109`（158,720 B） |
| 12-03 T-221 ~ T-239 | 首次进入房主编辑界面（674 件）；真因：`handler.Unload` 假卸载（只置 0x4e9）、674→719 叠加、installer 取第一个读旧 vars、`MouseCursor` 零实例→自绘箭头；4.1.2 程序集搬家 → `Initialize` 前缀注入；失败态按钮；`8E7D58A7`（299,520 B） |
| 12-04 C5–C43 | 4.1.2 dump（0x1A00）；`Initialize` 前缀注入 + ConfigHook（`LastConfig` → `restore_src=config`）；编辑就绪判据；`S_DialogScene` 确认；退出链全通 `exit_to_origin=ok ... sha_same=1`；`RestoreEditItems` native 回退删（C43 `5CF5374D`，238,592 B）；保存 P0 未解 |
| 12-06 ~ 12-07 C48–C50.2 | C48 装机 17:59 coreclr 崩溃；房间列表启动缓存实证（新槽 29 看不到被 Default Room 覆盖）；`008B1F86`（256,000 B）12-07 18:45 装 |
| 12-09 分析 + `结论总表` | A1 唯一路线（不换场景只换数据）、四条重载路线全死、K1–K10 否定、C 策略（一次 + 3s + ≤3 次）、跨底模出界预检、家具树排序/子角色/DLC、保存三处拦、`ResolveVarsViaInstaller` 17 次/秒全扫、push 风暴、两个 `S_RoomScene` 叠加 |

### 6.2 V1 时代（d1 ~ d280）

| 版本 | 一句话 |
|---|---|
| d1–d50（12-09~10） | 槽注入 → 进编辑 → 同步/材质/存档保护逐层搭起来（进度文档只留了关键节点） |
| d51–d60（12-10） | 15/12 段格式确认；`RoomItemId` 只有 `ctor(int)`；`op=x` 是硬编码文案（真因 `HostUrd` 列表 null）；自测包 TEST0001 掩盖真问题 |
| d245–d260（12-11~15） | 多轮"复核问题清单"+ 数据核对：协议、位置/旋转、父子、删除、材质、摘要对账、保存保护 |
| d261–d279 | 深度核对：Nullable 写入、RetryOp 回弹、Ack 撞号、VOffset 漂移、节流吞 move、culture、`ArmSync` 中途 reset、pending 等；12/15 段可达性 |
| d280 | 24 项修复（X1–X24）：`UpdateRotation(float)` 克隆断链 → URD+relink+无参；12 段目标 parent/zone；空房；负角；`MaxSnapBytes`；摘要 `state_create` 等；`709F5D8B5625`，824,320 B；模拟 15/15（未覆盖 SnapP2P 解析器） |
| d281 | 首轮真机失败：`SnapP2P` 缺大括号把快照头当 HELLO；handler 数严格相等改下限；`DF4CED2AB622` |
| d282 | 双向看不见：`PlacedPosition` 偏移错 4 字节 + interop Nullable 构造失败 → 原生偏移读写；`4D73E9023F94` |
| d283 | 父子挂接 / 删除残影 / 主机权威实时坐标；真机 `ghost_sweep` 删 8 个真家具 + 双通道坐标互盖 + 53/26/14 分裂 → 决定重写；`A1559BCF101A` |

### 6.3 V2 时代（d284 ~ d318）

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
7. **零写盘 / 盘保护**：客人自己的 `RoomSaveDataV2_*` 进房前后 SHA 不变（退出 `sha_same=1`、`disk_shield off restored_total=0`）；`%LocalLow%\RoomPreviewV2\backup\preinject\` 有备份。
8. **日志**：发布版默认 0 行 `[PV]`；排障时 `RPV2_LOG=1` 或 `Mods\RoomPreviewV2.log` 空文件重启，首行应出现 `v2_build=... rel=d318`。
9. **装机四步**：备份现役 DLL/源码 → 关游戏（进程占用时覆盖会失败）→ 覆盖 `Mods\RoomPreviewV2.dll` 并核 SHA → 启动看首行 `v2_build=`。只构建不装时不动 Mods。
10. **已知边界**（不属于 bug）：只同步家具摆放与自定义材质（墙纸/地板/天花板/灯光/BGM 不同步）；无主机迁移；Steam lobby 真失效时新客人进不来；host Undo 不含远程操作；4 人（3 guest）满员场景在 d314 后只做过 2 人实测，3 客人并发尚未实测。
