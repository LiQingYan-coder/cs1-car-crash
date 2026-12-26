// 0.1.8 对外接口（用户 2026-12-26：直升机子弹打在人身上「回收逻辑和死亡逻辑都跟我们之前做的 MOD 一样」「车打多了也会坏」）。
// 给别的模组（目前是驾驶任务 DriveMission 的警直枪）反射调用，两个模组互不依赖：没装车祸模组时对方自己降级处理。
//
//   CarCrash.Api.StreetCasualty(uint citizen, ushort instance, Vector3 pos, bool dead, string cause) → bool
//     把一个已经在街上的市民变成车祸模组的伤员（dead = false）或死者（dead = true），之后完全走现有流程：
//     躺在原地（离人行道远就被人拉/自己挪到路边），叫救护车（医护下车抬担架送医）或灵车（殡葬人员收殓），
//     等不到就按原规则回家养伤 / 记成死在家里；警车按原规则（死亡 = 严重，派警车；受伤 = 中等，「中等事故也派警车」开着才派）。
//     做成一起「没有车的事故」：Acc.Cars 为空，Level 1 = 受伤、2 = 死亡。无车时状态机各分支：
//       StepWreck / 冒烟 / ForceEnd 淡出只遍历 Cars → 空表什么都不做；carsGone 恒为 true，伤员处理完（VSt ≥ 4）且救援车都回去就收尾；
//       FindHelper 的「另一辆车的司机」一段遍历 Cars → 跳过，只找路人；SpawnVictim 不走（人已经在街上，这里直接接管他自己的实体）；
//       Level 0 分支（轻微事故双闪）不会进；拖车已在 0.1.7 删除。
//     身份规矩照 D_Core 注释：不换人，只用他自己的市民 ID 和他此刻的实体；骑车的人先下车（自行车按原版删掉）。
//   CarCrash.Api.WreckVehicle(ushort vehicle, Vector3 pos, string cause) → bool
//     把一辆车变成坏车：单车「中等」事故（不和别的车配对）——滑一小段停住、双闪、冒烟，按 0.1.7 规则到「事故车停多久后消失」冒烟淡出；
//     私家车里的司机按原规则受伤下车（货车/服务车无伤亡）。
//   两个接口都受兜底约束：总开关、「接受别的模组送来的伤亡」、只在已买地块、外部伤亡同时进行上限（单独计数，不占自然车祸的「全城同时事故上限」）。
//   不满足就返回 false（原因写进 LastRefuse 和追踪日志 ext_refuse），调用方降级处理。
//   已经在本模组手里的人/车（伤员、死者、帮手、医护；事故车）返回 true 且不做任何事（不重复处理）。
// 线程：必须在模拟线程调用（SimulationManager.AddAction 里，或 OnAfterSimulationFrame），和本模组的状态机同一线程，不加锁。
using System.Collections.Generic;
using ColossalFramework;
using UnityEngine;

namespace CarCrash
{
    public static class Api
    {
        public const int Version = 1;
        public static string LastRefuse = "";
        public static int Accepted, Refused;
        // 车祸模组读完档、总开关开着、接受外部伤亡
        public static bool Ready => C.Loaded && Settings.I.Enabled && Settings.I.AcceptExternal;
        public static bool StreetCasualty(uint citizen, ushort instance, Vector3 pos, bool dead, string cause) => C.ExtCasualty(citizen, instance, pos, dead, cause);
        public static bool WreckVehicle(ushort vehicle, Vector3 pos, string cause) => C.ExtWreck(vehicle, pos, cause);
    }

    public static partial class C
    {
        // 外部来源的事故：事故编号 → 原因（如「被直升机枪击」）。读档 Reset 时清
        internal static readonly Dictionary<int, string> Causes = new Dictionary<int, string>();
        internal static int ExtActive() { int n = 0; foreach (var id in Causes.Keys) if (Accs.ContainsKey(id)) n++; return n; }
        internal static string CauseOf(int accId) { string c; return Causes.TryGetValue(accId, out c) && Accs.ContainsKey(accId) ? c : null; }

        // 外部伤亡的人，信息面板状态文字把「车祸」换成原因
        internal static void Relabel(ushort o, ref string s)
        {
            string c = CauseOf(IAcc[o]); if (c == null || s == null) return;
            s = IRole[o] == 3 ? "看到有人" + c + "，过去帮忙" : s.Replace("车祸", c);
        }

        static bool Refuse(string what, string why, string extra)
        {
            Api.Refused++; Api.LastRefuse = why;
            CTrace.E("ext_refuse", $"\"what\":{CTrace.S(what)},\"why\":{CTrace.S(why)}" + (extra.Length > 0 ? "," + extra : ""));
            return false;
        }

        static bool ExtGate(string what, Vector3 pos, string extra)
        {
            var s = Settings.I;
            if (!Loaded) return Refuse(what, "车祸模组还没读档", extra);
            if (!s.Enabled) return Refuse(what, "车祸模组总开关关着", extra);
            if (!s.AcceptExternal) return Refuse(what, "设置「接受别的模组送来的伤亡」关着", extra);
            if (s.OnlyOwnedArea && Singleton<GameAreaManager>.instance.PointOutOfArea(pos)) return Refuse(what, "不在已买的地块里", extra);
            if (ExtActive() >= (int)s.ExtMaxActive) return Refuse(what, $"外部伤亡同时进行已到上限 {(int)s.ExtMaxActive}", extra);
            return true;
        }

        static string ExtWhere(Vector3 pos, string cause) { ushort seg = NearestRoad(pos, 60f); return (seg != 0 ? SegName(seg) : "街头") + "·" + cause; }

        internal static bool ExtCasualty(uint c, ushort o, Vector3 pos, bool dead, string cause)
        {
            if (string.IsNullOrEmpty(cause)) cause = "意外受伤";
            string ex = $"\"cit\":{c},\"inst\":{o},\"dead\":{(dead ? "true" : "false")},\"cause\":{CTrace.S(cause)},\"pos\":{CTrace.P(pos)}";
            var cm = Singleton<CitizenManager>.instance; var cits = cm.m_citizens.m_buffer; var insts = cm.m_instances.m_buffer;
            if (c == 0 || o == 0 || o >= insts.Length || c >= cits.Length) return Refuse("casualty", "编号无效", ex);
            if (!InstOk(o, c)) return Refuse("casualty", "实体已不是这个人（编号被回收）", ex);
            if (IRole[o] != 0 && ICit[o] == c) { CTrace.E("ext_already", ex + $",\"role\":{IRole[o]},\"acc\":{IAcc[o]}"); return true; }   // 已在本模组手里：不重复处理
            if (!ExtGate("casualty", pos, ex)) return false;
            if ((cits[c].m_flags & Citizen.Flags.Created) == 0 || cits[c].Dead) return Refuse("casualty", "市民不存在或已死亡", ex);
            var fl = insts[o].m_flags;
            if ((fl & (CitizenInstance.Flags.Underground | CitizenInstance.Flags.Transition | CitizenInstance.Flags.InsideBuilding)) != 0) return Refuse("casualty", "不在街面上（地下/过渡/楼里）", ex);
            if ((fl & CitizenInstance.Flags.Character) == 0) return Refuse("casualty", "不是行人实体", ex);
            if ((fl & CitizenInstance.Flags.CustomColor) != 0) return Refuse("casualty", "被别的模组染色的人（丧尸模组的丧尸/尸体/警员等），不接管", ex);
            var ai = insts[o].Info != null ? insts[o].Info.m_citizenAI : null;
            if (!(ai is ResidentAI || ai is TouristAI)) return Refuse("casualty", "不是居民/游客（" + (ai != null ? ai.GetType().Name : "无 AI") + "）", ex);
            if (cits[c].m_vehicle != 0)
            {
                ushort bv = cits[c].m_vehicle; var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer;
                var vi = vs[bv].Info;
                if ((fl & CitizenInstance.Flags.RidingBicycle) == 0 || vi == null || vi.m_vehicleType != VehicleInfo.VehicleType.Bicycle) return Refuse("casualty", "人在车上", ex);
                // 骑车的人：先下车（skill cs1-mod-tech 第 2 节：SetVehicle(0) + ReleaseVehicle + 清 RidingBicycle/OnBikeLane）
                cits[c].SetVehicle(c, 0, 0u);
                try { Singleton<VehicleManager>.instance.ReleaseVehicle(bv); } catch { }
                insts[o].m_flags &= ~(CitizenInstance.Flags.RidingBicycle | CitizenInstance.Flags.OnBikeLane);
            }
            var s = Settings.I; uint now = Now;
            var a = new Acc { Id = NextId++, Level = dead ? (byte)2 : (byte)1, Pos = pos, Start = now, Kmh = 0f, When = Clock() };
            a.Where = ExtWhere(pos, cause); a.Victim = c; a.Dead = dead; a.VCar = -1; a.NextPol = now + 64; a.NextSmoke = now + 32;
            Accs[a.Id] = a; Causes[a.Id] = cause;
            // 接管他自己的实体：原地倒下（朝向保持），死者暗红色。他原来的路径留着，收回实体时原版一起释放
            Vector3 p0 = insts[o].GetLastFramePosition();
            Vector3 fw = insts[o].GetLastFrameData().m_rotation * Vector3.forward; fw.y = 0f; if (fw.sqrMagnitude < 0.01f) fw = Vector3.forward; fw.Normalize();
            InitInst(o, p0, Quaternion.LookRotation(fw));
            if (dead) { insts[o].m_flags |= CitizenInstance.Flags.CustomColor; insts[o].m_color = CorpseColor; }
            a.VInst = o; IDead[o] = dead; ILie[o] = Quaternion.LookRotation(fw) * Quaternion.Euler(-90f, 0f, 0f);
            Vector3 curb; if (!FindCurb(p0, 150f, out curb)) curb = p0;
            IDest[o] = curb;
            if (dead) Killed++; else Injured++;
            float cd = (curb - p0).magnitude; string how;
            if (cd > 30f)
            {   // 照 SpawnVictim：附近 30 米内没有人行道 → 直接放到最近的路边
                InitInst(o, curb, ILie[o]); SetRole(o, dead ? (byte)8 : (byte)1, c, a); a.Curb = curb; ArriveCurb(a, now, true); how = "附近没人行道，直接移到最近的路边";
            }
            else if (cd < 2.5f)
            {   // 本来就在人行道上：就地躺着等车（不用拉）
                InitInst(o, p0, ILie[o]); SetRole(o, dead ? (byte)8 : (byte)1, c, a); a.Curb = p0; ArriveCurb(a, now, false); how = "倒在人行道上";
            }
            else
            {
                a.Curb = curb; FindHelper(a, p0, now);
                if (a.HKind == 0) { SetRole(o, 2, c, a); a.VSt = 2; how = "没人帮忙，自己慢慢挪到路边"; }
                else { SetRole(o, dead ? (byte)8 : (byte)1, c, a); a.VSt = 1; how = "路人" + CName(a.Helper) + "过来帮忙"; }
            }
            a.VictimAt = now; Api.Accepted++;
            string nm = CName(c);
            Log($"{nm}{cause}，{(dead ? "当场死亡" : "受伤倒地")}（{how}）", p0, dead ? LvRed : LvOrange, c);
            CTrace.E("ext_casualty", ex + $",\"acc\":{a.Id},\"name\":{CTrace.S(nm)},\"lv\":{a.Level},\"vst\":{a.VSt},\"curb\":{CTrace.P(curb)},\"curb_dist\":{CTrace.N(cd)},\"helper\":{a.Helper},\"helper_kind\":{a.HKind},\"ext_active\":{ExtActive()},\"where\":{CTrace.S(a.Where)}");
            return true;
        }

        internal static bool ExtWreck(ushort v, Vector3 pos, string cause)
        {
            if (string.IsNullOrEmpty(cause)) cause = "被打坏";
            string ex = $"\"veh\":{v},\"cause\":{CTrace.S(cause)},\"pos\":{CTrace.P(pos)}";
            var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer;
            if (v == 0 || v >= vs.Length) return Refuse("wreck", "编号无效", ex);
            if (VRole[v] == 1 && VInfo[v] == vs[v].m_infoIndex) { CTrace.E("ext_already", ex + ",\"role\":1"); return true; }   // 已经是事故车
            if (VRole[v] != 0 && VInfo[v] == vs[v].m_infoIndex) return Refuse("wreck", "这辆车正在本模组的救援流程里", ex);
            if (!ExtGate("wreck", pos, ex)) return false;
            if ((vs[v].m_flags & (Vehicle.Flags.Created | Vehicle.Flags.Spawned | Vehicle.Flags.Deleted)) != (Vehicle.Flags.Created | Vehicle.Flags.Spawned)) return Refuse("wreck", "车不在路上（未生成/已删除）", ex);
            if ((vs[v].m_flags & (Vehicle.Flags.Underground | Vehicle.Flags.Transition | Vehicle.Flags.InsideBuilding)) != 0) return Refuse("wreck", "车在地下/过渡/楼里", ex);
            if (vs[v].m_leadingVehicle != 0 || vs[v].m_trailingVehicle != 0) return Refuse("wreck", "挂车列车（本模组不接管）", ex);
            if (v == DriveMissionFrozen()) return Refuse("wreck", "驾驶任务接管中隐藏的原车", ex);
            var info = vs[v].Info;
            if (info == null || info.m_vehicleType != VehicleInfo.VehicleType.Car || info.m_isLargeVehicle) return Refuse("wreck", "不是普通汽车（" + (info != null ? info.m_vehicleType.ToString() : "无车型") + "）", ex);
            var s = Settings.I; uint now = Now; var sz = info.m_generatedInfo.m_size;
            Vector3 vel = vs[v].GetLastFrameVelocity(); vel.y = 0f;
            var a = new Acc { Id = NextId++, Level = 1, Pos = pos, Start = now, Kmh = vel.magnitude * KmhPerUnit, When = Clock() };
            a.Where = ExtWhere(pos, cause);
            var car = new Car { V = v, InfoIdx = vs[v].m_infoIndex, Len = Mathf.Max(2f, sz.z), Wid = Mathf.Max(1f, sz.x), Big = sz.z >= s.BigCarLen, Passenger = info.m_vehicleAI is PassengerCarAI, Driver = DriverOf(v), SlideV = vel, SpinTo = vs[v].GetLastFrameData().m_rotation };
            a.Cars.Add(car);
            VRole[v] = 1; VAcc[v] = a.Id; VInfo[v] = car.InfoIdx; VObj[v] = car;
            if (car.Passenger && car.Driver != 0) { a.VCar = 0; a.Victim = car.Driver; a.Dead = false; a.VictimAt = now + 96; }
            else a.VSt = 7;   // 货车/服务车：无伤亡，只处理车
            a.NextPol = now + 64; a.NextSmoke = now + 8;
            Accs[a.Id] = a; Causes[a.Id] = cause; Api.Accepted++;
            Effect(SmokeFx, pos + Vector3.up * 1.5f, 1f);
            string who = a.Victim != 0 ? "，司机" + CName(a.Victim) + "受伤" : "";
            Log($"「{a.Where}」一辆车{cause}，冒烟抛锚{who}", pos, LvOrange, 0, v);
            CTrace.E("ext_wreck", ex + $",\"acc\":{a.Id},\"ai\":{CTrace.S(info.m_vehicleAI != null ? info.m_vehicleAI.GetType().Name : "")},\"len\":{CTrace.N(sz.z)},\"kmh\":{CTrace.N(a.Kmh)},\"victim\":{a.Victim},\"ext_active\":{ExtActive()},\"where\":{CTrace.S(a.Where)}");
            return true;
        }
    }
}
