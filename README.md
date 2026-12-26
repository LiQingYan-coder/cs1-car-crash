# Car Crash / 车祸

- [English](#english) — 1. Features · 2. Install · 3. Limits · 4. Next
- [中文](#中文) — 一、功能 · 二、安装 · 三、局限 · 四、下一步

> Cities: Skylines 1.21.2-f5 (offline / non-Steam build). 城市天际线 1.21.2-f5（离线版）. Self-made, personal use. 自制，个人使用。

## English

**Car Crash 0.1.6** — Traffic accidents that only happen where cars really collide: two vehicles whose bodies overlap at the same height while still closing in roll a dice per contact, so crashes cluster where traffic is dense. Minor / medium / severe; the injured or killed person is the real driver, dragged to the curb; ambulance, police and road-maintenance tow trucks park at the roadside.

### 1. Features

- Contact = overlap + same height (no bridge/tunnel pairs) + closing speed above a threshold; chance = base per-mille x speed x congestion x rain/fog x night. No city-wide fixed rate; caps only prevent gridlock.
- Minor: both cars stop with hazard lights, then drive on. Medium: driver injured. Severe: driver killed (corpse flow like Zombie Outbreak, recorded as died at home).
- Identity never changes: the victim is the driver's own citizen ID; helpers (other driver or a passer-by) are only borrowed and handed back.
- Ambulance dispatched straight to the roadside; two paramedics walk over, the stretcher model carries the patient back (vanilla ParamedicAI).
- Road maintenance trucks tow the wrecks (fallback: disaster response, fire, then fade out). Police only for severe accidents.
- All numbers are sliders (Chinese UI, defaults shown), event feed with jump, coloured rings and labels, resizable panel (Ctrl+Shift+K), JSONL trace log.
- Recorded sounds (tyre screech, impact, breaking glass; 16 clips from OpenGameArt, CC0 / CC-BY 3.0, see Sounds/CREDITS.txt), only audible when the camera is zoomed in near the crash. Vanilla bulldoze sound removed from the impact effect.

### 2. Install

Building on section 1, installing is a file copy. Tested on 1.21.2-f5 only.

1. Copy the release folder `CarCrash` (dll + CitiesHarmony.API.dll if present) to `%LOCALAPPDATA%\Colossal Order\Cities_Skylines\Addons\Mods\`.
2. Requires the Harmony mod (CitiesHarmony) unless the mod is read-only.
3. Enable it in Content Manager → Mods. All settings are in Options → Mod Settings and apply immediately.

### 3. Limits

- Version 0.1.0 is compiled and self-checked only, not tested in game yet.
- Speeds in km/h use the TM:PE convention (1 m per vehicle step = 6.25 km/h). Accidents in progress are not saved.

### 4. Next

Report issues with the game's `output_log.txt`; the mod logs with its own prefix.

---

## 中文

**车祸 0.1.6**：只在两车真撞上的地方出车祸：车身重叠、同一高度、还在互相靠近，每次撞上各掷一次骰子，所以车多、穿模多的地方事故多。分轻微、中等、严重；伤员或死者就是事故车里的真实司机，被人拉到路边；救护车、警车、道路养护拖车都停在路边处理。

### 一、功能

- 撞上 = 车身重叠 + 同一高度（排除桥上桥下、隧道）+ 接近速度超过门槛；几率 = 基础‰ × 接近速度 × 拥堵 × 雨雾 × 夜间。没有全城固定频率，上限只防堵死。
- 轻微：两车停住双闪，之后各走各的。中等：司机受伤。严重：司机死亡（照丧尸 mod 的尸体流程，记成死在家里）。
- 身份不变：伤员就是司机本人的市民 ID；帮手（另一辆车的司机或路人）只是临时接管，用完交还原版。
- 救护车直派到路边，两名医护走过去，换成担架模型抬回车上（原版 ParamedicAI）。
- 道路养护车拖走事故车（没有就用灾难救援、消防，再没有就淡出）；警车只出严重事故。
- 所有数值都是滑块（中文设置页，标默认值）；事件播报可跳转；彩色圈和头顶标签；可改大小的面板（Ctrl+Shift+K）；JSONL 行为追踪日志。
- 真实录音音效（急刹、撞击、碎玻璃，共 16 段，来自 OpenGameArt，CC0 / CC-BY 3.0，见 Sounds/CREDITS.txt），只有镜头拉近到事故附近才听得到；撞击特效去掉了原版拆除声。

### 二、安装

承接上一节，安装就是拷文件。只在 1.21.2-f5 上测过。

1. 把发布包里的 `CarCrash` 文件夹（dll，以及附带的 CitiesHarmony.API.dll）拷到 `%LOCALAPPDATA%\Colossal Order\Cities_Skylines\Addons\Mods\`。
2. 需要先装 Harmony（CitiesHarmony），只读类 mod 除外。
3. 在「内容管理器 → 模组」里勾选。设置都在「选项 → 模组设置」，改了立即生效。

### 三、局限

- 0.1.0 只编译和自检过，还没进游戏实测。
- km/h 按 TM:PE 的换算（1 米/车辆步 = 6.25 km/h）。进行中的事故不存档。

### 四、下一步

遇到问题附上游戏的 `output_log.txt`，本 mod 的日志都带自己的前缀。
