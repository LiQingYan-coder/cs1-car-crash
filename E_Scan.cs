// 判定「真的撞上」：每帧扫 1024 个车辆编号（每辆车每 16 帧一次，和原版车辆步同频），查它所在及相邻 8 格的车辆网格
// （VehicleManager.m_vehicleGrid，32 米格、540×540，链表 m_nextGridVehicle，反编译 465685–466749 核过）。
// 两车：车身重叠（中心线 m_segment 距离 < 两车半宽之和 × 比例）+ 同一高度 + 都不在地下/过渡/楼里 + 都不是挂车列车 + 接近速度 > 门槛。
// 每次撞上（同一对车 1024 帧内只算一次）掷一次骰子：基础‰ × 接近速度系数 × 拥堵加成 × 雨雾倍率 × 夜间倍率。
using System.Collections.Generic;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace CarCrash
{
    public class AccView
    {
        public int Id; public byte Level; public Vector3 Pos; public string Where, When, Phase; public uint Victim, Helper; public bool Dead;
        public ushort VInst, HInst, Med1, Med2; public uint MedCit1, MedCit2;
        public ushort[] CarV, CarInfo, RescV, RescInfo; public byte[] RescKind;
    }

    public static partial class C
    {
        internal static volatile AccView[] Snap = new AccView[0];

        // 0.1.6：驾驶任务 DriveMission 接管时，被冻结、隐藏的原车每步跟着玩家走（让后车刹车），它不是真车，不能拿来撞（反射读 DriveMission.Takeover.FrozenId，没装就是 0）
        static System.Reflection.FieldInfo dmFrozen; static bool dmLooked;
        internal static ushort DriveMissionFrozen()
        {
            if (!dmLooked)
            {
                dmLooked = true;
                try { foreach (var asm in System.AppDomain.CurrentDomain.GetAssemblies()) { var t = asm.GetType("DriveMission.Takeover", false); if (t != null) { dmFrozen = t.GetField("FrozenId", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public); break; } } }
                catch { dmFrozen = null; }
            }
            try { return dmFrozen != null ? (ushort)dmFrozen.GetValue(null) : (ushort)0; } catch { return 0; }
        }

        static bool Candidate(ushort v, ref Vehicle d)
        {
            if (v != 0 && v == DriveMissionFrozen()) return false;
            if ((d.m_flags & (Vehicle.Flags.Created | Vehicle.Flags.Spawned | Vehicle.Flags.Deleted | Vehicle.Flags.WaitingPath)) != (Vehicle.Flags.Created | Vehicle.Flags.Spawned)) return false;
            if ((d.m_flags & (Vehicle.Flags.Underground | Vehicle.Flags.Transition | Vehicle.Flags.InsideBuilding)) != 0) return false;
            if (d.m_leadingVehicle != 0 || d.m_trailingVehicle != 0) return false;   // 挂车列车（同一列的车厢）不算，第一版也不接管
            if (VRole[v] != 0) return false;
            var info = d.Info;
            return info != null && info.m_vehicleType == VehicleInfo.VehicleType.Car && !info.m_isLargeVehicle;
        }

        static void Scan(uint now)
        {
            var vm = Singleton<VehicleManager>.instance; var vs = vm.m_vehicles.m_buffer; var grid = vm.m_vehicleGrid;
            int start = (int)(now & 15) * 1024;
            for (int i = start; i < start + 1024; i++)
            {
                ushort a = (ushort)i; if (a == 0 || !Candidate(a, ref vs[a])) continue;
                Vector3 pa = vs[a].GetLastFramePosition();
                int gx = Mathf.Clamp((int)(pa.x / 32f + 270f), 0, 539), gz = Mathf.Clamp((int)(pa.z / 32f + 270f), 0, 539);
                for (int z = Mathf.Max(gz - 1, 0); z <= Mathf.Min(gz + 1, 539); z++)
                    for (int x = Mathf.Max(gx - 1, 0); x <= Mathf.Min(gx + 1, 539); x++)
                    {
                        ushort b = grid[z * 540 + x]; int guard = 0;
                        while (b != 0 && guard++ < 16384)
                        {
                            if (b > a && Candidate(b, ref vs[b])) TestPair(a, b, vs, now);
                            b = vs[b].m_nextGridVehicle;
                        }
                    }
            }
        }

        static void TestPair(ushort a, ushort b, Vehicle[] vs, uint now)
        {
            var s = Settings.I;
            var fa = vs[a].GetLastFrameData(); var fb = vs[b].GetLastFrameData();
            if (fa.m_underground || fb.m_underground || fa.m_transition || fb.m_transition) return;
            if (Mathf.Abs(fa.m_position.y - fb.m_position.y) > s.HeightTol) return;   // 桥上桥下
            Vector3 d = fb.m_position - fa.m_position; d.y = 0; float dist = d.magnitude;
            Vector3 sa = vs[a].Info.m_generatedInfo.m_size, sb = vs[b].Info.m_generatedInfo.m_size;
            if (dist > (sa.z + sb.z) * 0.5f + 1f) return;
            float u, t; float seg2 = vs[a].m_segment.DistanceSqr(vs[b].m_segment, out u, out t);
            float thr = (sa.x + sb.x) * 0.5f * s.OverlapPct / 100f;
            if (seg2 > thr * thr) return;   // 车身没重叠
            Vector3 rv = fb.m_velocity - fa.m_velocity; rv.y = 0;
            float closing = dist > 0.05f ? -Vector3.Dot(rv, d / dist) : rv.magnitude;
            float kmh = closing * KmhPerUnit;
            if (kmh < s.TriggerKmh) return;   // 排队、静止时的穿模：几乎没有接近速度
            // 0.1.3：只管已买的地块（GameAreaManager.PointOutOfArea，反编译 256778：按 1920 米一格查地块，没买的返回 true）
            if (s.OnlyOwnedArea && Singleton<GameAreaManager>.instance.PointOutOfArea((fa.m_position + fb.m_position) * 0.5f)) return;
            uint key = ((uint)a << 16) | b;
            if (PairSeen.ContainsKey(key)) { PairSeen[key] = now; return; }
            PairSeen[key] = now;
            Contacts.Enqueue(now); TotalContacts++;
            Vector3 mid = (fa.m_position + fb.m_position) * 0.5f;
            if (Accs.Count >= (int)s.MaxActive || InCooldown(mid)) return;
            bool cong = (vs[a].m_flags & Vehicle.Flags.Congestion) != 0 || (vs[b].m_flags & Vehicle.Flags.Congestion) != 0 || CountNear(mid, 30f, (int)s.CrowdCount) >= (int)s.CrowdCount;
            float slick, fog; Weather(out slick, out fog);
            float pm = s.BasePermille * Mathf.Pow(Mathf.Max(kmh, 1f) / 20f, s.SpeedExp) * (cong ? s.CongestionMult : 1f)
                       * (1f + (s.RainMult - 1f) * slick + (s.FogMult - 1f) * fog) * (Singleton<SimulationManager>.instance.m_isNightTime ? s.NightMult : 1f);
            if (rnd.Int32(1000000u) >= pm * 1000f) return;
            bool big = sa.z >= s.BigCarLen || sb.z >= s.BigCarLen;
            byte lv = (byte)(kmh < s.Level1Kmh ? 0 : kmh < s.Level2Kmh ? 1 : 2);
            if (s.BumpUp && lv < 2 && (big || slick > 0.3f || fog > 0.3f)) lv++;
            CreateAccident(a, b, kmh, lv, mid, now, false, $"\"p_permille\":{CTrace.N(pm)},\"cong\":{(cong ? "true" : "false")},\"slick\":{CTrace.N(slick)},\"fog\":{CTrace.N(fog)},\"big\":{(big ? "true" : "false")}");
        }

        internal static void Weather(out float slick, out float fog)
        {
            var wm = Singleton<WeatherManager>.instance;
            slick = Mathf.Clamp01(Mathf.Max(wm.m_currentRain, wm.m_groundWetness * Settings.I.WetPct / 100f)); fog = Mathf.Clamp01(wm.m_currentFog);
        }

        static bool InCooldown(Vector3 p)
        {
            float r2 = Settings.I.CooldownRadius * Settings.I.CooldownRadius;
            foreach (var c in Cooldowns) if ((new Vector3(c.x, c.y, c.z) - p).sqrMagnitude < r2) return true;
            foreach (var a in Accs.Values) if ((a.Pos - p).sqrMagnitude < r2) return true;
            return false;
        }

        static int CountNear(Vector3 p, float r, int stopAt)
        {
            var vm = Singleton<VehicleManager>.instance; var vs = vm.m_vehicles.m_buffer; int n = 0;
            int gx = Mathf.Clamp((int)(p.x / 32f + 270f), 0, 539), gz = Mathf.Clamp((int)(p.z / 32f + 270f), 0, 539);
            for (int z = Mathf.Max(gz - 1, 0); z <= Mathf.Min(gz + 1, 539); z++)
                for (int x = Mathf.Max(gx - 1, 0); x <= Mathf.Min(gx + 1, 539); x++)
                {
                    ushort b = vm.m_vehicleGrid[z * 540 + x]; int guard = 0;
                    while (b != 0 && guard++ < 16384) { if ((vs[b].GetLastFramePosition() - p).sqrMagnitude < r * r && ++n >= stopAt) return n; b = vs[b].m_nextGridVehicle; }
                }
            return n;
        }

        // 事故车里的司机：照原版 PassengerCarAI.GetDriverInstance（反编译 443257），车上单元里第一个有实体的市民
        static uint DriverOf(ushort v)
        {
            var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer; var cm = Singleton<CitizenManager>.instance;
            if (!(vs[v].Info.m_vehicleAI is PassengerCarAI)) return 0;
            uint u = vs[v].m_citizenUnits; int guard = 0;
            while (u != 0 && guard++ < 524288)
            {
                for (int i = 0; i < 5; i++) { uint c = cm.m_units.m_buffer[u].GetCitizen(i); if (c != 0 && cm.m_citizens.m_buffer[c].m_instance != 0 && !cm.m_citizens.m_buffer[c].Dead) return c; }
                u = cm.m_units.m_buffer[u].m_nextUnit;
            }
            return 0;
        }

        // ---- 0.1.4 诊断：车此刻在路线上的路段和车道（PathUnit.GetPosition，反编译 371059；Position.m_segment/m_lane 370971）----
        internal static void PathPos(ref Vehicle d, out ushort seg, out byte lane)
        {
            seg = 0; lane = 0;
            try
            {
                if (d.m_path == 0) return;
                PathUnit.Position p;
                if (Singleton<PathManager>.instance.m_pathUnits.m_buffer[d.m_path].GetPosition(d.m_pathPositionIndex >> 1, out p)) { seg = p.m_segment; lane = p.m_lane; }
            }
            catch { seg = 0; lane = 0; }
        }

        static string CarJson(ushort v)
        {
            var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer; var info = vs[v].Info; var f = vs[v].GetLastFrameData(); var sz = info.m_generatedInfo.m_size;
            ushort seg; byte lane; PathPos(ref vs[v], out seg, out lane);
            Vector3 fw = f.m_rotation * Vector3.forward; float hd = Mathf.Atan2(fw.x, fw.z) * Mathf.Rad2Deg;
            return "{\"v\":" + v + ",\"info\":" + CTrace.S(info.name) + ",\"ai\":" + CTrace.S(info.m_vehicleAI != null ? info.m_vehicleAI.GetType().Name : "") + ",\"len\":" + CTrace.N(sz.z) + ",\"wid\":" + CTrace.N(sz.x)
                 + ",\"kmh\":" + CTrace.N(new Vector2(f.m_velocity.x, f.m_velocity.z).magnitude * KmhPerUnit) + ",\"head\":" + CTrace.N(hd) + ",\"seg\":" + seg + ",\"lane\":" + lane
                 + ",\"road\":" + CTrace.S(seg != 0 ? SegName(seg) : "") + ",\"pos\":" + CTrace.P(f.m_position) + ",\"y\":" + CTrace.N(f.m_position.y) + "}";
        }

        // 两车关系：中心距离、车身中心线最近距离（判定用的就是它）与门槛、横向距离（对方偏离我车头方向的距离）、朝向夹角、是否同一路段/相邻路段
        static string CrashGeom(ushort a, ushort b)
        {
            try
            {
                var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer; var segs = Singleton<NetManager>.instance.m_segments.m_buffer;
                var fa = vs[a].GetLastFrameData(); var fb = vs[b].GetLastFrameData();
                Vector3 d = fb.m_position - fa.m_position; d.y = 0;
                float u, t; float gap = Mathf.Sqrt(vs[a].m_segment.DistanceSqr(vs[b].m_segment, out u, out t));
                Vector3 sa = vs[a].Info.m_generatedInfo.m_size, sb = vs[b].Info.m_generatedInfo.m_size;
                float thr = (sa.x + sb.x) * 0.5f * Settings.I.OverlapPct / 100f;
                Vector3 fwa = fa.m_rotation * Vector3.forward; fwa.y = 0; if (fwa.sqrMagnitude < 1e-4f) fwa = Vector3.forward; fwa.Normalize();
                Vector3 fwb = fb.m_rotation * Vector3.forward; fwb.y = 0; if (fwb.sqrMagnitude < 1e-4f) fwb = Vector3.forward; fwb.Normalize();
                float lateral = Mathf.Abs(fwa.x * d.z - fwa.z * d.x), along = Vector3.Dot(fwa, d), ang = Vector3.Angle(fwa, fwb);
                ushort sgA, sgB; byte la, lb; PathPos(ref vs[a], out sgA, out la); PathPos(ref vs[b], out sgB, out lb);
                bool same = sgA != 0 && sgA == sgB;
                ushort node = 0;
                if (!same && sgA != 0 && sgB != 0)
                {
                    ushort a0 = segs[sgA].m_startNode, a1 = segs[sgA].m_endNode, b0 = segs[sgB].m_startNode, b1 = segs[sgB].m_endNode;
                    node = (a0 == b0 || a0 == b1) ? a0 : (a1 == b0 || a1 == b1) ? a1 : (ushort)0;
                }
                string rel = ang < 35f ? "同向" : ang > 145f ? "对向" : "交叉";
                string where = same ? "同一路段" : node != 0 ? "相邻路段（路口）" : (sgA == 0 || sgB == 0) ? "路段未知" : "不相连的两条路段";
                return "\"geom\":{\"dist\":" + CTrace.N(d.magnitude) + ",\"body_gap\":" + CTrace.N(gap) + ",\"thr\":" + CTrace.N(thr) + ",\"lateral\":" + CTrace.N(lateral) + ",\"along\":" + CTrace.N(along)
                     + ",\"angle\":" + CTrace.N(ang) + ",\"dy\":" + CTrace.N(fb.m_position.y - fa.m_position.y) + ",\"same_seg\":" + (same ? "true" : "false") + ",\"shared_node\":" + node
                     + ",\"rel\":" + CTrace.S(rel) + ",\"where\":" + CTrace.S(where) + "},\"car_a\":" + CarJson(a) + ",\"car_b\":" + CarJson(b);
            }
            catch (System.Exception e) { return "\"geom_err\":" + CTrace.S(e.Message); }
        }

        internal static void CreateAccident(ushort a, ushort b, float kmh, byte lv, Vector3 mid, uint now, bool manual, string extra)
        {
            var s = Settings.I; var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer;
            var acc = new Acc { Id = NextId++, Level = lv, Pos = mid, Start = now, Kmh = kmh, When = Clock() };
            string geom = CrashGeom(a, b);   // 0.1.4 诊断：两车所在路段/车道、朝向、车身距离，滑行前记
            // 0.1.4：撞成一团后的共同速度（按车身面积当质量），两车都按它滑；对撞时两边抵消基本原地停，不再各自往前冲开 20 米
            Vector3 va = vs[a].GetLastFrameVelocity(), vb = vs[b].GetLastFrameVelocity(); va.y = 0; vb.y = 0;
            Vector3 za = vs[a].Info.m_generatedInfo.m_size, zb = vs[b].Info.m_generatedInfo.m_size;
            float ma = Mathf.Max(1f, za.x * za.z), mb = Mathf.Max(1f, zb.x * zb.z);
            Vector3 vShared = (va * ma + vb * mb) / (ma + mb);
            ushort seg = NearestRoad(mid, 40f); acc.Where = seg != 0 ? SegName(seg) : "路口";
            // 撞的一方：沿自己车头方向更快靠近对方的那辆，车头甩满角度；被撞的甩一半
            Vector3 dab = vs[b].GetLastFramePosition() - vs[a].GetLastFramePosition();
            float ca = Vector3.Dot(vs[a].GetLastFrameVelocity(), dab), cb = -Vector3.Dot(vs[b].GetLastFrameVelocity(), dab);
            foreach (var v in new[] { a, b })
            {
                var info = vs[v].Info; var sz = info.m_generatedInfo.m_size;
                var car = new Car { V = v, InfoIdx = vs[v].m_infoIndex, Len = Mathf.Max(2f, sz.z), Wid = Mathf.Max(1f, sz.x), Big = sz.z >= s.BigCarLen, Passenger = info.m_vehicleAI is PassengerCarAI, Driver = DriverOf(v), SlideV = vShared };
                bool striker = (v == a) == (ca >= cb);
                float ang = s.SpinDeg * (striker ? 1f : 0.5f) * (rnd.Int32(2u) == 0 ? 1f : -1f);
                car.SpinTo = vs[v].GetLastFrameData().m_rotation * Quaternion.Euler(0f, ang, 0f);
                acc.Cars.Add(car);
                VRole[v] = 1; VAcc[v] = acc.Id; VInfo[v] = car.InfoIdx; VObj[v] = car;
            }
            if (lv >= 1)
            {
                var cand = new List<int>(); for (int i = 0; i < acc.Cars.Count; i++) if (acc.Cars[i].Passenger && acc.Cars[i].Driver != 0) cand.Add(i);
                if (cand.Count > 0) { acc.VCar = cand[rnd.Int32((uint)cand.Count)]; acc.Victim = acc.Cars[acc.VCar].Driver; acc.Dead = lv == 2; acc.VictimAt = now + 96; }
                else acc.VSt = 7;   // 货车/服务车：无伤亡，只处理车
            }
            else acc.VSt = 7;
            acc.NextPol = now + 64; acc.NextTow = now + 128; acc.NextSmoke = now + 32;
            Accs[acc.Id] = acc; TotalAcc++; Crashes.Enqueue(now);
            Cooldowns.Add(new Vector4(mid.x, mid.y, mid.z, now + H(s.CooldownHours)));
            Effect(ImpactFx, mid, 1f); Sound(lv, mid);
            string who = acc.Victim != 0 ? (acc.Dead ? "，司机" + CName(acc.Victim) + "当场死亡" : "，司机" + CName(acc.Victim) + "受伤") : "";
            Log($"「{acc.Where}」发生{LevelName(lv)}车祸（接近 {kmh:0} km/h{(manual ? "，手动" : "")}）{who}", mid, LevelColor(lv), 0, a);
            CTrace.E("crash", $"\"acc\":{acc.Id},\"lv\":{lv},\"kmh\":{CTrace.N(kmh)},\"cars\":[{a},{b}],\"victim\":{acc.Victim},\"victim_name\":{CTrace.S(CName(acc.Victim))},\"dead\":{(acc.Dead ? "true" : "false")},\"pos\":{CTrace.P(mid)},\"where\":{CTrace.S(acc.Where)},\"manual\":{(manual ? "true" : "false")}" + "," + geom + (extra.Length > 0 ? "," + extra : ""));
            if (lv == 2 && s.Chirp) Chirp(acc);
            if (s.AutoJump) { JumpPos = mid; JumpCit = 0; JumpVeh = a; JumpReq = true; }
        }

        // 手动制造（面板按钮，测试用）：镜头处最近的一辆行驶中的车 + 它 40 米内最近的另一辆
        internal static void ManualCrash(Vector3 pos, byte lv)
        {
            var vm = Singleton<VehicleManager>.instance; var vs = vm.m_vehicles.m_buffer; ushort best = 0; float bd = 300f * 300f;
            for (int i = 1; i < vs.Length; i++) { ushort v = (ushort)i; if (!Candidate(v, ref vs[v])) continue; float d = (vs[v].GetLastFramePosition() - pos).sqrMagnitude; if (d < bd) { bd = d; best = v; } }
            ushort other = 0; float od = 40f * 40f;
            if (best != 0) { Vector3 p0 = vs[best].GetLastFramePosition(); for (int i = 1; i < vs.Length; i++) { ushort v = (ushort)i; if (v == best || !Candidate(v, ref vs[v])) continue; var p1 = vs[v].GetLastFramePosition(); if (Mathf.Abs(p1.y - p0.y) > Settings.I.HeightTol) continue; float d = (p1 - p0).sqrMagnitude; if (d < od) { od = d; other = v; } } }
            if (best == 0 || other == 0) { Log("镜头附近没找到两辆挨着的行驶中的车，没造成车祸", pos, EvGray); return; }
            float kmh = lv == 0 ? Settings.I.TriggerKmh + 1f : lv == 1 ? (Settings.I.Level1Kmh + Settings.I.Level2Kmh) / 2f : Settings.I.Level2Kmh + 10f;
            CreateAccident(best, other, kmh, lv, (vs[best].GetLastFramePosition() + vs[other].GetLastFramePosition()) * 0.5f, Now, true, "");
        }

        static void BuildSnap(uint now)
        {
            var list = new List<AccView>();
            foreach (var a in Accs.Values)
            {
                var v = new AccView { Id = a.Id, Level = a.Level, Pos = a.Pos, Where = a.Where, When = a.When, Victim = a.Victim, Dead = a.Dead, VInst = a.VInst, Helper = a.Helper, HInst = a.HInst, Med1 = a.Med1, Med2 = a.Med2, MedCit1 = a.MedCit1, MedCit2 = a.MedCit2, Phase = PhaseText(a) };
                var cv = new List<ushort>(); var ci = new List<ushort>(); foreach (var c in a.Cars) if (c.Fate < 2) { cv.Add(c.V); ci.Add(c.InfoIdx); }
                var rv = new List<ushort>(); var ri = new List<ushort>(); var rk = new List<byte>(); foreach (var r in a.Resc) if (r.St < 3) { rv.Add(r.V); ri.Add(r.InfoIdx); rk.Add(r.Kind); }
                v.CarV = cv.ToArray(); v.CarInfo = ci.ToArray(); v.RescV = rv.ToArray(); v.RescInfo = ri.ToArray(); v.RescKind = rk.ToArray();
                list.Add(v);
            }
            Snap = list.ToArray();
        }

        static string PhaseText(Acc a)
        {
            if (a.Level == 0) return "双闪停车，稍后各自离开";
            var parts = new List<string>();
            switch (a.VSt)
            {
                case 0: parts.Add(a.Dead ? "司机卡在车里" : "伤员在车里"); break;
                case 1: parts.Add(a.Dead ? "死者躺在车边" : "伤员躺在车边"); break;
                case 2: parts.Add((a.Dead ? "死者" : "伤员") + "正被拉到路边"); break;
                case 3: parts.Add(a.Dead ? "死者躺在路边" : "伤员在路边等救护车"); break;
                case 4: parts.Add("伤员已上救护车"); break;
                case 5: parts.Add("伤员等不到车，自己回家"); break;
                case 6: parts.Add("遗体已移走"); break;
            }
            foreach (var r in a.Resc) { if (r.St >= 3) continue; parts.Add(KindName(r.Kind) + (r.St == 0 ? "在途" : r.St == 1 ? "靠边中" : "到场")); }
            int left = 0; foreach (var c in a.Cars) if (c.Fate == 0) left++;
            int towing = 0; foreach (var c in a.Cars) if (c.Fate == 1) towing++;
            if (left > 0) parts.Add($"事故车 {left} 辆待拖"); if (towing > 0) parts.Add($"拖走中 {towing} 辆");
            return string.Join("，", parts.ToArray());
        }
        internal static string KindName(byte k) => k == 0 ? "警车" : k == 1 ? "救护车" : k == 2 ? "养护车" : k == 3 ? "灾难救援车" : k == 4 ? "消防车" : "灵车";
    }
}
