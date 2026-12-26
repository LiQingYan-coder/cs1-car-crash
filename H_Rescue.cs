// 救援车：从最近、有空车的站直派（RoadRepair 已实测的写法：CreateVehicle + SetSource），寻路直接到现场点（受保护的 7 参数 StartPathFind，
// RoadRepair 也这样用过），寻路失败再退回「借最近的楼导航」（SetTarget 楼）。开进到场半径由我们的 VehicleAI 5 参数前缀接管：
// 减速、把车头慢慢转向路边，停在停车道或最外侧车道贴人行道一侧（不横在路中间），开警灯。完事交还原版回站。
// 道路养护车 MaintenanceTruckAI 的 m_targetBuilding 是「路段编号」且要求路况 < 192（反编译 441141），所以不用 SetTarget，只走 7 参数寻路；
// 回站时置 GoingBack 再调它自己的 StartPathFind（441159）。
using System;
using System.Reflection;
using ColossalFramework;
using UnityEngine;

namespace CarCrash
{
    public static partial class C
    {
        static MethodInfo sp7, spMaint;

        static int ActiveRescue() { int n = 0; foreach (var a in Accs.Values) foreach (var r in a.Resc) if (r.St < 3) n++; return n; }

        static bool DepotMatch(byte kind, BuildingAI ai, BuildingInfo info, out int cap)
        {
            cap = 0;
            switch (kind)
            {
                case 0: { var p = ai as PoliceStationAI; if (p == null || info.m_class.m_level >= ItemClass.Level.Level4) return false; cap = p.PoliceCarCount; return true; }
                case 1: { var p = ai as HospitalAI; if (p == null) return false; cap = p.AmbulanceCount; return true; }
                case 2: { var p = ai as MaintenanceDepotAI; if (p == null) return false; cap = p.m_maintenanceTruckCount; return true; }
                case 3: { var p = ai as DisasterResponseBuildingAI; if (p == null) return false; cap = p.m_vehicleCount; return true; }
                case 4: { var p = ai as FireStationAI; if (p == null) return false; cap = p.m_fireTruckCount; return true; }
                default: { var p = ai as CemeteryAI; if (p == null) return false; cap = p.m_hearseCount; return true; }   // 0.1.1 灵车：墓地、火葬场都是 CemeteryAI（反编译 24205）
            }
        }
        static bool VehMatch(byte kind, VehicleAI ai)
        {
            switch (kind) { case 0: return ai is PoliceCarAI; case 1: return ai is AmbulanceAI; case 2: return ai is MaintenanceTruckAI; case 3: return ai is DisasterResponseVehicleAI; case 4: return ai is FireTruckAI; default: return ai is HearseAI; }
        }
        static TransferManager.TransferReason Reason(byte kind)
        {
            switch (kind) { case 0: return TransferManager.TransferReason.Crime; case 1: return TransferManager.TransferReason.Sick; case 2: return TransferManager.TransferReason.RoadMaintenance; case 3: return TransferManager.TransferReason.Collapsed; case 4: return TransferManager.TransferReason.Fire; default: return TransferManager.TransferReason.Dead; }
        }

        static Resc Dispatch(Acc a, byte kind, Vector3 goal, uint now, int carIdx)
        {
            var s = Settings.I; var bm = Singleton<BuildingManager>.instance; var bs = bm.m_buildings.m_buffer; var vm = Singleton<VehicleManager>.instance; var vs = vm.m_vehicles.m_buffer;
            ushort best = 0; float bd = s.DispatchDist * s.DispatchDist;
            for (int i = 1; i < bs.Length; i++)
            {
                if ((bs[i].m_flags & (Building.Flags.Created | Building.Flags.Completed | Building.Flags.Deleted | Building.Flags.Collapsed | Building.Flags.Abandoned)) != (Building.Flags.Created | Building.Flags.Completed)) continue;
                var info = bs[i].Info; if (info == null || bs[i].m_productionRate == 0) continue;
                int cap; if (!DepotMatch(kind, info.m_buildingAI, info, out cap)) continue;
                float d = (bs[i].m_position - goal).sqrMagnitude; if (d >= bd) continue;
                int own = 0; ushort ov = bs[i].m_ownVehicles; int g = 0;
                while (ov != 0 && g++ < 16384) { var vi = vs[ov].Info; if (vi != null && VehMatch(kind, vi.m_vehicleAI)) own++; ov = vs[ov].m_nextOwnVehicle; }
                if (own >= Mathf.Max(1, cap)) continue;
                best = (ushort)i; bd = d;
            }
            if (best == 0) return null;
            var bi = bs[best].Info;
            var vinfo = vm.GetRandomVehicleInfo(ref rnd, bi.m_class.m_service, bi.m_class.m_subService, bi.m_class.m_level, VehicleInfo.VehicleType.Car);
            if (vinfo == null || !VehMatch(kind, vinfo.m_vehicleAI)) return null;
            ushort v;
            if (!vm.CreateVehicle(out v, ref rnd, vinfo, bs[best].m_position, Reason(kind), false, true)) return null;   // TM:PE 也补了 CreateVehicle，返回 false 就算失败
            vinfo.m_vehicleAI.SetSource(v, ref vs[v], best);
            bool ok = false; string how = "直接寻路到现场";
            try
            {
                if (sp7 == null) foreach (var m in typeof(CarAI).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)) if (m.Name == "StartPathFind" && m.GetParameters().Length == 7) sp7 = m;
                var args = new object[] { v, vs[v], vs[v].GetLastFramePosition(), goal, true, true, false };
                ok = (bool)sp7.Invoke(vinfo.m_vehicleAI, args);
                vs[v] = (Vehicle)args[1];
            }
            catch (Exception e) { if (errs++ < 10) Debug.LogWarning("[CarCrash] 寻路调用失败: " + e.Message); ok = false; }
            if (!ok && kind != 2)
            {
                ushort nav = NearestBuilding(goal, 120f);
                if (nav != 0 && nav != best) { try { vinfo.m_vehicleAI.SetTarget(v, ref vs[v], nav); ok = (vs[v].m_flags & Vehicle.Flags.Created) != 0; how = "借旁边的楼导航"; } catch { ok = false; } }
            }
            if (!ok) { vm.ReleaseVehicle(v); return null; }
            if (kind != 2 && kind != 5) vs[v].m_flags |= Vehicle.Flags.Emergency2;   // 灵车不开警灯
            var r = new Resc { V = v, InfoIdx = vs[v].m_infoIndex, Depot = best, Kind = kind, St = 0, Sent = now, Goal = goal, CarIdx = carIdx };
            a.Resc.Add(r); VRole[v] = 2; VAcc[v] = a.Id; VInfo[v] = r.InfoIdx; VObj[v] = r;
            float km = Mathf.Sqrt(bd) / 1000f;
            Log($"「{bm.GetBuildingName(best, InstanceID.Empty)}」派出{KindName(kind)}赶往「{a.Where}」（{km:0.0} 公里）", bs[best].m_position, EvBlue, 0, v);
            CTrace.E("dispatch", $"\"acc\":{a.Id},\"kind\":{kind},\"veh\":{v},\"depot\":{best},\"km\":{CTrace.N(km)},\"how\":{CTrace.S(how)}");
            return r;
        }

        // 交还原版：清我们的表和停车标记，SetTarget(0) 让原版回站（或接下一单）；养护车置 GoingBack 再寻路回站
        internal static void SendBack(Resc r, string why)
        {
            if (r.St >= 3) return; r.St = 3; ClearV(r.V);
            if (!Alive(r.V, r.InfoIdx)) return;
            var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer; ushort v = r.V;
            vs[v].m_flags &= ~(Vehicle.Flags.Stopped | Vehicle.Flags.Emergency2 | Vehicle.Flags.Emergency1);
            vs[v].m_blockCounter = 0; vs[v].m_waitCounter = 0;
            try
            {
                if (r.Kind == 2)
                {
                    if (spMaint == null) spMaint = typeof(MaintenanceTruckAI).GetMethod("StartPathFind", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { typeof(ushort), typeof(Vehicle).MakeByRefType() }, null);
                    vs[v].m_flags = (vs[v].m_flags & ~Vehicle.Flags.WaitingTarget) | Vehicle.Flags.GoingBack;
                    var args = new object[] { v, vs[v] }; bool ok = (bool)spMaint.Invoke(vs[v].Info.m_vehicleAI, args); vs[v] = (Vehicle)args[1];
                    if (!ok) ReleaseVehicleSafe(v);
                }
                else vs[v].Info.m_vehicleAI.SetTarget(v, ref vs[v], 0);
            }
            catch (Exception e) { if (errs++ < 10) Debug.LogWarning("[CarCrash] 救援车交还原版失败: " + e.Message); }
            CTrace.E("send_back", $"\"veh\":{v},\"kind\":{r.Kind},\"why\":{CTrace.S(why)}");
        }

        static Resc ActiveOf(Acc a, byte kind, int carIdx)
        {
            foreach (var r in a.Resc) if (r.St < 3 && (kind == 255 ? r.Kind >= 2 : r.Kind == kind) && (carIdx < 0 || r.CarIdx == carIdx)) return r;
            return null;
        }

        // 在途/失踪检查：车没了 → 记一次失败；在途太久 → 交还原版、换一辆再派
        static bool CheckEnroute(Acc a, Resc r, uint now)
        {
            if (!Alive(r.V, r.InfoIdx))
            {
                r.St = 3; ClearV(r.V); DispatchFail++; Fail(a, r.Kind);
                // 0.1.4 诊断：车最后出现的位置、离现场多远、途中最近到过多近、开了多久、有没有开到路线终点
                CTrace.E("anomaly", $"\"acc\":{a.Id},\"what\":\"rescue_lost\",\"kind\":{r.Kind},\"veh\":{r.V},\"last\":{CTrace.P(r.LastPos)},\"last_dist\":{CTrace.N(r.LastSeen != 0 ? new Vector2(r.Goal.x - r.LastPos.x, r.Goal.z - r.LastPos.z).magnitude : -1f)},\"min_dist\":{CTrace.N(r.MinDist < 1e8f ? r.MinDist : -1f)},\"minutes\":{CTrace.N((now - r.Sent) / (float)H(1f) * 60f)},\"seen_ago\":{(r.LastSeen != 0 ? now - r.LastSeen : 0)},\"path_end\":{(r.PathEnd ? "true" : "false")},\"fails\":{a.Fails[r.Kind]}");
                return false;
            }
            if (r.St == 0 && now - r.Sent > H(Settings.I.EnrouteHours)) { CTrace.E("anomaly", $"\"acc\":{a.Id},\"what\":\"rescue_stuck\",\"kind\":{r.Kind},\"veh\":{r.V},\"last\":{CTrace.P(r.LastPos)},\"min_dist\":{CTrace.N(r.MinDist < 1e8f ? r.MinDist : -1f)}"); SendBack(r, "在途太久"); DispatchFail++; Fail(a, r.Kind); return false; }
            return true;
        }

        // 0.1.4：同一起事故同一种车失败计数；到上限就不再派这种车（播报一次）
        static void Fail(Acc a, byte kind)
        {
            if (kind >= a.Fails.Length) return;
            if (a.Fails[kind] < 255) a.Fails[kind]++;
            if (GaveUp(a, kind) && (a.GaveUp & (1 << kind)) == 0)
            {
                a.GaveUp |= (byte)(1 << kind);
                Log($"「{a.Where}」{KindName(kind)}派了 {a.Fails[kind]} 次都没到，不再派这种车", a.Pos, EvGray);
                CTrace.E("give_up", $"\"acc\":{a.Id},\"kind\":{kind},\"fails\":{a.Fails[kind]}");
            }
        }
        internal static bool GaveUp(Acc a, byte kind) => kind < a.Fails.Length && a.Fails[kind] >= (int)Settings.I.MaxFails;

        static void StepAmbulance(Acc a, uint now)
        {
            var s = Settings.I;
            byte kind = PickupKind(a);   // 0.1.1：伤员叫救护车，死者叫灵车，流程一样（原版 HearseAI 和 AmbulanceAI 结构相同，反编译 439826 / 424542）
            bool want = a.Dead ? s.SendHearse : s.SendAmbulance;
            var r = ActiveOf(a, kind, -1);
            if (r == null)
            {
                if (a.Victim != 0 && want && a.VSt >= 1 && a.VSt <= 3 && now >= a.NextAmb && !GaveUp(a, kind) && ActiveRescue() < (int)s.MaxRescue)
                { if (Dispatch(a, kind, a.Curb, now, -1) == null) { a.NextAmb = now + H(s.RetryHours); DispatchFail++; Log($"「{a.Where}」叫不到{KindName(kind)}，稍后再试", a.Pos, EvGray, a.Victim); } }
                return;
            }
            if (!CheckEnroute(a, r, now)) { a.NextAmb = now + H(s.RetryHours); ReleaseMedics(a); return; }   // 0.1.4 失败后隔一段再派（原来立即重派）
            if (a.VSt == 5 || a.VSt == 6 || a.Victim == 0) { ReleaseMedics(a); SendBack(r, a.Dead ? "遗体已不在" : "伤员已不在"); return; }
            if (r.St != 2) return;
            if (a.VSt <= 3 && a.Med1 == 0 && a.Med2 == 0) { SpawnMedics(a, r, now); a.TreatAt = 0; r.T = now; Log(a.Dead ? "灵车停在路边，2 名殡葬人员下车收殓" : "救护车停在路边，2 名医护下车抬担架", Singleton<VehicleManager>.instance.m_vehicles.m_buffer[r.V].GetLastFramePosition(), a.Dead ? EvGray : EvGreen, 0, r.V); return; }
            if (a.VSt == 3)
            {
                bool m1 = !InstOk(a.Med1, a.MedCit1) || IRole[a.Med1] == 7, m2 = !InstOk(a.Med2, a.MedCit2) || IRole[a.Med2] == 7;
                if ((m1 && m2) || now - r.T > H(0.5f)) { if (a.TreatAt == 0) a.TreatAt = now; if (now - a.TreatAt >= H(s.TreatHours)) LoadVictim(a, r, now); }
            }
            else if (a.VSt == 4)
            {
                var cits = Singleton<CitizenManager>.instance.m_citizens.m_buffer;
                bool medIn = a.MedCit1 == 0 || (cits[a.MedCit1].m_flags & Citizen.Flags.Created) == 0 || cits[a.MedCit1].m_instance == 0 || !InstOk(a.Med1, a.MedCit1);
                if (medIn || now - a.LoadAt > H(0.15f)) { SendBack(r, a.Dead ? "送往墓地" : "送医"); a.Med1 = 0; Log(a.Dead ? $"灵车载着{CName(a.Victim)}的遗体开往墓地/火葬场" : $"救护车载着{CName(a.Victim)}开往医院", a.Pos, a.Dead ? EvGray : EvGreen, a.Victim, r.V); }
            }
        }

        internal static byte PickupKind(Acc a) => a.Dead ? (byte)5 : (byte)1;

        // 0.1.9：救援车在途被原版改成回站，或开到的路线终点离现场太远 → 清掉回站标记，从车当前位置重新寻路到现场。
        // 在车自己的逐帧前缀里调用（d 就是缓冲区里的这辆车），和原版 InvalidPath 在逐帧里重新寻路是同一种做法。
        // 超过 MaxFails 次或寻路失败：这辆车交还原版回站，记一次失败，隔 RetryHours 再派别的车；不在远处停车让人员走过去。
        internal static void RePath(Acc a, Resc r, ushort id, ref Vehicle d, Vector3 pos, string why, float gd, uint now)
        {
            var s = Settings.I; r.Repaths++; r.PathEnd = false;
            bool ok = false;
            if (r.Repaths <= (int)s.MaxFails)
            {
                d.m_flags &= ~(Vehicle.Flags.GoingBack | Vehicle.Flags.WaitingTarget | Vehicle.Flags.Stopped);
                try
                {
                    if (sp7 == null) foreach (var m in typeof(CarAI).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)) if (m.Name == "StartPathFind" && m.GetParameters().Length == 7) sp7 = m;
                    var args = new object[] { id, d, pos, r.Goal, true, true, false };
                    ok = (bool)sp7.Invoke(d.Info.m_vehicleAI, args);
                    d = (Vehicle)args[1];
                }
                catch (Exception e) { if (errs++ < 10) Debug.LogWarning("[CarCrash] 重新寻路失败: " + e.Message); ok = false; }
            }
            CTrace.E("anomaly", $"\"acc\":{a.Id},\"what\":\"repath\",\"why\":{CTrace.S(why)},\"kind\":{r.Kind},\"veh\":{id},\"dist\":{CTrace.N(gd)},\"pos\":{CTrace.P(pos)},\"n\":{r.Repaths},\"ok\":{(ok ? "true" : "false")}");
            if (ok) return;
            SendBack(r, "重新寻路失败，换一辆"); DispatchFail++; Fail(a, r.Kind);
            if (r.Kind == 0) a.NextPol = now + H(s.RetryHours); else a.NextAmb = now + H(s.RetryHours);
            Log($"「{a.Where}」的{KindName(r.Kind)}开不到现场，稍后换一辆再派", a.Pos, EvGray, 0, id);
        }

        static void StepPolice(Acc a, uint now)
        {
            var s = Settings.I;
            bool want = s.SendPolice && (a.Level == 2 || (a.Level == 1 && s.PoliceMedium));
            var r = ActiveOf(a, 0, -1);
            if (r == null)
            {
                if (want && now >= a.NextPol && !GaveUp(a, 0) && ActiveRescue() < (int)s.MaxRescue)
                { if (Dispatch(a, 0, a.Pos, now, -1) == null) { a.NextPol = now + H(s.RetryHours); DispatchFail++; } else a.NextPol = uint.MaxValue; }
                return;
            }
            if (!CheckEnroute(a, r, now)) a.NextPol = now + H(s.RetryHours);
        }

        // 0.1.7：拖车整段删掉（用户 2026-12-26「统一消失吧」），事故车由 F_Accident.StepWreck 到时间淡出

    }
}
