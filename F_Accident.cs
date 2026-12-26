// 每起事故的状态推进（模拟线程，每 8 帧一次）、收尾、兜底，以及路段/人行道/路边停车点的查找
using System;
using System.Collections.Generic;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace CarCrash
{
    public static partial class C
    {
        internal static bool Alive(ushort v, ushort infoIdx)
        {
            var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer;
            return v != 0 && (vs[v].m_flags & (Vehicle.Flags.Created | Vehicle.Flags.Deleted)) == Vehicle.Flags.Created && vs[v].m_infoIndex == infoIdx;
        }
        internal static void ClearV(ushort v) { if (v == 0) return; VRole[v] = 0; VObj[v] = null; }
        // 删车：先清我们的表（编号会被回收给别的车），再走原版 ReleaseVehicle（乘客善后由原版负责）
        internal static void ReleaseVehicleSafe(ushort v) { ClearV(v); try { Singleton<VehicleManager>.instance.ReleaseVehicle(v); } catch (Exception e) { if (errs++ < 10) Debug.LogWarning("[CarCrash] 删车失败: " + e.Message); } }

        static void ReleaseHold(Car car)
        {
            var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer; ClearV(car.V); car.Fate = 2;
            if (!Alive(car.V, car.InfoIdx)) return;
            vs[car.V].m_flags &= ~Vehicle.Flags.Stopped; vs[car.V].m_blockCounter = 0; vs[car.V].m_waitCounter = 0;
        }

        static void StepAcc(Acc a, uint now)
        {
            var s = Settings.I; var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer;
            foreach (var car in a.Cars) if (car.Fate < 2 && !Alive(car.V, car.InfoIdx)) { ClearV(car.V); car.Fate = 2; CTrace.E("car_lost", $"\"acc\":{a.Id},\"veh\":{car.V}"); }
            if (a.Level == 0)
            {
                bool any = false; foreach (var car in a.Cars) if (car.Fate == 0) any = true;
                if (!any || now - a.Start >= H(s.MinorHours)) { foreach (var car in a.Cars) if (car.Fate == 0) ReleaseHold(car); Finish(a, "轻微事故处理完，两车各自离开", EvGreen); }
                return;
            }
            // 0.1.7：不再派拖车。中等/严重事故车停 WreckHours 后冒烟消失，人那边（伤员、救护车、灵车、警车）照常在路边处理
            if (now - a.Start >= H(s.MaxHours)) { ForceEnd(a, now); return; }
            if (now - a.Start >= H(s.MaxHours) && a.Victim != 0 && a.VSt < 4) { if (a.Dead) FinishDeath(a); else GoHome(a, "超时"); }
            if (s.Effects && now >= a.NextSmoke)
            {
                a.NextSmoke = now + H(s.SmokeHours);
                foreach (var car in a.Cars) if (car.Fate == 0) Effect(SmokeFx, vs[car.V].GetLastFramePosition() + Vector3.up * 1.5f, 1f);
            }
            StepVictim(a, now);
            StepAmbulance(a, now);
            StepPolice(a, now);
            StepWreck(a, now);
            bool carsGone = true; foreach (var car in a.Cars) if (car.Fate < 2) carsGone = false;
            bool rescDone = true; foreach (var r in a.Resc) if (r.Kind != 0 && r.St < 3) rescDone = false;
            if (carsGone && a.VSt >= 4 && rescDone) Finish(a, "现场清理完毕", EvGreen);
        }

        static void Finish(Acc a, string why, Color col)
        {
            ReleaseHelper(a);
            foreach (var r in a.Resc) if (r.St < 3) SendBack(r, "事故结束");
            foreach (var car in a.Cars) if (car.Fate < 2) { ClearV(car.V); car.Fate = 2; }
            ReleaseMedics(a);
            a.Done = true; Accs.Remove(a.Id);
            Log($"「{a.Where}」的{LevelName(a.Level)}车祸：{why}", a.Pos, col);
            CTrace.E("acc_end", $"\"acc\":{a.Id},\"why\":{CTrace.S(why)},\"minutes\":{CTrace.N((Now - a.Start) / (float)H(1f) * 60f)}");
        }

        // 兜底：到最长持续时间还没处理完 —— 车冒烟淡出删掉，伤员回家，死者记在家里，救援车交还原版
        static void ForceEnd(Acc a, uint now)
        {
            var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer;
            CTrace.E("anomaly", $"\"acc\":{a.Id},\"what\":\"timeout\",\"vst\":{a.VSt},\"resc\":{a.Resc.Count}");
            if (a.Victim != 0 && a.VSt < 4) { if (a.Dead) FinishDeath(a); else GoHome(a, "超时"); }
            foreach (var car in a.Cars) if (car.Fate < 2) { Effect(FadeFx, vs[car.V].GetLastFramePosition(), 1f); ReleaseVehicleSafe(car.V); car.Fate = 2; Faded++; }
            Finish(a, "超过最长持续时间，收尾", EvGray);
        }

        // 0.1.7（用户 2026-12-26「统一消失吧」）：事故车到时间冒烟淡出，不占路
        static void StepWreck(Acc a, uint now)
        {
            if (now - a.Start < H(Settings.I.WreckHours)) return;
            var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer; bool any = false;
            foreach (var car in a.Cars)
            {
                if (car.Fate != 0) continue;
                Effect(FadeFx, vs[car.V].GetLastFramePosition(), 1f); ReleaseVehicleSafe(car.V); car.Fate = 2; Faded++; any = true;
                CTrace.E("wreck_gone", $"\"acc\":{a.Id},\"veh\":{car.V},\"minutes\":{CTrace.N((now - a.Start) / (float)H(1f) * 60f)}");
            }
            if (any) Log($"「{a.Where}」的事故车已清走，道路恢复通行", a.Pos, EvGreen);
        }

        // 关总开关 / 禁用 / 「清除全部」按钮：所有事故按兜底收尾，表全部清空，恢复原版
        internal static void ClearAll(string why)
        {
            foreach (var a in new List<Acc>(Accs.Values)) ForceEnd(a, Now);
            Array.Clear(VRole, 0, VRole.Length); Array.Clear(VObj, 0, VObj.Length);
            for (int i = 0; i < IRole.Length; i++) if (IRole[i] != 0) { IRole[i] = 0; }
            Log("已收尾全部车祸（" + why + "）", Vector3.zero, EvGray);
        }

        // ---- 原版特效（名字读档时从全部 EffectInfo 里挑；找不到就不放，名字未实机核对效果）----
        internal static EffectInfo ImpactFx, SmokeFx, FadeFx;
        internal static void FindEffects()
        {
            var all = new Dictionary<string, EffectInfo>();
            try { foreach (var e in Resources.FindObjectsOfTypeAll<EffectInfo>()) if (e != null && !all.ContainsKey(e.name)) all[e.name] = e; } catch { }
            EffectInfo Pick(params string[] names) { foreach (var n in names) { EffectInfo e; if (all.TryGetValue(n, out e)) return e; } return null; }
            ImpactFx = Pick("Prop Bulldoze Effect", "Building Bulldoze Effect");
            SmokeFx = Pick("Factory Smoke Small", "Dust Marker 01");
            FadeFx = Pick("Prop Bulldoze Effect", "Road Bulldoze Effect");
            Debug.Log($"[CarCrash] 特效：撞击={(ImpactFx != null ? ImpactFx.name : "无")} 冒烟={(SmokeFx != null ? SmokeFx.name : "无")} 淡出={(FadeFx != null ? FadeFx.name : "无")}");
            lock (silent) silent.Clear();
            foreach (var fx in new[] { ImpactFx, SmokeFx, FadeFx })
            {
                if (fx == null) continue; var parts = new List<EffectInfo>(); Leaves(fx, parts, 0);
                lock (silent) silent[fx] = parts;
                var names = new List<string>(); foreach (var p in parts) names.Add(p.name + "(" + p.GetType().Name + ")");
                Debug.Log($"[CarCrash] 特效「{fx.name}」去掉原版声音后只放：{string.Join("、", names.ToArray())}");
            }
        }
        // 0.1.5（用户 2026-12-26「用的是拆除建筑的声音」）：原版拆除特效是 MultiEffect，里面带一个 SoundEffect（拆除声）。
        // 只放其中的画面子特效（粒子等），声音一律由本模组自己的音效负责。
        static readonly Dictionary<EffectInfo, List<EffectInfo>> silent = new Dictionary<EffectInfo, List<EffectInfo>>();
        static void Leaves(EffectInfo fx, List<EffectInfo> outList, int depth)
        {
            if (fx == null || depth > 6 || fx is SoundEffect) return;
            var m = fx as MultiEffect;
            if (m == null) { outList.Add(fx); return; }
            if (m.m_effects != null) foreach (var s in m.m_effects) Leaves(s.m_effect, outList, depth + 1);
        }
        internal static void Effect(EffectInfo fx, Vector3 pos, float mag)
        {
            if (fx == null || !Settings.I.Effects) return;
            try
            {
                List<EffectInfo> parts;
                lock (silent) { if (!silent.TryGetValue(fx, out parts)) { parts = new List<EffectInfo>(); Leaves(fx, parts, 0); silent[fx] = parts; } }
                foreach (var p in parts)
                    Singleton<EffectManager>.instance.DispatchEffect(p, InstanceID.Empty, new EffectInfo.SpawnArea(pos, Vector3.up, 3f), Vector3.zero, 0f, mag, Singleton<AudioManager>.instance.DefaultGroup);
            }
            catch (Exception e) { if (errs++ < 10) Debug.LogWarning("[CarCrash] 特效失败: " + e.Message); }
        }

        // ---- 推特小鸟（可选，默认关）：自定义 MessageBase；存档前从最近消息里删掉，免得存档引用本模组的类型 ----
        public class CrashMsg : MessageBase
        {
            public uint Cit; public string Txt;
            public override uint GetSenderID() => Cit;
            public override string GetSenderName() => CName(Cit);
            public override string GetText() => Txt;
        }
        internal static readonly List<CrashMsg> Msgs = new List<CrashMsg>();
        static void Chirp(Acc a)
        {
            try
            {
                var m = new CrashMsg { Cit = a.Victim, Txt = $"「{a.Where}」刚发生严重车祸，{(a.Victim != 0 ? CName(a.Victim) + "当场身亡" : "现场一片狼藉")}。#车祸" };
                lock (Msgs) Msgs.Add(m);
                Singleton<MessageManager>.instance.QueueMessage(m);
            }
            catch (Exception e) { Debug.LogWarning("[CarCrash] 推特小鸟失败: " + e.Message); }
        }
        internal static void DeleteMsgs()
        {
            lock (Msgs) { foreach (var m in Msgs) { try { Singleton<MessageManager>.instance.DeleteMessage(m); } catch { } } Msgs.Clear(); }
        }

        // ---- 路段与路边 ----
        internal static ushort NearestRoad(Vector3 p, float r)
        {
            var nm = Singleton<NetManager>.instance; var segs = nm.m_segments.m_buffer; ushort best = 0; float bd = r * r;
            int x0 = Mathf.Max((int)((p.x - r) / 64f + 135f), 0), x1 = Mathf.Min((int)((p.x + r) / 64f + 135f), 269);
            int z0 = Mathf.Max((int)((p.z - r) / 64f + 135f), 0), z1 = Mathf.Min((int)((p.z + r) / 64f + 135f), 269);
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    ushort sg = nm.m_segmentGrid[z * 270 + x]; int guard = 0;
                    while (sg != 0 && guard++ < 36864)
                    {
                        var info = segs[sg].Info;
                        if ((segs[sg].m_flags & (NetSegment.Flags.Created | NetSegment.Flags.Deleted)) == NetSegment.Flags.Created && info != null && info.m_netAI is RoadBaseAI)
                        {
                            Vector3 cp, dir; segs[sg].GetClosestPositionAndDirection(p, out cp, out dir);
                            float d = (cp - p).sqrMagnitude; if (d < bd && Mathf.Abs(cp.y - p.y) < 6f) { bd = d; best = sg; }
                        }
                        sg = segs[sg].m_nextGridSegment;
                    }
                }
            return best;
        }
        internal static string SegName(ushort seg)
        {
            try { string n = Singleton<NetManager>.instance.GetSegmentName(seg); if (!string.IsNullOrEmpty(n)) return n; } catch { }
            var info = Singleton<NetManager>.instance.m_segments.m_buffer[seg].Info;
            string t = null; try { t = info != null ? info.GetUncheckedLocalizedTitle() : null; } catch { }
            return (string.IsNullOrEmpty(t) || t.Contains("[") ? "道路" : t) + " #" + seg;
        }

        // 最近的人行道上的点（NetSegment.GetClosestLanePosition，反编译 361675；同一高度 ±5 米）。路段没有人行道（高速）就往外找，最远 r 米
        internal static bool FindCurb(Vector3 p, float r, out Vector3 curb)
        {
            var nm = Singleton<NetManager>.instance; var segs = nm.m_segments.m_buffer; curb = p; float bd = r * r; bool ok = false;
            int x0 = Mathf.Max((int)((p.x - r) / 64f + 135f), 0), x1 = Mathf.Min((int)((p.x + r) / 64f + 135f), 269);
            int z0 = Mathf.Max((int)((p.z - r) / 64f + 135f), 0), z1 = Mathf.Min((int)((p.z + r) / 64f + 135f), 269);
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    ushort sg = nm.m_segmentGrid[z * 270 + x]; int guard = 0;
                    while (sg != 0 && guard++ < 36864)
                    {
                        var info = segs[sg].Info;
                        if ((segs[sg].m_flags & (NetSegment.Flags.Created | NetSegment.Flags.Deleted)) == NetSegment.Flags.Created && info != null && info.m_hasPedestrianLanes && !info.m_netAI.IsUnderground())
                        {
                            Vector3 lp; uint lane; int li; float off;
                            if (segs[sg].GetClosestLanePosition(p, NetInfo.LaneType.Pedestrian, VehicleInfo.VehicleType.None, VehicleInfo.VehicleCategory.None, out lp, out lane, out li, out off))
                            { float d = (lp - p).sqrMagnitude; if (d < bd && Mathf.Abs(lp.y - p.y) < 5f) { bd = d; curb = lp; ok = true; } }
                        }
                        sg = segs[sg].m_nextGridSegment;
                    }
                }
            return ok;
        }

        // 路边停车点：有停车道停停车道，否则最外侧车道（离人行道最近的那条）再往人行道挪 ParkNudge 米；
        // 车头朝车道方向（和来车同向），再朝路边偏 8°。shift = 沿车道前后挪多少米（正 = 来车前方）
        internal static bool CurbSpot(Vector3 near, Vector3 fwd, float shift, out Vector3 spot, out Quaternion rot)
        {
            spot = near; rot = Quaternion.LookRotation(fwd.sqrMagnitude > 0.01f ? new Vector3(fwd.x, 0, fwd.z) : Vector3.forward);
            ushort sg = NearestRoad(near, 60f); if (sg == 0) return false;
            var nm = Singleton<NetManager>.instance; var seg = nm.m_segments.m_buffer[sg]; var info = seg.Info; var lanes = nm.m_lanes.m_buffer;
            Vector3 ped = near; uint _l0; int _i0; float _o0; bool hasPed = false;
            if (info.m_hasPedestrianLanes) hasPed = seg.GetClosestLanePosition(near, NetInfo.LaneType.Pedestrian, VehicleInfo.VehicleType.None, VehicleInfo.VehicleCategory.None, out ped, out _l0, out _i0, out _o0);
            if (!hasPed) { Vector3 c2; if (FindCurb(near, 60f, out c2)) ped = c2; else ped = near; }
            Vector3 lp; uint lane; int li; float off; bool parking = false;
            if (info.m_hasParkingSpaces && seg.GetClosestLanePosition(ped, NetInfo.LaneType.Parking, VehicleInfo.VehicleType.None, VehicleInfo.VehicleCategory.None, out lp, out lane, out li, out off)) parking = true;
            else if (!seg.GetClosestLanePosition(ped, NetInfo.LaneType.Vehicle, VehicleInfo.VehicleType.Car, VehicleInfo.VehicleCategory.None, out lp, out lane, out li, out off)) return false;
            // 先把停车点挪到 near 在这条车道上的投影附近，再沿车道前后挪 shift
            Vector3 lp2; float off2; lanes[lane].GetClosestPosition(near, out lp2, out off2);
            Vector3 tan = lanes[lane].m_bezier.Tangent(off2); tan.y = 0; if (tan.sqrMagnitude < 0.01f) tan = rot * Vector3.forward; tan.Normalize();
            if (fwd.sqrMagnitude > 0.01f && Vector3.Dot(tan, fwd) < 0f) tan = -tan;
            float len = Mathf.Max(1f, lanes[lane].m_length);
            float dirSign = Vector3.Dot(lanes[lane].m_bezier.Tangent(off2), tan) >= 0f ? 1f : -1f;
            float o3 = Mathf.Clamp01(off2 + dirSign * shift / len);
            spot = lanes[lane].m_bezier.Position(o3);
            Vector3 toCurb = ped - spot; toCurb.y = 0;
            if (!parking && toCurb.sqrMagnitude > 0.04f) spot += toCurb.normalized * Mathf.Min(Settings.I.ParkNudge, toCurb.magnitude * 0.5f);
            Vector3 head = tan; if (toCurb.sqrMagnitude > 0.04f) head = Vector3.RotateTowards(tan, toCurb.normalized, 8f * Mathf.Deg2Rad, 0f);
            rot = Quaternion.LookRotation(head);
            return true;
        }
    }
}
