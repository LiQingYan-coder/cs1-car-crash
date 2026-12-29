// 模组入口与设置页（全中文；每项标签带默认值，详细说明在鼠标悬停提示里；改了立即生效并存盘）
using CitiesHarmony.API;
using ColossalFramework;
using ICities;
using UnityEngine;

namespace CarCrash
{
    public class Mod : IUserMod
    {
        public string Name => "车祸 CarCrash 0.1.10";
        public string Description => "两车真撞上（车身重叠、同一高度、还在互相靠近）才会掷骰子出车祸；分轻微/中等/严重，伤员由人拉到路边，救护车、警车停在路边处理，事故车到时间冒烟消失。频率按真实时间算，默认每小时约 2 起。Ctrl+Shift+K 开面板。";

        public void OnEnabled() { Settings.Load(); HarmonyHelper.DoOnHarmonyReady(Patches.Apply); }
        public void OnDisabled() { if (C.Loaded) Singleton<SimulationManager>.instance.AddAction(() => C.ClearAll("禁用模组")); if (HarmonyHelper.IsHarmonyInstalled) Patches.Remove(); }

        // 回调一律读写当前 Settings.I（ZombieOutbreak 0.7.13 踩过：捕获局部变量后第一次点不生效）
        static Settings s => Settings.I;
        static void Sv() { Settings.Save(); }

        public void OnSettingsUI(UIHelperBase helper)
        {
            // 0.1.7（用户 2026-12-26「我作为用户不想调那么多东西，字太多了，选项也太多了」）：常用页只留频率一个滑块，其余收进「高级」
            var T = UIx.Tabs(helper, "常用", "高级（一般不用动）");
            UIHelperBase H(int i) => T != null ? T[Mathf.Min(i, 1)] : helper;
            var g = H(0).AddGroup("车祸");
            UIx.Check(g, "启用车祸（关掉立即收尾所有事故）", s.Enabled, b => { s.Enabled = b; Sv(); if (!b && C.Loaded) Singleton<SimulationManager>.instance.AddAction(() => C.ClearAll("关掉总开关")); });
            UIx.Slider(g, "每真实小时大约几起车祸（默认 2；按真实时间算，暂停不计，和游戏倍速、车多车少无关；每起之间随机等平均间隔的 0.5–1.5 倍；0 = 不发生。按以往日志约两成会死人）", 0f, 10f, 0.5f, s.PerHour, v => { s.PerHour = v; Sv(); });
            UIx.Check(g, "撞击音效（急刹、撞击、碎玻璃，真实录音）", s.Sound, b => { s.Sound = b; Sv(); });
            UIx.Slider(g, "音量（默认 0.6）", 0f, 1f, 0.05f, s.Volume, v => { s.Volume = v; Sv(); });
            g.AddButton("恢复默认（面板位置保留；重开设置页可看到新数值）", () => { var o = s; Settings.I = new Settings { PanelX = o.PanelX, PanelY = o.PanelY, PanelW = o.PanelW, PanelH = o.PanelH, PanelCollapsed = o.PanelCollapsed, SettingsVersion = o.SettingsVersion }; Sv(); Debug.Log("[CarCrash] 已恢复默认值"); });

            var tg = H(1).AddGroup("什么算撞上");
            UIx.Slider(tg, "接近速度门槛 km/h（默认 8：两车重叠时还以超过这个速度互相靠近才算撞上）", 1f, 40f, 1f, s.TriggerKmh, v => { s.TriggerKmh = v; Sv(); });
            UIx.Slider(tg, "车身重叠判定 %（默认 90：越小越严）", 40f, 120f, 5f, s.OverlapPct, v => { s.OverlapPct = v; Sv(); });
            UIx.Slider(tg, "同一高度判定 米（默认 2：高度差超过就当桥上桥下）", 0.5f, 5f, 0.5f, s.HeightTol, v => { s.HeightTol = v; Sv(); });
            var cap = H(1).AddGroup("兜底");
            UIx.Slider(cap, "同地点冷却半径 米（默认 150）", 50f, 1000f, 10f, s.CooldownRadius, v => { s.CooldownRadius = v; Sv(); });
            UIx.Slider(cap, "同地点冷却时长 游戏小时（默认 1）", 0f, 12f, 0.25f, s.CooldownHours, v => { s.CooldownHours = v; Sv(); });
            UIx.Slider(cap, "全城同时事故上限（默认 3）", 1f, 20f, 1f, s.MaxActive, v => { s.MaxActive = v; Sv(); });
            UIx.Check(cap, "只在已买的地块里发生（默认开）", s.OnlyOwnedArea, b => { s.OnlyOwnedArea = b; Sv(); });
            UIx.Check(cap, "接受别的模组送来的伤亡（默认开：如驾驶任务直升机枪击的伤者/死者、被打坏的车，按车祸同样的流程叫救护车/灵车/警车、坏车冒烟消失；关掉由对方模组自己简化处理）", s.AcceptExternal, b => { s.AcceptExternal = b; Sv(); });
            UIx.Slider(cap, "外部伤亡同时进行上限（默认 8：单独计数，不占上面的全城同时事故上限；超过时由对方模组自己简化处理）", 1f, 30f, 1f, s.ExtMaxActive, v => { s.ExtMaxActive = v; Sv(); });
            UIx.Slider(cap, "每起事故最长持续 游戏小时（默认 2：到时间伤员回家、死者记在家里）", 0.25f, 12f, 0.25f, s.MaxHours, v => { s.MaxHours = v; Sv(); });
            UIx.Slider(cap, "中等/严重事故车停多久后消失 游戏小时（默认 0.5：冒烟淡出，不派拖车）", 0.1f, 3f, 0.1f, s.WreckHours, v => { s.WreckHours = v; Sv(); });

            var lv = H(1).AddGroup("分级（按接近速度两道门槛）");
            UIx.Slider(lv, "门槛 1 km/h（默认 25：低于它 = 轻微，两车停住双闪后各走各的）", 5f, 80f, 1f, s.Level1Kmh, v => { s.Level1Kmh = v; Sv(); });
            UIx.Slider(lv, "门槛 2 km/h（默认 50：门槛 1 到 2 = 中等，司机受伤；超过 = 严重，司机死亡）", 10f, 120f, 1f, s.Level2Kmh, v => { s.Level2Kmh = v; Sv(); });
            UIx.Check(lv, "大车参与或雨雾天提一级（默认开）", s.BumpUp, b => { s.BumpUp = b; Sv(); });
            UIx.Slider(lv, "多长算大车 米（默认 9：公交、货车一类）", 6f, 20f, 0.5f, s.BigCarLen, v => { s.BigCarLen = v; Sv(); });
            UIx.Slider(lv, "轻微事故停多久 游戏小时（默认 0.25：之后两车自己开走）", 0.1f, 3f, 0.1f, s.MinorHours, v => { s.MinorHours = v; Sv(); });
            UIx.Slider(lv, "相撞后车头甩出的角度 度（默认 30；被追尾的车甩一半）", 0f, 90f, 5f, s.SpinDeg, v => { s.SpinDeg = v; Sv(); });
            UIx.Slider(lv, "相撞后滑行：每车辆步保留的速度比例（默认 0.6，越小停得越快）", 0.3f, 0.95f, 0.05f, s.BrakeKeep, v => { s.BrakeKeep = v; Sv(); });
            UIx.Slider(lv, "相撞后最多滑多远 米（默认 2；两车按撞在一起后的共同速度滑，对撞基本原地停，追尾一起往前蹭一点；0 = 立刻停）", 0f, 10f, 0.5f, s.SlideMax, v => { s.SlideMax = v; Sv(); });
            var hp = H(1).AddGroup("伤员/死者（都是事故车里的真实司机，身份不变）");
            UIx.Slider(hp, "找帮手的范围 米（默认 40：优先另一辆车没受伤的司机，其次这个范围内的路人，都没有就自己慢慢挪）", 10f, 100f, 5f, s.HelperRadius, v => { s.HelperRadius = v; Sv(); });
            UIx.Slider(hp, "拉人到路边的速度（步速的倍数，默认 0.5；没帮手时再减半）", 0.2f, 1f, 0.05f, s.DragSpeed, v => { s.DragSpeed = v; Sv(); });
            UIx.Slider(hp, "帮手和医护的步行速度倍率（默认 1）", 0.5f, 2f, 0.1f, s.WalkSpeed, v => { s.WalkSpeed = v; Sv(); });
            UIx.Slider(hp, "帮手拉到路边后守多久 游戏小时（默认 0.3；救护车先到就先走）", 0f, 2f, 0.05f, s.HelperWaitHours, v => { s.HelperWaitHours = v; Sv(); });
            UIx.Slider(hp, "不派灵车时，死者在路边躺多久 游戏小时（默认 0.5；之后记成死在家里，原版灵车去家里拉）", 0.05f, 3f, 0.05f, s.CorpseHours, v => { s.CorpseHours = v; Sv(); });
            UIx.Slider(hp, "伤员最长等救护车 游戏小时（默认 3：超时自己起身回家，原版当在家生病处理）", 0.5f, 12f, 0.5f, s.InjuryWaitHours, v => { s.InjuryWaitHours = v; Sv(); });

            var rs = H(2).AddGroup("派哪些车（都从最近、有空车的站直派，停在路边，不横在路中间）");
            UIx.Check(rs, "中等事故派救护车（默认开；医护 2 人下车抬担架）", s.SendAmbulance, b => { s.SendAmbulance = b; Sv(); });
            UIx.Check(rs, "严重事故派灵车到路边（默认开；殡葬人员 2 人下车收殓，开回墓地/火葬场）", s.SendHearse, b => { s.SendHearse = b; Sv(); });
            UIx.Slider(rs, "死者最长等灵车 游戏小时（默认 3；等不到就记成死在家里，原版灵车去家里拉）", 0.5f, 12f, 0.5f, s.HearseWaitHours, v => { s.HearseWaitHours = v; Sv(); });
            UIx.Check(rs, "严重事故派一辆警车维持现场（默认开）", s.SendPolice, b => { s.SendPolice = b; Sv(); });
            UIx.Check(rs, "中等事故也派警车（默认关）", s.PoliceMedium, b => { s.PoliceMedium = b; Sv(); });
            UIx.Slider(rs, "派车最远距离 米（默认 5000）", 500f, 20000f, 100f, s.DispatchDist, v => { s.DispatchDist = v; Sv(); });
            UIx.Slider(rs, "派不出车时隔多久再试 游戏小时（默认 0.25）", 0.05f, 2f, 0.05f, s.RetryHours, v => { s.RetryHours = v; Sv(); });
            UIx.Slider(rs, "在途最长 游戏小时（默认 1.5：超时放弃这辆车，换一辆再派）", 0.25f, 6f, 0.25f, s.EnrouteHours, v => { s.EnrouteHours = v; Sv(); });
            UIx.Slider(rs, "警车到场半径 米（默认 40：开进这个范围就由本模组接管靠边）", 10f, 150f, 5f, s.ArriveRadius, v => { s.ArriveRadius = v; Sv(); });
            UIx.Slider(rs, "救护车接管距离 米（默认 15：离伤员这么近时接管停到路边）", 5f, 60f, 1f, s.AmbStopDist, v => { s.AmbStopDist = v; Sv(); });
            UIx.Slider(rs, "救援车离现场超过多少米算没到 米（默认 60：开到路线终点或被原版改成回站时，比这远就从当前位置重新寻路到现场，人员不下车走过去；近就直接开到伤员旁边靠边）", 20f, 300f, 10f, s.FarPark, v => { s.FarPark = v; Sv(); });
            UIx.Slider(rs, "同一起事故同一种车最多失败几次（默认 3：之后不再派这种车，事件播报里说明）", 1f, 10f, 1f, s.MaxFails, v => { s.MaxFails = v; Sv(); });
            UIx.Slider(rs, "医护到伤员身边后抢救多久 游戏小时（默认 0.1）", 0.02f, 1f, 0.02f, s.TreatHours, v => { s.TreatHours = v; Sv(); });
            UIx.Slider(rs, "全城事故用车上限（默认 12：防止全城的车都挤到一个路口）", 1f, 60f, 1f, s.MaxRescue, v => { s.MaxRescue = v; Sv(); });
            UIx.Slider(rs, "靠边程度 米（默认 1：没有停车道时，在最外侧车道上再往人行道一侧挪多少）", 0f, 3f, 0.1f, s.ParkNudge, v => { s.ParkNudge = v; Sv(); });

            var fb = H(4).AddGroup("玩家看得见的反馈");
            UIx.Check(fb, "事故点画圈（默认开；黄=轻微 橙=中等 红=严重）", s.Rings, b => { s.Rings = b; Sv(); });
            UIx.Slider(fb, "圈的半径 米（默认 12）", 4f, 40f, 1f, s.RingSize, v => { s.RingSize = v; Sv(); });
            UIx.Check(fb, "头顶文字标签（默认开）", s.Labels, b => { s.Labels = b; Sv(); });
            UIx.Slider(fb, "最多同时显示几个标签（默认 30）", 5f, 100f, 5f, s.LabelMax, v => { s.LabelMax = v; Sv(); });
            UIx.Slider(fb, "标签显示距离 米（默认 800，离镜头）", 100f, 3000f, 50f, s.LabelDistance, v => { s.LabelDistance = v; Sv(); });
            UIx.Check(fb, "面板事件播报（默认开；点一条跳过去）", s.Feed, b => { s.Feed = b; Sv(); });
            UIx.Check(fb, "严重事故发推特小鸟（默认关：消息会跟存档一起保存，禁用本模组后读这种存档有风险，存档前本模组会尽量删掉自己的消息）", s.Chirp, b => { s.Chirp = b; Sv(); });
            UIx.Check(fb, "出事自动跳镜头（默认关）", s.AutoJump, b => { s.AutoJump = b; Sv(); });
            UIx.Slider(fb, "能听到的距离 米（默认 500；近看时只听画面里的）", 50f, 2000f, 50f, s.SoundDistance, v => { s.SoundDistance = v; Sv(); });
            UIx.Slider(fb, "镜头拉远多少米后听不到（默认 700）", 100f, 3000f, 50f, s.SoundMaxZoom, v => { s.SoundMaxZoom = v; Sv(); });
            UIx.Slider(fb, "两次撞击声最短间隔 秒（默认 0.8）", 0.2f, 10f, 0.1f, s.SoundGap, v => { s.SoundGap = v; Sv(); });
            UIx.Check(fb, "原版特效：撞击扬尘、冒烟、淡出（默认开；只要画面，不放原版声音）", s.Effects, b => { s.Effects = b; Sv(); });
            UIx.Slider(fb, "事故车冒烟间隔 游戏小时（默认 0.1）", 0.02f, 1f, 0.02f, s.SmokeHours, v => { s.SmokeHours = v; Sv(); });

            var tl = H(5).AddGroup("工具与诊断");
            UIx.Check(tl, "行为追踪日志（默认开；写到 CarCrashTrace 文件夹，给排查用）", s.Trace, b => { s.Trace = b; Sv(); });
            UIx.Check(tl, "定期诊断写进游戏日志（默认开；补丁命中次数、撞上次数、事故数）", s.DiagLog, b => { s.DiagLog = b; Sv(); });
            tl.AddButton("面板位置和大小复位（拖丢了时用）", () => { s.PanelX = 80f; s.PanelY = 140f; s.PanelW = 380f; s.PanelH = 560f; s.PanelCollapsed = false; Sv(); CPanel.ResetPos(); });
            tl.AddButton("把当前事故写进日志", () => Debug.Log(C.Summary()));
        }
    }
}
