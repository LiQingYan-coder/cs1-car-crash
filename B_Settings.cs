// 设置（XML 持久化到 %LOCALAPPDATA%\Colossal Order\Cities_Skylines\CarCrash.xml）与行为追踪日志（JSONL）
using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml.Serialization;
using ColossalFramework;
using ColossalFramework.IO;
using UnityEngine;

namespace CarCrash
{
    public class Settings
    {
        // —— 触发：两车车身重叠 + 同一高度 + 还在互相接近，才算「撞上」；每次撞上各掷一次骰子 ——
        public bool Enabled = true;
        public float TriggerKmh = 8f, OverlapPct = 90f, HeightTol = 2f;
        // 0.1.7（用户 2026-12-26「真实一个小时最多撞一两次」「把车祸发生概率变成一个滑块」）：频率按真实时间（不暂停时）算，
        // 和游戏倍速、车流多少无关。删掉了基础‰、速度指数、拥堵/雨雾/夜间倍率（旧设置文件里这些字段读档时忽略）
        public float PerHour = 2f;
        // —— 兜底（只防堵死，不是频率）——
        public float CooldownRadius = 150f, CooldownHours = 1f, MaxActive = 3f, MaxHours = 2f;
        // —— 分级与伤亡 ——
        public float Level1Kmh = 25f, Level2Kmh = 50f, BigCarLen = 9f, MinorHours = 0.5f, SpinDeg = 30f, BrakeKeep = 0.6f;
        public bool BumpUp = true;
        public float HelperRadius = 40f, DragSpeed = 0.5f, WalkSpeed = 1f, HelperWaitHours = 0.3f, CorpseHours = 0.5f, InjuryWaitHours = 3f;
        // —— 救援派车 ——
        public bool SendHearse = true;   // 0.1.1 灵车开到路边收殓（用户 2026-12-25「司机死路边，灵车为什么去他家呀？」）
        public float HearseWaitHours = 3f;
        public bool SendAmbulance = true, SendPolice = true, PoliceMedium = false;
        // 0.1.7（用户 2026-12-26「统一消失吧，跟拖车、道路养护没关系了」）：不再派拖车，中等/严重事故车停这么久后冒烟消失（旧设置里的 SendTow/NoTowHours/HookHours/TowMeters/TowHours 读档时忽略）
        public float WreckHours = 0.5f;
        // 0.1.8：别的模组（驾驶任务的警直枪）送来的伤员/死者/坏车（M_Api），单独的同时进行上限
        public bool AcceptExternal = true;
        public float ExtMaxActive = 8f;
        public bool OnlyOwnedArea = true;   // 0.1.3（用户 2026-12-25「只发生在我已经买了的地图块里，外边的事别管」）
        public float DispatchDist = 5000f, RetryHours = 0.25f, ArriveRadius = 40f, AmbStopDist = 15f, TreatHours = 0.1f, MaxRescue = 12f, ParkNudge = 1f;
        public float EnrouteHours = 1.5f;
        // 0.1.4（用户 2026-12-26「两车隔着隔离带」「出车失败」）：撞后最多滑多远；路线终点离现场太远就地靠边的距离；同一事故同类车失败几次放弃
        public float SlideMax = 2f, FarPark = 60f, MaxFails = 3f;
        // —— 反馈 ——
        public bool Rings = true, Labels = true, Feed = true, Chirp = false, AutoJump = false, Sound = true, Effects = true, Trace = true, DiagLog = true;
        public float RingSize = 12f, LabelMax = 30f, LabelDistance = 800f, Volume = 0.6f, SoundDistance = 500f, SoundGap = 0.8f, SmokeHours = 0.1f;
        // 0.1.5（用户 2026-12-26「视角拉很远时不能所有碰撞都出声，专注某个区域才听得到」）：镜头拉远超过这个距离就听不到；近处只听得到大致在画面里的
        public float SoundMaxZoom = 700f;
        // —— 面板（运行时状态，不上设置页）——
        public bool PanelCollapsed = false;
        public float PanelX = 80f, PanelY = 140f, PanelW = 380f, PanelH = 560f;
        public int SettingsVersion = 0;
        public static Settings I = new Settings();
        static string FilePath => Path.Combine(DataLocation.localApplicationData, "CarCrash.xml");
        public static void Load()
        {
            try { if (File.Exists(FilePath)) using (var r = new StreamReader(FilePath)) I = (Settings)new XmlSerializer(typeof(Settings)).Deserialize(r); }
            catch (Exception e) { Debug.LogWarning("[CarCrash] 读设置失败，用默认值: " + e.Message); I = new Settings(); }
            Migrate();
        }
        const int CurrentVersion = 3;
        // 以后改默认值时在这里登记「旧默认 → 新默认」：用户没动过（还等于旧默认）的才换
        static void Migrate()
        {
            var s = I; if (s.SettingsVersion >= CurrentVersion) return;
            if (s.SettingsVersion < 2 && Mathf.Approximately(s.SoundGap, 1.5f)) s.SoundGap = 0.8f;   // 0.1.5：只有近看时才出声，间隔可以短些
            if (s.SettingsVersion < 3 && Mathf.Approximately(s.MinorHours, 0.5f)) s.MinorHours = 0.25f;   // 0.1.7：轻微事故少堵一会儿
            s.SettingsVersion = CurrentVersion; Save();
        }
        public static void Save()
        {
            try { using (var w = new StreamWriter(FilePath)) new XmlSerializer(typeof(Settings)).Serialize(w, I); }
            catch (Exception e) { Debug.LogWarning("[CarCrash] 存设置失败: " + e.Message); }
        }
    }

    // 行为追踪：每行一个 JSON，写到 %LOCALAPPDATA%\Colossal Order\Cities_Skylines\CarCrashTrace\trace_<时间>.jsonl
    // 用事项 scripts\carcrash_trace_story.py 翻成按事故分组的时间线
    public static class CTrace
    {
        static readonly object L = new object(); static StreamWriter w; static uint lastFlush;
        public static string FilePath = "";
        static readonly CultureInfo CI = CultureInfo.InvariantCulture;
        public static void Open()
        {
            lock (L)
            {
                try
                {
                    Close();
                    var dir = Path.Combine(DataLocation.localApplicationData, "CarCrashTrace"); Directory.CreateDirectory(dir);
                    FilePath = Path.Combine(dir, "trace_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".jsonl");
                    w = new StreamWriter(FilePath, false, new UTF8Encoding(false));
                    Debug.Log("[CarCrash] 行为追踪日志：" + FilePath);
                }
                catch (Exception e) { Debug.LogWarning("[CarCrash] 追踪日志打不开: " + e.Message); w = null; }
            }
        }
        public static void Close() { lock (L) { try { if (w != null) { w.Flush(); w.Close(); } } catch { } w = null; } }
        public static void E(string evt, string fields = "")
        {
            if (w == null || !Settings.I.Trace) return;
            uint f; string dt;
            try { var sm = Singleton<SimulationManager>.instance; f = sm.m_currentFrameIndex; float h = sm.m_currentDayTimeHour; dt = ((int)h).ToString("00") + ":" + ((int)((h % 1f) * 60)).ToString("00"); } catch { f = 0; dt = ""; }
            lock (L)
            {
                try
                {
                    if (w == null) return;
                    w.WriteLine("{\"f\":" + f + ",\"dt\":\"" + dt + "\",\"e\":\"" + evt + "\"" + (fields.Length > 0 ? "," + fields : "") + "}");
                    if (f - lastFlush > 240 || f < lastFlush) { w.Flush(); lastFlush = f; }
                }
                catch { }
            }
        }
        public static string P(Vector3 p) => "[" + p.x.ToString("0.0", CI) + "," + p.z.ToString("0.0", CI) + "]";
        public static string N(float v) => v.ToString("0.0", CI);
        public static string S(string v) => "\"" + (v ?? "").Replace("\\", "/").Replace("\"", "'") + "\"";
    }
}
