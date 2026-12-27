# ShrinkCart 架构

本文说明 ShrinkCart 0.3.1 起的架构：每一层负责什么、运行时各部分怎样协作、出错时怎样降级，以及扩展时要改哪些地方。
外部契约与内部接口签名见 [INTERFACES.md](INTERFACES.md)，环境搭建、更新流程与测试矩阵见 [MAINTENANCE.md](MAINTENANCE.md)，通用开发规则见 [REPO_Mod_Development_Guidelines.md](REPO_Mod_Development_Guidelines.md)。

## 1. 目标与非目标

**目标**

- 物品放进 C.A.R.T / 购物车后缩小，真正离车后恢复；按分类使用不同倍率。
- 可选的附加玩法：玩家站车循环缩放、死亡头颅进车缩小、敌人进车秒杀、车类物品不计入车内（车套车拦截）。
- 联机时只由主机做决策，缩放结果由 ScalerCore 同步。
- 可验证：游戏或依赖更新导致的断裂，要在构建期或启动时被发现，并且只影响对应功能。
- 单次稳定进车信号只做常数次查找。扫描完成后按车处理，动态分类不新增场景遍历。

**非目标**

- 缩放过程中的尺寸、质量、碰撞体、音频和缩放同步交给 ScalerCore。
- 不在客户端做任何缩放决策，也不修改其他玩家的配置。
- 不修改游戏程序集，不发布游戏文件。

## 2. 运行环境与依赖

| 组件 | 版本 | 说明 |
|---|---|---|
| R.E.P.O. | v0.5.4（Unity 6000.3，Mono） | 编译时引用本机游戏的 `Assembly-CSharp.dll`（publicize 后的副本只在 `obj/`） |
| BepInEx | 5.4.23（BepInExPack 5.4.2305） | 插件入口、配置文件、日志 |
| HarmonyX | 2.9 | 运行时补丁（由 BepInEx 提供） |
| ScalerCore | ≥ 1.1.2 | 全部缩放行为与联机同步，行为契约见 [INTERFACES.md §3](INTERFACES.md#3-scalercore-契约) |
| REPOConfig | ≥ 1.4.0（`REPOModding-REPOConfig`） | 游戏内配置界面；ShrinkCart 不调用它的 API，只遵守它的显示约定 |
| MenuLib | ≥ 2.7.0（`REPOModding-MenuLib`） | 安装清单直接声明，REPOConfig 负责运行时依赖检查 |
| 构建 | .NET SDK 10，目标 `netstandard2.1` | 单元测试 `net472`，构建工具 `net10.0` |

## 3. 网络模型

```mermaid
flowchart LR
    subgraph Host["主机 / 单机（装有 ShrinkCart）"]
        T[车内信号<br/>trigger + 原版扫描] --> D[ShrinkCart 决策<br/>缩小 / 恢复 / 秒杀]
        D --> SC[ScalerCore<br/>DispatchShrink / Expand]
        D --> EH[EnemyHealth.Hurt]
    end
    SC -- ScalerCore RPC --> C1[客户端 ScalerCore<br/>应用缩放]
    EH -- 游戏自己的同步 --> C2[客户端]
    subgraph Client["客户端"]
        C1
        C2
        VB[ValuableBoxSupport<br/>为代币箱挂 ScaleController]
    end
```

- **决策只在主机执行**。先用 `SemiFunc.IsMasterClientOrSingleplayer()` 核验主机，联机再核对 Photon 房间实例和本地玩家编号。轮询抛错时暂停玩法、恢复和通知，保留原任期记录。确认失权、换房或本地玩家编号变化后，旧任期结束，即使本机又是主机也要重新激活。
- **状态只通过同步通道改变**：
  - 缩放由 ScalerCore 在主机派发，再通过它自己的 RPC 同步；
  - 秒杀调用游戏自己的 `EnemyHealth.Hurt`；
  - ShrinkCart 不发送自己的网络消息。
- **所有端都运行的部分**：
  - 车辆登记表：只是被动字典，客户端不使用。
  - `ValuableBoxSupport`：为代币箱挂上 `ScaleController`。ScalerCore 不会为代币箱创建控制器，客户端没有控制器就无法接收代币箱的缩放同步。
- **安装要求**：
  - 主机必须安装。
  - 客户端建议安装。没装 ShrinkCart 的客户端看不到代币箱的缩放，其他对象的缩放仍由 ScalerCore 同步（客户端需要装有 ScalerCore）。
  - 客户端自己的配置不影响主机的决策。

## 4. 分层与依赖

依赖只能从上往下指，箭头表示"引用"：

```mermaid
flowchart TD
    Patches["Patches<br/>Harmony patch 类，只转发"] --> Bootstrap
    Bootstrap["Bootstrap 与根命名空间<br/>Plugin · ShrinkCartApi · PatchInstaller · ShrinkCartRuntime · CargoPhysicsStep"] --> Features
    Features["Features<br/>ItemShrink · CargoTransport · CartNestingGuard · EnemyCrush · DeadHeadShrink · PlayerScaling · CartObservationRouter · CartPresenceObserver"] --> Scaling
    Scaling["Scaling<br/>ScalerCoreGateway · ScaleOwnership · ScaleOptionsFactory · ValuableBoxSupport"] --> Game
    Game["Game<br/>GameAccess · GameAccessSelfCheck · CartRegistry · CartMotion · ObjectClassifier · InvalidationQueue · 检测器"] --> Config
    Config["Config<br/>ConfigSchema · LocalizedConfigBinder · RawConfigAccess · ConfigMigrator · ModConfig"] --> Core
    Core["Core<br/>ModLifecycle · IFeature · FeatureAvailability · Authority · ModLog · DebugCounters"] --> Domain
    Domain["Domain（纯逻辑）<br/>PresenceTracker · ScanCadence · PlayerCycle · RetryCooldown · ObjectNames · MathUtil"]
```

图中只画了相邻层，跨层向下引用同样允许，例如 Features 可以直接引用 Domain。

| 规则 | 保证方式 |
|---|---|
| 依赖只指向同层或更低层；新增命名空间必须先登记层次 | `BuildTools validate`（`LayerRules`） |
| Domain 只使用 BCL | `BuildTools validate`；单元测试以源码链接方式编入 Domain |
| Config 只使用 BCL 与 BepInEx | `BuildTools validate`；单元测试以源码链接方式编入 Config |
| 只有 `ScalerCoreGateway` 调用 `ScaleManager`，禁止调用其 `Force*` 成员 | `BuildTools validate` |
| v1 的公开签名、只读快照与枚举数值保持兼容 | `BuildTools validate` 对照 [公开成员清单](../tools/ShrinkCart.BuildTools/PublicApi.v1.txt)，行为由运行时测试覆盖 |
| 对游戏非公开成员的访问只在 `GameAccess` 中，且与 `[GameMember]` 声明一致 | `BuildTools validate` + 启动自检 |
| 每个 patch 类位于 `ShrinkCart.Patches`，带 `[PatchFeature]`，目标唯一且参数可注入 | `BuildTools validate` |
| 不对 `UnityEngine.Object` 使用 `?.` / `??` / `is null` | Microsoft.Unity.Analyzers（UNT0007/0008/0029 为编译错误） |

## 5. 启动流程

`Plugin.Awake` 依次执行：

1. `ModLog.Initialize`：初始化日志，调试开关读取配置。
2. `ModConfig.Bind`：绑定配置并执行迁移，详见 §6。
3. `GameAccessSelfCheck.Run`：按 `[GameMember]` 声明核对游戏成员；缺失或类型变化的成员所属功能会被标为不可用。
4. `ValuableBoxSupport.RegisterHandler`：向 ScalerCore 注册代币箱 handler；失败时 `ValuableBoxSupport` 不可用。
5. `PatchInstaller.Install`：逐个 patch 类调用 `harmony.CreateClassProcessor(type).Patch()`；某个类失败时，它 `[PatchFeature]` 所属的功能不可用。
6. 创建 `ShrinkCartRuntime`（组合根），赋给 `ShrinkCartRuntime.Current`。
7. 输出启动摘要（一条 Info）：补丁安装数、缺失成员数、配置语言、不可用的功能及原因。

任一步骤抛出异常时，`Current` 保持为 `null`，插件整体停用：所有 patch 放行原版逻辑，并记录一条 Error。

## 6. 配置子系统

配置只使用 BepInEx 的公开 API，不再反射访问 `OrphanedEntries`。

**事实基础**（BepInEx 5.4.x）：

- 插件 `Awake` 时，文件里的值还在 ConfigFile 的孤儿条目中，`TryGetEntry` 只能查到已绑定的条目，所以读不到它们。
- `Bind` 会把孤儿值取进已绑定条目；`Remove` 只删除已绑定条目。
- 插件的 ConfigFile 构造时不写文件，所以在 `Bind` 之前检查 `File.Exists` 可以判断是否首次安装。

`ModConfig.Bind` 的步骤：

1. 记录 cfg 文件此前是否存在（用于判断首次安装），并在绑定期间设置 `SaveOnConfigSet = false`。
2. `RawConfigAccess.TryTake` 读出并删除存储的 `ConfigSchemaVersion`。做法是先用哨兵默认值 `Bind<string>` 读出原文，再 `Remove`。
3. 如果是升级（文件已存在且版本低于当前版本），先备份 cfg。
4. 读出配置语言，再由 `LocalizedConfigBinder` 按 `ConfigSchema` 的顺序绑定全部配置项：
   - 当前语言的键优先，另一种语言的键兜底，另一种语言的键随后被删除，所以切换语言不会丢值；
   - 绑定时传入的默认值总是声明的默认值。
5. `ConfigMigrator.ApplyRenamesAndCleanup`（每次启动都执行，幂等）：
   - 旧键继承：只有新键在 cfg 中没有值时才继承；
   - 删除废弃键。
6. 如果是升级，执行 `ConfigMigrator.MigrateToCurrent`，即一次性迁移：
   - 速度无条件统一为默认值；
   - 仍停在历史默认值的数值项升级为当前默认值。原因是 BepInEx 不会让已写入的值跟随默认值变化，早期安装、从没改过的玩家会一直停在旧默认值上。
7. 写入当前 schema 版本（该条目对 REPOConfig 隐藏）。
8. 数值规整为两位小数，并挂上写回时的规整处理，用来吸收滑条的浮点误差。
9. 挂上 `SettingChanged → ScalingConfigVersion++`，再统一保存一次。

## 7. 运行时模型

### 7.1 组合根与生命周期

`ShrinkCartRuntime` 持有全部服务与功能实例。patch 只通过 `ShrinkCartRuntime.Current` 调用它暴露的入口。

`ModLifecycle` 是唯一的生命周期编排者。每帧（`Plugin.Update`）执行：

1. `Authority.Poll` 按未缩放时间每 0.25 秒核验主机。首次异常在下一帧复核，持续异常沿用原间隔。获得权限时补登记现有车辆。写入和派发前还须即时核验，公开查询只读当前权限。
2. 对每个功能计算：

   ```text
   desired = 是主机 && 总开关「启用 ShrinkCart」 && 功能可用（含依赖） && 功能自己的配置开关
   ```

3. desired 由假变真时调用 `Activate`，由真变假时调用 `Deactivate(reason)`，reason 见下表。
4. 对已激活的功能调用 `Tick(now)`。节奏由功能自己决定，例如物品维护按 `ScanCadence`，玩家检测按「玩家检测间隔」。
5. 功能启停时才更新路由开关。主机重试到期的恢复操作，并处理进入本批时已入队的变化。失去权限时清空队列、待恢复记录和分类缓存。
6. `ShrinkCartRuntime` 每秒清理一次已销毁的车（`CartRegistry.Prune`，并发出 `CartRemoved` 事件）。开启调试日志时，每 10 秒输出一次热路径计数。若有订阅者，最后派发进出车通知。

| 功能 | 自己的配置开关 | 依赖 |
|---|---|---|
| ItemShrink | 启用购物车缩小 | Core, CartObservation |
| CargoTransport | 随购物车缩小启停 | Core, CartObservation, ItemShrink |
| CartNestingGuard | 阻止车类物品计入车内 | Core, CartObservation |
| EnemyCrush | 敌人进车秒杀 | Core, CartObservation |
| DeadHeadShrink | 启用购物车缩小 && 启用死亡头颅进车缩小 | Core, CartObservation |
| PlayerScaling | 启用购物车缩小 && 启用玩家缩放 | Core, CartObservation |
| ValuableBoxSupport | 所有端挂载箱子控制器，独立于主机功能开关 | 无 |
| DynamicValuables | 贵重物启动时通知主机刷新 | Core, CartObservation |
| ObjectRetirement | 物理根销毁时清理同一实例的本地记录 | Core, CartObservation |

`ValuableBoxSupport` 不受总开关控制，因为它自己不缩放任何东西，只让 ScalerCore 能处理代币箱。

| 事件 | 来源 | 行为 |
|---|---|---|
| 获得主机权限 | `Authority` 状态变化 | `CartRegistry.RegisterExisting()`，然后按 desired 激活功能 |
| 失去主机权限 | `Authority` 状态变化 | `Deactivate(AuthorityLost)`：只丢弃状态并放弃所有权，不恢复（客户端无法派发缩放） |
| 开关切换 | desired 变化 | `Deactivate(Disabled)`：恢复该功能施加的全部缩放 |
| 功能不可用 | 依赖失效或运行期异常 | `Deactivate(Unavailable)`：尽力恢复后停用 |
| 换关 | `RunManager.ChangeLevel` 的 Prefix | 已激活的功能执行 `ResetForLevel`（恢复并清空本关状态，保持激活）；然后清空车辆登记、分类缓存和计数器 |
| 卸载 | `Plugin.OnDestroy` | `Deactivate(Shutdown)`（恢复全部）→ `Current = null` → `UnpatchSelf` |

### 7.2 观察管线

游戏给出两类"车内"信号，由 `CartObservationRouter` 分发给各功能。

**trigger 在场信号**：`PhysGrabInCart.Add(PhysGrabObject)`

- 调用来源是车内 trigger 的 `OnTriggerStay`。原版只在主机上调用，频率为每个物理帧 × 每个未休眠的物体。
- Prefix 在车套车拦截生效时读取物体记录，通过 `__state` 复用。只拦截车类，不改列表。
- Postfix 检查 `__runOriginal`。被任何前置补丁取消的调用都不构成进车信号。没有车内功能激活且没有可用的事件订阅时直接返回。
- 正常调用在物理根和刚体引用一致时复用记录。已跟踪物品通常只刷新在场信号。有待确认的变化时先核对自有记录，再按新的合法分类处理。死亡头颅只按原版扫描结果缩小。

**原版扫描完成**：`PhysGrabCart.ObjectsInCart()`

- 这个方法每帧都会被调用。但原版只有在 12 m 内有玩家、并且 `objectInCartCheckTimer ≤ 0` 时，才真正扫描一次，扫描后把计时器重置为 0.5 秒。
- **Prefix**：有车内功能激活或可用的事件订阅时，记录 `__state = 计时器 ≤ 0`。
- **Postfix**：只有 `__runOriginal` 和 `__state` 均为真、并且计时器已经变为 `> 0` 时才处理，也就是原版刚完成一次真实扫描。处理顺序：
  1. 开启防套车时，先复核到期的分类，再从 `itemsInCart` 移除车类物体，按差值修正数量、总价和价格屏。
  2. `BeginScan` 只给当前车已有的记录标记这一轮扫描。
  3. 逐个核对本车实际扫描到的物品。缺少可复用的记录时补做分类检查，再分发在场信号。
  4. `EndScan` 只处理该车在本轮未见的记录。缩放回调中嵌套的另一辆车的扫描使用独立标记。同车嵌套则合并已见物品，等最外层结束才判定缺席。

**离车判定**（`PresenceTracker`，纯逻辑）：

```mermaid
sequenceDiagram
    participant Scan as 原版扫描（每车约 0.5 秒一次）
    participant PT as PresenceTracker
    participant Tick as 功能 Tick（每帧）
    Scan->>PT: BeginScan(车) / TryMarkSeen(物品) / EndScan(车)
    Note over PT: 属于该车但本轮未见 → 开始计离车时间<br/>任何在场信号 → 清除计时
    Tick->>PT: HasDue(防抖时间)（O(1)）
    PT-->>Tick: 有到期对象时 CollectDue 返回它们
    Tick->>Tick: 通过网关恢复（只恢复自己的缩放）
    Note over Scan,PT: 附近没有玩家 → 原版不扫描 → 物品保持冻结，不会被误恢复<br/>车被销毁 → 该车上的物品开始计时
```

物品离车后多久恢复（与 0.2.x 相同）：

```text
恢复延迟 = 距下一次真实扫描的时间（0–0.5 s） + 「离车防抖延迟」（默认 0.5 s）
         ≈ 默认 0.5–1.0 s，到期即恢复，不受「性能」分组影响
```

0.2.x 的做法是：每帧都把旧的 `itemsInCart` 列表里的物品重新标记为"在车内"，并在最后一次标记之后满防抖时间时准时恢复。0.3.1 在扫描发现物品不在车内时开始计时，同样准时恢复。两者的恢复时刻只差一帧左右，但 0.3.1 不再需要每帧遍历列表。

「性能」分组（`ScanCadence`）只控制其余的周期检查：目标是否销毁、是否被外部恢复、是否被装备，以及头颅是否进入提取点、卡车或不再处于触发状态。间隔如下：

| 当前跟踪数量 | 间隔 |
|---|---|
| 1–6 | 最小间隔 |
| 7–15 | 0.35 s |
| 16–30 | 0.75 s |
| 更多 | 最大间隔 |
| 0（空闲） | 最大间隔 |

- 分档结果最后都会被限制在 [最小间隔, 最大间隔] 之内。
- 关闭动态扫描时，固定使用最小间隔。

### 7.3 各功能

**ItemShrink（物品缩小）**

- 进车时的动态检查：
  - 分类启用；
  - 物体未 dead、未被装备、没有玩家坐在上面（雪地摩托等可乘坐的贵重物）、不是 kinematic；
  - 不在重缩冷却中；
  - 当前物体没有其他来源的活动缩放，首领球也遵守这条规则。
- 通过检查后缩小，并开始跟踪。代币箱需要先确认 `ScaleController` 已就绪。
- 离车满防抖时间：每帧用 `HasDue` 判断，到期即恢复（见 §7.2）。
- 周期检查（按「性能」分组的间隔）依次处理：
  - 目标已销毁：放弃跟踪；
  - 缩放已被 ScalerCore 自行解除（如碰撞恢复）：放弃跟踪，进入重缩冷却，冷却结束后如果仍在车内会再次缩小；
  - 被装备：先恢复；
  - 可乘坐的贵重物：续期禁止乘坐。
- 可乘坐的贵重物（`SemiMounting`）：本地玩家乘坐时模型可能脱离根节点（`meshFollowCamera`），下车归位时按世界尺寸换算，这期间根节点尺寸一变，模型比例就会永久错乱，而且发生在骑手那台机器上，主机修不了。所以：
  - 有人坐着不缩小，下车后等 1.5 秒模型归位再缩小；
  - 缩小、等待恢复重试和恢复动画期间，主机用 `OverrideDisableMounting` 禁止上座，要骑得先拿出车。只有主机能分配座位，所以只在主机设置。

**CargoTransport（运输保护）**

- 单机或房主只跟踪由本模组缩小、带有 `ValuableObject` 的货物，包括怪物珠。物理触发确认在同车连续约 0.3 秒且无人抓取后开始保护。半秒扫描只参与原有的缩放管理，不能单独触发防滑。车与物品一起休眠时保留已确认的状态，唤醒时等到新触发再施力。
- `CargoPhysicsStep.FixedUpdate` 独立安排在较晚的物理更新顺序。每辆车缓存触发盒几何，每个物理步共用一次车身运动采样。移动、转向及短暂制动期间，仅削减高处靠边货物相对车身该点向外的水平速度。质心离开触发盒后不再修正速度。车把、车速、物品位置和垂直速度沿用原版逻辑。
- `CartMotion` 根据相邻物理步的实际水平位移和朝向估算急转程度。车速与转向角速度的乘积达到 9 m/s² 并持续超过约 60 毫秒后逐步增强防滑，约 120 毫秒达到上限。回正后最多用 0.4 秒消退。采样中断、休眠或车身位置突变时重新建立基准。
- 以 20 毫秒物理步为例，常规防滑每步最多削减外滑速度的 80% 或 0.75 m/s，取较小值。急转时只对超过 0.75 m/s 的外滑提高限额，最多为 98% 或 3 m/s。强冲击仍沿用原有排除条件。所有车共用同一套判断，无需识别推车玩家的模组。
- 车内由原版处理普通碰撞。在原版消费待结算破损时，符合条件的货物可获得一帧临时防损。意外离车从最后一次确认在车内起最多保护 5 秒。每次仅在原版计时无效时调用 `OverrideIndestructible`，保留更长的保护、强制销毁规则及爆炸冲量。
- 保护与缩放防抖、离车通知和恢复动画独立。网关确认的正常恢复允许剩余时间继续生效。主动拿取、投掷、换车、外部接管、失权、停用或换关均停止续期。运输组件失效时保留原有缩放和恢复路径。没有新增 RPC、配置项或公开 API。

**CartNestingGuard（车类物品拦截）**

- 车类物体不进入另一辆车的车内列表，也不计入数量和总价，由 `PhysGrabInCart.Add` 的 Prefix 拦截。
- 车类包括：购物车、小推车、载具、C.A.R.T. Cannon / Laser，以及 itemType 为 cart / vehicle / pocket_cart 的物体。
- 分类等待重读或队列已满时，进车前置单独核对车类标记。连续通知仍合并为一个队列槽。新通知会撤销前一次防套车判断，即使同批内已经进过车。只有实际执行完的进车才能在没有新变化时复用放行结果，被其他补丁取消的前置检查不算确认。真实扫描计价前按最新标记再核对。这里不会消费提前重读额度，也不能批准缩放或伤害。
- 原版扫描完成后，先复核本轮到期的分类变化，再清理车类并按差值修正 `itemsInCartCount` 和 `haulCurrent`。金额按原版的 `(int)dollarValueCurrent` 计算，然后刷新价格屏。若读取某件物品的价格抛出异常，保留原版对该项的统计，继续核算其他物品。
- 若本次未删项，路由复用清理时查到的记录，逐件核对根和刚体，用后清空引用。删项或根不匹配时按实际列表重查。

**EnemyCrush（敌人进车秒杀）**

- 敌人（或敌人刚体）进车时调用 `EnemyHealth.Hurt`。伤害取当前血量和基础血量的较大者加一，上限为 `int.MaxValue`。伤害处理抛出异常时也保留本次冷却。
- 敌人死亡后，游戏可复用同一实例重生（`OnSpawn` 重置血量和 `dead`）。未确认死亡的伤害请求按敌人 ID 和生命组件引用冷却 1 秒。确认死亡后依靠死亡标记防止重复命中，重生后再次进车即可触发，不按怪物类型限次。
- 调用前先检查 `dead`、`healthCurrent` 和主机权限。调试日志只在 `dead` 已确认时报告死亡，保留游戏和外部伤害保护。

**DeadHeadShrink（死亡头颅）**

- 已触发的头颅出现在原版扫描结果中时缩小，复用 `PresenceTracker` 判定离车。
- 以下情况会恢复：
  - 离车满防抖时间；
  - 进入提取点或卡车；
  - 不再处于触发状态；
  - 复活前（`PlayerDeathHead.Revive` 的 Prefix）。即使头颅功能或总开关已关闭，也会在核对物理身份、主机和控制器后重试该头颅尚未完成的恢复。
- 缩小时临时打开 ScalerCore 的 `AllowDeadHeads`，调用结束后立即还原，见 §8。

**PlayerScaling（玩家站车循环）**

- 主机按「玩家检测间隔」检测每个玩家是否站在正式购物车（不含小推车）底面投影的中心区域。中心区域为水平方向的 45%，并有最小半宽。
- 状态机 `PlayerCycle` 如下：

```mermaid
stateDiagram-v2
    [*] --> Normal
    Normal --> Shrunk: 站满触发时间 且 NextIsGrow = false<br/>ApplyShrink 成功
    Normal --> Grown: 站满触发时间 且 NextIsGrow = true<br/>ApplyGrow 成功
    Shrunk --> Normal: 站满触发时间 → Restore 成功<br/>或 缩放被外部解除（NextIsGrow = true）
    Grown --> Normal: 站满触发时间 → Restore 成功<br/>或 缩放被外部解除（NextIsGrow = false）
```

- 每次进入车范围只触发一次，离开车范围后才会重新计次。
- 在「离车判定宽容时间」内短暂离开（跳起、踩到货物）不算离开。
- 离开中心区域会重置站立计时。

**ValuableBoxSupport（代币箱支持）**

- 在所有端的 `PhysGrabObject.Start` 和 `ItemValuableBox.Start` 之后，为代币箱本体挂上 `ScaleController`。两个 hook 互为兜底，因为两者 `Start` 的先后顺序不固定。
- 同时注册一个优先级为 -10 的空 `IScaleHandler`，作用是让 ScalerCore 认领代币箱；缩放行为本身仍由 ScalerCore 的通用逻辑处理。
- 外观箱由 ScalerCore 自己的 CosmeticHandler 处理，这里只等待它的控制器就绪。

## 8. 缩放所有权与 ScalerCore 网关

### 8.1 记录与确认

`ScalerCoreGateway` 统一调用 `ScaleManager`。只有未缩放、控制器属于目标本体、当前仍为主机时才可调用 `ApplyIfNotScaled`。调用成功后还要确认同一控制器已经缩放，且选项与请求一致，才创建 `OwnedScale`。车内物品、代币箱和头颅逐项核对两个受测核心版本提供的 `ScaleOptions`，玩家沿用原来的核对范围。升级核心时需要同步检查新增字段和测试替身。

目标的 Unity ID 只负责查表。实际写入还要核对登记记录、目标引用、控制器和本次观测的物理根与刚体。未登记的活动缩放一律交由外部控制者管理，包括未上锁的缩放枪效果和被锁定的首领球。参数变化和 `RejectExternalApply` 可以否决本地记录。ScalerCore 1.1.1 和 1.1.2 没有会话唯一标识，因此无法识别两次核对之间在同一控制器上使用相同参数完成的瞬间替换。

网关发现同根控制器已有活动缩放时，把它交给物品功能作跳过提示。重复触发只看提示是否仍活动，解除或销毁后下次触发立即重查。真实扫描与刷新后的角色复核会绕过提示。该提示不能授权施加、恢复或修改选项，物体退役、停用和换关都会清理它。

### 8.2 恢复和失效

1. 离车、装备、复活或关闭功能时，移除对应的在场跟踪。网关继续持有待核验的缩放记录。
2. 仍持有控制权时，基于当前选项更新恢复速度、闪光和震动。`UpdateOptions` 成功后，车内物体只记录本次请求写入的选项，再核对控制器与主机权限后调用 `Restore`。这样，玩家修改恢复速度不会打断恢复重试，回调中第三方的改写也不会被当前记录认领。确认同一控制器退出活动缩放后释放记录。
3. 读取失败、调用被拒绝或恢复静默跳过时，保留仍匹配的记录。按 0.25、0.5、1、2 秒的间隔退避，后续每 2 秒重试。可乘坐物品的上座保护覆盖等待与恢复动画。功能开关关闭后，主机仍可完成已请求的恢复。
4. 离车恢复派发期间或失败后，合格的真实回车信号可沿用同根、同控制器、同选项的缩放。即使进车发生在 `UpdateOptions` 的同步回调内，旧写入和重试也会随旧记录失效。头颅还须由真实扫描确认同一头颅。复活时重新确认物理根实际关联的头颅，允许组件已替换。复活和功能停用的恢复不可撤销。回车恰逢分类待重读时，可使用本批剩余的普通提前复核名额。名额不足时最多额外等待一次扫描窗口（0.55 秒），没有新信号则继续恢复。
5. 外部接管、对象销毁或物理根替换时只丢弃旧记录。收到 `ObjectRespawned` 时立即清理旧目标，防止 ScalerCore 把旧操作重定向到新物体。失去权限后清空本地主机记录。切关和卸载时先复核暂停中的原任期，权限确认后尽力恢复，待办不带入下一关。

网关在缩放、调整倍率和恢复时临时关闭 `NativeSync`，只有缩小死亡头颅时临时打开 `AllowDeadHeads`，均在 `finally` 中还原。质量、抓取、动画、碰撞和 RPC 交给 ScalerCore。详见 [ScalerCore 行为契约](INTERFACES.md#33-shrinkcart-依赖的-scalercore-行为)。

### 8.3 动态物品与公开接口

`ObjectClassifier` 只在购物车观察到物品时创建记录。每次新的物理根观测获得独立的 `TrackingId`，用于在场判断和重缩冷却。销毁、重生或刚体替换会使旧记录失效。同一 Unity ID 上的新物体不会继承旧的计时或通知。

- 接入分三层。L0 按原生组件自动识别。L1 用 `TryGetState` 按需读取，或用 `TrySubscribePresence` 和 `UnsubscribePresence` 观察进出车。L2 用单参数 `Invalidate` 提示同一根的属性已变。缩放、重量、伤害、网络和玩家逻辑留在内部。完整约定见 [接口文档](INTERFACES.md#shrinkcartapi-v1)。
- 身份与分类分别维护。仅监听时新根只建身份，查询不创建记录，未分类时两种通知都不触发分类。启用车内玩法时按需更新分类代际，首次观察才读取组件。开启无关功能时保留仍在追踪的物品和头颅，开启防套车需重新确认车类。关闭功能不会丢掉仍需恢复的身份。
- 原生和公开通知共用 `ShrinkCartRuntime.RequestRefresh`。主机只为已有分类的记录排队，每根一槽。当前容量 256，满队也会将旧分类标为不可执行。组件读取失败会退避。普通刷新在更新中重读，不能凭通知制造在场、缩放或伤害。
- 如果同一根在真实信号到来时又有待处理变化，按首次推迟的次序推进可提前重读的范围。两次扫描间的空帧不取消已排到的资格，也不累积额度。当前每批最多 4 次，其中一次留给此前已轮到但错过额度的物体，避免持续触发挤占低频扫描的机会。仅已执行的进车后置或已完成的扫描能使用这些机会。提前读取后保留已有队列槽，后续再次变脏才在更新中重读。容量、名额和时序均为内部参数。
- 首次订阅才创建 `CartPresenceObserver`，最后一人退订时解除车辆清理监听并释放观察器。它用独立的 `PresenceTracker` 复用进车信号和离车防抖规则。外部缩放、分类变化和恢复失败都不改变在车判定。
- 原版遍历只登记在车变化。每轮扫描沿用开始时的观察器，避免中途订阅只看到半份列表。主机在更新末尾逐个检查物理根和权限，再调用订阅者。仅在订阅变化时更新委托快照。权限轮询间隔内若即时核验抛错，暂停当前消息，恢复后从下一位接收人继续。确认失权、换关或最后一人退订会终止当前批次。回调中新入队的事件留给下次更新。
- `ValuableObject.Start` 为已分类的物理根发起局部通知。真实扫描中的兜底探测每个对象最多每秒一次，检查本体贵重组件增减或体型变化。发现变化时完整重读，避免沿用过期的装备和座位信息。无需轮询场景或为断门事件挂补丁。
- 刷新完成后，下一次真实进车或扫描信号才会核对角色及配置。自有物体切换到不同倍率时才调用 `Apply`，同倍率调用会误触恢复。骑乘、下座缓冲和运动学状态仍阻止调整倍率。失去资格时按所有权规则恢复。
- 例如 RecycleDoors 把门转换为贵重物后，按最终的 `volumeType` 分类。ShrinkCart 不改门的价格、耐久或体型，不改变伤害和破碎逻辑。缺少本体控制器的自定义物体可查询到分类，无法派发缩放。

## 9. Hook 频率与开销预算

| Hook | 频率 | 预算 |
|---|---|---|
| `PhysGrabInCart.Add` Prefix | 每个物理帧 × trigger 内每个未休眠物体（仅主机） | 车套车拦截未激活时 O(1) 返回；激活时一次分类缓存查找 |
| `PhysGrabInCart.Add` Postfix | 同上 | 无车内功能和订阅时 O(1) 返回。稳定跟踪时复用记录并刷新在场信号，变化时才重新核对 |
| `PhysGrabCart.ObjectsInCart` Prefix / Postfix | 每帧 × 每辆车（所有端） | 一次计时器读取；只有真实扫描后（约每车每秒 2 次）才遍历 `itemsInCart` |
| `PhysGrabObject.Start` Postfix | 每个物体生成时一次（所有端） | 非代币箱只做一次组件查找链 |
| `ValuableObject.Start` / `PhysGrabObject.OnDestroy` | 每个组件一次 | 只查相关根，已有记录才通知或清理 |
| 失效队列和恢复重试 | 每帧判断有无工作 | 空闲 O(1)，同一记录的通知合并，重试只在到期时检查 |
| `CartPresenceObserver` | 仅在有订阅时跟踪 | 复用物理身份和扫描，稳定在车时只更新已有记录。进出车变化时才调用订阅者，不增加场景搜索或 Harmony 补丁 |
| `PresenceTracker` | 每次确认在车或结束真实扫描 | 缩放路径复用同一跟踪器的有效条目，移除或清空时使引用失效。结束扫描只遍历本车条目。换车和移除用末项填空，均摊 O(1) |
| 其他 hook | 每次换关 / 复活 / 车或代币箱生成时一次 | 可忽略 |
| 离车到期检查 | 每帧 | O(1)：只比较最早离车时间；有对象到期时才遍历 |
| 周期检查 | 按「性能」配置，默认 0.15 s 到 1 s | 与跟踪数量成线性关系，数量多时自动放宽间隔 |

开启「启用调试日志」后，每 10 秒输出一行 `Counters`。预期：

- `classified` 统计新分类和成功刷新的次数。`invalidated`、`coalesced`、`queueFull` 分别统计入队、合并和容量不足。
- `scansProcessed` 约为每辆车每秒 2 次（12 m 内有玩家时）；
- `triggerFastPath` 接近 `triggerCalls`，说明大部分 trigger 调用都走了快路径。

## 10. 故障降级矩阵

功能依赖关系为 `Core ← CartObservation ← {ItemShrink, CartNestingGuard, EnemyCrush, DeadHeadShrink, PlayerScaling, DynamicValuables, ObjectRetirement}`。`ValuableBoxSupport` 独立。首次失败时传播不可用状态，本次加载内各帧直接读结果。

| 故障 | 发现位置 | 影响 | 日志 |
|---|---|---|---|
| 某个 patch 类安装失败（目标改名、签名或参数名变化） | `PatchInstaller` | 该类所属功能及依赖它的功能不可用，其余照常 | Warning `patch X failed: …`，并写入启动摘要 |
| 游戏成员缺失或字段类型变化 | `GameAccessSelfCheck` | 声明中的功能不可用 | Warning `Game member missing/type changed: …`，并写入启动摘要 |
| 功能在 Tick / Activate / patch 转发中抛异常 | `ModLifecycle.ReportFailure` | 该功能被标为不可用，下一帧停用（尽力恢复）；异常不传回游戏 | Error（同一功能、同一上下文只打一次，附堆栈） |
| 共享服务异常（车辆清理、换关重置、获得权限时补登记） | `ModLifecycle` / `ShrinkCartRuntime` | CartObservation 不可用，所有车内功能随之停用 | Error |
| ScalerCore 调用异常 | `ScalerCoreGateway` | 施加失败不创建记录，恢复失败保留记录并重试 | Warning（每种操作只打一次） |
| ScalerCore handler 注册失败 | `ValuableBoxSupport.RegisterHandler` | 代币箱支持不可用 | Warning |
| 主机判定异常 | `Authority` | 即时检查失败时拒绝本次操作，轮询失败时暂停并保留原任期，确认同一任期后继续 | Warning（只打一次） |
| 进出车回调异常 | `CartPresenceObserver` | 继续通知其他订阅者，原有缩放和恢复照常执行 | Warning（同一回调方法只打一次） |
| 可选在场记录读写、扫描或移除异常 | `CartPresenceObserver` | 清空通知记录并保留订阅，后续真实信号重新建立记录。原生观察与玩家功能照常运行 | Warning（一次） |
| 配置绑定或迁移异常 | `Plugin.Awake` | 插件整体停用（`Current = null`，全部 patch 放行） | Error |

构建期的 `BuildTools validate` 会把前两类故障尽量提前到发布之前发现，见 [MAINTENANCE.md](MAINTENANCE.md)。

分类读取失败只标记当前物体，保留上次完整结果并退避 1 秒。失效队列逐项隔离异常，后续物品继续处理。

## 11. 缓存与失效点

| 缓存 | 位置 | 失效或清理时机 |
|---|---|---|
| 对象分类（种类、分类、敌人/头颅/乘坐组件引用、是否商店用品） | `ObjectClassifier` | 物理根、刚体替换、销毁或重生时失效，换关和失去主机权限时清空 |
| 分类倍率与"是否缩小" | `ObjectInfo` | `ScalingConfigVersion` 变化时重算（任意配置变化都会递增） |
| 车辆登记（含延迟解析的 inCart 体积） | `CartRegistry` | 每秒清理已销毁车辆，同 ID 不同引用按换车处理，换关时清空 |
| 主机判定 | `Authority` | 0.25 秒（unscaled time） |
| 重缩冷却 / 秒杀重试冷却 | `RetryCooldown` | 查询时移除过期项，并定期 `Prune`；换关或停用时清空 |
| 所有权 | `ScaleOwnership` | 恢复、放弃跟踪、目标销毁（含玩家离开房间）或失去主机权限时释放；换关时兜底清空 |
| 离车计时 | `PresenceTracker` | 恢复、放弃跟踪、换关或停用时移除 |
| 进出车事件 | `CartPresenceObserver` | 旧物理根失效时丢弃旧事件。换关、失去主机权限、总开关关闭或车内观察不可用时清空记录。卸载清除订阅 |

## 12. 扩展指南

**新增功能**

1. 在 `FeatureId` 中新增值，并同步 `FeatureIds.Count`；在 `FeatureIds.DependenciesOf` 中声明依赖。
2. 在 `Features/` 中实现 `IFeature`：
   - `Deactivate` 必须按 `DeactivateReason` 区分"恢复"和"只放弃"；
   - 所有缩放都经过 `ScalerCoreGateway`。
3. 在 `ShrinkCartRuntime` 中构造并 `Register`。
4. 在 `ConfigSchema` 中新增配置开关，参见下面的"新增配置项"。
5. 更新本文 §7 和 [INTERFACES.md](INTERFACES.md) 的内部接口，在 [MAINTENANCE.md](MAINTENANCE.md) 的测试矩阵中增加对应场景。

**新增 hook**

1. 在 `Patches/` 中新增 patch 类，名称用 `<目标类><目标方法>Patch`。
2. 加上 `[HarmonyPatch(typeof(目标类), nameof(目标类.方法))]`，有重载时写明参数类型。
3. 加上 `[PatchFeature(功能, Frequency = "…", Side = "…")]`，如实写明调用频率和执行端。
4. patch 方法只做转发：
   - `ShrinkCartRuntime.Current` 为 `null` 时放行；
   - 用 `try/catch` 包住，异常调用 `ReportFailure`；
   - Prefix 和 Postfix 之间用 `__state` 传递信息。
5. 高频 hook 必须先做 O(1) 早退。
6. 运行 `build.ps1 -UpdateDocs` 更新 Hook 表。

**访问新的非公开游戏成员**

1. 只在 `GameAccess` 中新增包装方法，加上 `[GameMember(typeof(Owner), "name", typeof(Type), 功能…)]` 和 `[MethodImpl(MethodImplOptions.NoInlining)]`。
2. 运行 `build.ps1 -UpdateDocs`。

**新增配置项**

1. 在 `ConfigSchema` 中按显示顺序新增定义，包括：
   - 稳定 ID 与所属功能；
   - 中英文的分组、键名和描述；
   - 默认值与范围；
   - 引入版本。
2. 在 `ModConfig` 中新增条目字段，在 `BindEntries` 中绑定；数值项要新增 `Safe*` 读取方法。
3. 更新 README 的设置说明，运行 `build.ps1 -UpdateDocs` 更新配置表。新增配置项不需要迁移。

**改名、删除配置项或修改刻度**

1. 改名：在 `ConfigMigrator.LegacyRenames` 中登记。删除：在 `DeprecatedKeys` 中登记。改刻度：提升 `CurrentSchemaVersion`，并在 `MigrateToCurrent` 中按旧版本追加一次性步骤。
2. 在 `tests/fixtures/config` 中增加对应的历史样本，在 `ConfigMigrationTests` 中增加用例。
3. 在 CHANGELOG 中公告一次性迁移的影响。
