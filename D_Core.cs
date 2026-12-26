// 核心状态（只在模拟线程读写；UI/渲染线程只读快照 Snap，读不到就跳过这一帧）
//
// 身份硬规矩（用户 2026-12-25）：只换模型/实体，不换人。
//   伤员、死者 = 事故车里那个真实司机：用他自己的市民 ID 建 CitizenInstance，不 CreateCitizen 新人；收回实体后人还在
//   （伤员 Sick 上救护车 / 死者 Dead 记在家），名字照旧。帮手（另一辆车的司机或路人）只临时接管他的实体，结束后交还原版。
//   唯一新建、也唯一会被删掉的市民是临时医护人员（照原版 AmbulanceAI.CreateParamedic / CanLeave）。
//   标签、播报、追踪日志一律按市民 ID 取名（CitizenManager.GetCitizenName）。
using System;
using System.Collections.Generic;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace CarCrash
{
    public class Car
    {
        public ushort V, InfoIdx, TowBy, TowInfo; public uint Driver; public float Len, Wid; public bool Big, Passenger, Sliding = true;
        public Quaternion SpinTo; public byte Fate;   // 0 停在现场 1 正被拖 2 已移走
        public Vector3 TowStart; public uint TowAt;
        public Vector3 SlideV; public float Slid;   // 0.1.4 撞后两车按「撞成一团」的共同速度滑，总滑行不超过设置值
    }
    public class Resc
    {
        public ushort V, InfoIdx, Depot; public byte Kind;   // 0 警车 1 救护车 2 道路养护 3 灾难救援 4 消防
        public byte St;    // 0 在途 1 靠边中 2 停好 3 已交还原版
        public uint T, Sent; public Vector3 Goal, Park; public Quaternion ParkRot; public int CarIdx = -1;
        // 0.1.4 诊断：在途时每步记最后位置、离现场最近距离；PathEnd = 开到路线终点（原版会把没目标楼的车删掉，改由本模组接管）
        public bool PathEnd; public float MinDist = 1e9f; public Vector3 LastPos; public uint LastSeen;
            public int Repaths;   // 0.1.9：被原版改成回站 / 终点太远时，从当前位置重新寻路到现场的次数
    }
    public class Acc
    {
        public int Id; public byte Level; public Vector3 Pos; public string Where = ""; public string When = ""; public uint Start; public float Kmh;
        public readonly List<Car> Cars = new List<Car>(); public readonly List<Resc> Resc = new List<Resc>();
        public uint Victim; public ushort VInst; public bool Dead; public int VCar = -1;
        public byte VSt;   // 0 还没下车 1 躺在车边 2 正被拉 3 躺在路边 4 已上救护车 5 自己回家 6 死者已收走 7 没有伤亡
        public bool NoTowLogged; public Vector3 Curb; public uint VictimAt, CorpseUntil, HelperUntil, NextAmb, NextPol, NextTow, NextSmoke, TreatAt, LoadAt;
        public uint Helper; public ushort HInst; public byte HKind;   // 1 另一辆车的司机 2 路人
        public uint MedCit1, MedCit2; public ushort Med1, Med2; public bool Done;
        public readonly byte[] Fails = new byte[6]; public byte GaveUp;   // 0.1.4 每类车失败次数；GaveUp 按类别的位：已放弃（只播报一次）
    }

    public static partial class C
    {
        public static bool Loaded;
        public const float KmhPerUnit = 6.25f;   // 速度单位：米/车辆步（16 帧）；原版限速 1.0 = 8 米/步 = TM:PE 的 50 km/h
        internal static readonly Dictionary<int, Acc> Accs = new Dictionary<int, Acc>();
        internal static int NextId = 1;
        // 车辆按编号 O(1) 查表（补丁热路径只读数组）：1 事故车停住 2 救援车在途 3 救援车靠边/停好 4 被拖的事故车
        internal static readonly byte[] VRole = new byte[16384];
        internal static readonly int[] VAcc = new int[16384];
        internal static readonly ushort[] VInfo = new ushort[16384];
        internal static readonly object[] VObj = new object[16384];   // Car 或 Resc
        // 行人：1 伤员躺着 2 伤员被拉 3 帮手走向伤员 4 帮手拉人 5 帮手守着 6 医护走向伤员 7 医护在伤员身边 8 死者躺着
        internal static readonly byte[] IRole = new byte[65536];
        internal static readonly uint[] ICit = new uint[65536];
        internal static readonly int[] IAcc = new int[65536];
        internal static readonly uint[] ILast = new uint[65536];
        internal static readonly Vector3[] IDest = new Vector3[65536];
        internal static readonly Quaternion[] ILie = new Quaternion[65536];
        internal static Randomizer rnd = new Randomizer(20261225);
        // 统计
        internal static readonly Queue<uint> Contacts = new Queue<uint>(), Crashes = new Queue<uint>();
        public static int TotalContacts, TotalAcc, Injured, Killed, Towed, Faded, DispatchFail, AmbLoaded, WentHome;
        public static long VehHits, HeldHits, PedHits;
        internal static readonly List<Vector4> Cooldowns = new List<Vector4>();   // xyz 位置，w 截止帧
        internal static readonly Dictionary<uint, uint> PairSeen = new Dictionary<uint, uint>();

        // ---- 0.1.7 频率：按真实时间（游戏不暂停时）排期，设置「每真实小时几起」。每起之后随机等 0.5–1.5 个平均间隔，
        // 到点后下一次真撞上就成事故（接近速度越快越容易，见 TestPair）。PlaySec 主线程累加，模拟线程只读 ----
        internal static volatile float PlaySec;
        internal static float LastAt, GapFactor = 1f;
        internal static float MeanGapSec => 3600f / Mathf.Max(0.1f, Settings.I.PerHour);
        internal static float NextInSec => Settings.I.PerHour <= 0f ? -1f : Mathf.Max(0f, LastAt + MeanGapSec * GapFactor - PlaySec);
        internal static bool Due() => Settings.I.PerHour > 0f && PlaySec >= LastAt + MeanGapSec * GapFactor;
        internal static void Reschedule() { LastAt = PlaySec; GapFactor = 0.5f + rnd.Int32(1001u) / 1000f; }
        internal static void AddPlayTime(float dt)
        {
            var sm = Singleton<SimulationManager>.instance;
            if (sm.SimulationPaused || sm.ForcedSimulationPaused) return;
            PlaySec += Mathf.Clamp(dt, 0f, 0.5f);   // 切出窗口回来的大跳变不算
        }

        // ---- 时间：游戏小时 → 模拟帧。缺人停工的「一天变慢 K 倍」开着时一游戏小时更长，这里按 K 放大 ----
        static Func<float> daySlowK;
        internal static void FindDaySlow()
        {
            daySlowK = null;
            try
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var t = asm.GetType("StaffRequired.DaySlow", false); if (t == null) continue;
                    var p = t.GetProperty("K"); if (p == null) continue;
                    daySlowK = () => { try { return Mathf.Max(1f, (float)p.GetValue(null, null)); } catch { return 1f; } };
                    Debug.Log("[CarCrash] 检测到缺人停工的「一天变慢」，游戏小时按它的倍数换算"); break;
                }
            }
            catch { daySlowK = null; }
        }
        internal static float K() => daySlowK != null ? daySlowK() : 1f;
        internal static uint H(float hours) => (uint)Mathf.Max(1f, hours * 2730.7f * K());
        internal static uint Now => Singleton<SimulationManager>.instance.m_currentFrameIndex;

        internal static string CName(uint c)
        {
            if (c == 0) return "无名氏";
            try { string n = Singleton<CitizenManager>.instance.GetCitizenName(c); if (!string.IsNullOrEmpty(n)) return n; } catch { }
            return "市民 #" + c;
        }
        internal static string LevelName(byte l) => l == 0 ? "轻微" : l == 1 ? "中等" : "严重";
        internal static readonly Color LvYellow = new Color(1f, 0.9f, 0.2f), LvOrange = new Color(1f, 0.55f, 0.1f), LvRed = new Color(1f, 0.2f, 0.15f);
        internal static Color LevelColor(byte l) => l == 0 ? LvYellow : l == 1 ? LvOrange : LvRed;
        internal static readonly Color EvGreen = new Color(0.5f, 1f, 0.5f), EvBlue = new Color(0.55f, 0.75f, 1f), EvGray = new Color(0.75f, 0.75f, 0.75f);

        // ---- 事件播报（主线程读）。跳转对象按稳定 ID 存：市民 ID，或车辆编号 + 车型编号（跳前核对）----
        public struct Ev { public string Text, When; public Vector3 Pos; public Color Col; public uint Cit; public ushort Veh, VehInfo; }
        internal static readonly object UiLock = new object();
        internal static readonly List<Ev> Events = new List<Ev>();
        internal static string Clock()
        {
            try { float h = Singleton<SimulationManager>.instance.m_currentDayTimeHour; return ((int)h).ToString("00") + ":" + ((int)((h % 1f) * 60)).ToString("00"); } catch { return "--:--"; }
        }
        internal static void Log(string text, Vector3 pos, Color col, uint cit = 0, ushort veh = 0)
        {
            var e = new Ev { Text = text, When = Clock(), Pos = pos, Col = col, Cit = cit, Veh = veh, VehInfo = veh != 0 ? Singleton<VehicleManager>.instance.m_vehicles.m_buffer[veh].m_infoIndex : (ushort)0 };
            lock (UiLock) { Events.Add(e); if (Events.Count > 60) Events.RemoveAt(0); }
        }
        public struct Snd { public int Kind; public Vector3 Pos; }   // 0.1.5 起 Kind = 事故等级（0 轻微 1 中等 2 严重），面板按等级配急刹/撞击/碎玻璃
        internal static readonly List<Snd> Sounds = new List<Snd>();
        internal static void Sound(int kind, Vector3 pos) { if (!Settings.I.Sound) return; lock (UiLock) { if (Sounds.Count < 20) Sounds.Add(new Snd { Kind = kind, Pos = pos }); } }
        internal static volatile bool JumpReq; internal static Vector3 JumpPos; internal static uint JumpCit; internal static ushort JumpVeh;

        public static void Reset()
        {
            Accs.Clear(); Causes.Clear(); NextId = 1; Array.Clear(VRole, 0, VRole.Length); Array.Clear(IRole, 0, IRole.Length); Array.Clear(VObj, 0, VObj.Length);
            Contacts.Clear(); Crashes.Clear(); Cooldowns.Clear(); PairSeen.Clear();
            PlaySec = 0f; Reschedule();
            TotalContacts = TotalAcc = Injured = Killed = Towed = Faded = DispatchFail = AmbLoaded = WentHome = 0; VehHits = HeldHits = PedHits = 0;
            lock (UiLock) { Events.Clear(); Sounds.Clear(); }
            Snap = new AccView[0];
        }

        static int errs;
        public static void Tick()
        {
            if (!Loaded) return;
            uint now = Now;
            try
            {
                if (Settings.I.Enabled) Scan(now);
                if ((now & 7) == 0) { var list = new List<Acc>(Accs.Values); foreach (var a in list) StepAcc(a, now); }
                if ((now & 31) == 0) BuildSnap(now);
                if ((now & 1023) == 0) Housekeep(now);
            }
            catch (Exception e) { if (errs++ < 10) Debug.LogError("[CarCrash] 模拟异常: " + e); }
        }

        static void Housekeep(uint now)
        {
            uint hour = H(1f);
            while (Contacts.Count > 0 && now - Contacts.Peek() > hour) Contacts.Dequeue();
            while (Crashes.Count > 0 && now - Crashes.Peek() > hour) Crashes.Dequeue();
            Cooldowns.RemoveAll(c => now > (uint)c.w);
            if (PairSeen.Count > 0) { var old = new List<uint>(); foreach (var kv in PairSeen) if (now - kv.Value > 1024) old.Add(kv.Key); foreach (var k in old) PairSeen.Remove(k); }
            if (Settings.I.DiagLog && (now & 16383) == 0)
                Debug.Log($"[CarCrash] 诊断：进行中 {Accs.Count} 起，近 1 游戏小时撞上 {Contacts.Count} 次 → 事故 {Crashes.Count} 起；下一起约 {NextInSec / 60f:0.0} 真实分钟后（已玩 {PlaySec / 60f:0} 分钟，设置每小时 {Settings.I.PerHour:0.#} 起）；累计事故 {TotalAcc} 受伤 {Injured} 死亡 {Killed} 淡出 {Faded} 派车失败 {DispatchFail}；车辆前缀命中 {VehHits}（接管 {HeldHits}），行人前缀接管 {PedHits}");
        }

        public static string Summary()
        {
            var sb = new System.Text.StringBuilder($"[CarCrash] 进行中 {Accs.Count} 起；累计事故 {TotalAcc}，受伤 {Injured}，死亡 {Killed}，淡出 {Faded}，派车失败 {DispatchFail}；下一起约 {NextInSec / 60f:0.0} 真实分钟后；车辆前缀命中 {VehHits}");
            foreach (var a in Accs.Values) sb.Append($"\n   #{a.Id} {LevelName(a.Level)}「{a.Where}」{a.Kmh:0} km/h 伤员状态 {a.VSt} 车 {a.Cars.Count} 救援 {a.Resc.Count}");
            return sb.ToString();
        }
    }
}
