// 人：伤员/死者（事故车里的真实司机）、帮手（另一辆车的司机或路人，临时接管）、医护（原版同款临时医护人员）
// 身份不变：伤员/死者用他自己的市民 ID 建实体；帮手只接管他已有的实体，用完交还原版。只有临时医护是新建的市民。
using System;
using ColossalFramework;
using UnityEngine;

namespace CarCrash
{
    public static partial class C
    {
        internal static readonly ushort[] IMate = new ushort[65536];
        internal static readonly bool[] IDead = new bool[65536];
        internal static readonly sbyte[] ISide = new sbyte[65536];
        internal static float MetersPerFrame = 0.061f;   // 原版行人每模拟帧约 0.061 米 × m_walkSpeed（ZombieOutbreak 运行时标定过）
        static readonly Color32 CorpseColor = new Color32(120, 20, 20, 255);

        internal static bool InstOk(ushort o, uint c)
        {
            var insts = Singleton<CitizenManager>.instance.m_instances.m_buffer;
            return o != 0 && c != 0 && (insts[o].m_flags & CitizenInstance.Flags.Created) != 0 && insts[o].m_citizen == c;
        }

        static void InitInst(ushort o, Vector3 p, Quaternion q)
        {
            var insts = Singleton<CitizenManager>.instance.m_instances.m_buffer;
            insts[o].m_frame0.m_position = insts[o].m_frame1.m_position = insts[o].m_frame2.m_position = insts[o].m_frame3.m_position = p;
            insts[o].m_frame0.m_rotation = insts[o].m_frame1.m_rotation = insts[o].m_frame2.m_rotation = insts[o].m_frame3.m_rotation = q;
            insts[o].m_frame0.m_velocity = insts[o].m_frame1.m_velocity = insts[o].m_frame2.m_velocity = insts[o].m_frame3.m_velocity = Vector3.zero;
            insts[o].m_targetPos = new Vector4(p.x, p.y, p.z, 1f);
            insts[o].m_flags &= ~(CitizenInstance.Flags.InsideBuilding | CitizenInstance.Flags.Panicking | CitizenInstance.Flags.SittingDown | CitizenInstance.Flags.EnteringVehicle | CitizenInstance.Flags.WaitingPath);
        }

        static void SetRole(ushort o, byte role, uint c, Acc a) { IRole[o] = role; ICit[o] = c; IAcc[o] = a.Id; ILast[o] = 0; }

        static void SpawnVictim(Acc a, uint now)
        {
            var cm = Singleton<CitizenManager>.instance; var cits = cm.m_citizens.m_buffer; var insts = cm.m_instances.m_buffer; var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer;
            var car = a.Cars[a.VCar]; uint c = a.Victim;
            if ((cits[c].m_flags & Citizen.Flags.Created) == 0 || cits[c].Dead || car.Fate != 0 || cits[c].m_vehicle != car.V) { CTrace.E("anomaly", $"\"acc\":{a.Id},\"what\":\"victim_gone_before_spawn\",\"cit\":{c}"); a.Victim = 0; a.VSt = 7; return; }
            var f = vs[car.V].GetLastFrameData();
            Vector3 right = f.m_rotation * Vector3.right; right.y = 0; if (right.sqrMagnitude < 0.01f) right = Vector3.right; right.Normalize();
            Vector3 door = f.m_position + right * (car.Wid * 0.5f + 0.7f);
            ushort old = cits[c].m_instance;
            if (old != 0) cm.ReleaseCitizenInstance(old);   // 他坐车时那个不在网格里的实体；人（市民 ID）不变
            cits[c].SetVehicle(c, 0, 0u);
            var info = cits[c].GetCitizenInfo(c); ushort o;
            if (info == null || !cm.CreateCitizenInstance(out o, ref rnd, info, c)) { CTrace.E("anomaly", $"\"acc\":{a.Id},\"what\":\"victim_instance_fail\",\"cit\":{c}"); a.VSt = 1; a.VInst = 0; if (a.Dead) FinishDeath(a); else GoHome(a, "没能生成实体"); return; }
            cits[c].m_instance = o; cits[c].CurrentLocation = Citizen.Location.Moving;
            Vector3 fw = right; InitInst(o, door, Quaternion.LookRotation(fw));
            if (a.Dead) { insts[o].m_flags |= CitizenInstance.Flags.CustomColor; insts[o].m_color = CorpseColor; }
            try { insts[o].Spawn(o); } catch (Exception e) { Debug.LogWarning("[CarCrash] 伤员 Spawn 失败: " + e.Message); }
            a.VInst = o; IDead[o] = a.Dead; ILie[o] = Quaternion.LookRotation(fw) * Quaternion.Euler(-90f, 0f, 0f);
            Vector3 curb; bool hasCurb = FindCurb(door, 150f, out curb);
            if (!hasCurb) curb = door;
            IDest[o] = curb;
            if (a.Dead) Killed++; else Injured++;
            string nm = CName(c);
            if ((curb - door).sqrMagnitude > 30f * 30f)
            {   // 路段上没有人行道（高速等）：直接放到最近有人行道的点
                InitInst(o, curb, ILie[o]); SetRole(o, a.Dead ? (byte)8 : (byte)1, c, a); a.VSt = 3; a.Curb = curb; ArriveCurb(a, now, true);
            }
            else
            {
                a.Curb = curb; FindHelper(a, door, now);
                if (a.HKind == 0) { SetRole(o, 2, c, a); a.VSt = 2; } else { SetRole(o, a.Dead ? (byte)8 : (byte)1, c, a); a.VSt = 1; }
            }
            a.VictimAt = now;
            Log($"{nm}{(a.Dead ? "在车祸中身亡" : "在车祸中受伤倒地")}（{(a.HKind == 1 ? "另一辆车的司机" + CName(a.Helper) + "下车帮忙" : a.HKind == 2 ? "路人" + CName(a.Helper) + "过来帮忙" : a.VSt == 3 ? "附近没人行道，直接移到最近的路边" : "没人帮忙，自己慢慢挪到路边")}）", door, a.Dead ? LvRed : LvOrange, c);
            CTrace.E("victim", $"\"acc\":{a.Id},\"cit\":{c},\"name\":{CTrace.S(nm)},\"inst\":{o},\"dead\":{(a.Dead ? "true" : "false")},\"curb\":{CTrace.P(curb)},\"curb_dist\":{CTrace.N((curb - door).magnitude)},\"helper\":{a.Helper},\"helper_kind\":{a.HKind}");
        }

        static void FindHelper(Acc a, Vector3 door, uint now)
        {
            var cm = Singleton<CitizenManager>.instance; var cits = cm.m_citizens.m_buffer; var insts = cm.m_instances.m_buffer; var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer;
            // 1. 另一辆车没受伤的司机：接管他自己的实体下车
            for (int i = 0; i < a.Cars.Count; i++)
            {
                var car = a.Cars[i]; if (i == a.VCar || !car.Passenger || car.Driver == 0 || car.Fate != 0) continue;
                uint d = car.Driver; ushort o = cits[d].m_instance;
                if (!InstOk(o, d) || cits[d].Dead || cits[d].m_vehicle != car.V) continue;
                var f = vs[car.V].GetLastFrameData(); Vector3 right = f.m_rotation * Vector3.right; right.y = 0; right.Normalize();
                cits[d].SetVehicle(d, 0, 0u);
                InitInst(o, f.m_position + right * (car.Wid * 0.5f + 0.7f), f.m_rotation);
                try { insts[o].Spawn(o); } catch { }
                SetRole(o, 3, d, a); IMate[o] = a.VInst; IMate[a.VInst] = o;
                a.Helper = d; a.HInst = o; a.HKind = 1; a.HelperUntil = now + H(0.3f) + H(Settings.I.HelperWaitHours); return;
            }
            // 2. 附近路过的行人（居民或游客；跳过等车、骑车、被别的 mod 染色的人）
            float r = Settings.I.HelperRadius; ushort best = 0; float bd = r * r;
            float cell = CitizenManager.CITIZENGRID_CELL_SIZE; int res = CitizenManager.CITIZENGRID_RESOLUTION;
            int x0 = Mathf.Max((int)((door.x - r) / cell + res / 2f), 0), x1 = Mathf.Min((int)((door.x + r) / cell + res / 2f), res - 1);
            int z0 = Mathf.Max((int)((door.z - r) / cell + res / 2f), 0), z1 = Mathf.Min((int)((door.z + r) / cell + res / 2f), res - 1);
            var bad = CitizenInstance.Flags.Underground | CitizenInstance.Flags.Transition | CitizenInstance.Flags.InsideBuilding | CitizenInstance.Flags.WaitingTransport | CitizenInstance.Flags.WaitingTaxi
                      | CitizenInstance.Flags.EnteringVehicle | CitizenInstance.Flags.CustomColor | CitizenInstance.Flags.SittingDown | CitizenInstance.Flags.WaitingPath | CitizenInstance.Flags.RidingBicycle | CitizenInstance.Flags.Panicking;
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    ushort i = cm.m_citizenGrid[z * res + x]; int guard = 0;
                    while (i != 0 && guard++ < 65536)
                    {
                        uint k = insts[i].m_citizen;
                        if (k != 0 && k != a.Victim && IRole[i] == 0 && (insts[i].m_flags & (CitizenInstance.Flags.Created | CitizenInstance.Flags.Character)) == (CitizenInstance.Flags.Created | CitizenInstance.Flags.Character)
                            && (insts[i].m_flags & bad) == 0 && cits[k].m_vehicle == 0 && !cits[k].Dead && insts[i].Info != null && (insts[i].Info.m_citizenAI is ResidentAI || insts[i].Info.m_citizenAI is TouristAI))
                        {
                            Vector3 p = insts[i].GetLastFramePosition(); float d2 = (p - door).sqrMagnitude;
                            if (d2 < bd && Mathf.Abs(p.y - door.y) < 3f) { bd = d2; best = i; }
                        }
                        i = insts[i].m_nextGridInstance;
                    }
                }
            if (best == 0) return;
            SetRole(best, 3, insts[best].m_citizen, a); IMate[best] = a.VInst; IMate[a.VInst] = best;
            a.Helper = insts[best].m_citizen; a.HInst = best; a.HKind = 2; a.HelperUntil = now + H(0.3f) + H(Settings.I.HelperWaitHours);
        }

        // 帮手交还原版：司机实体按他原来的目的地重新寻路（车已拖走就步行/坐车由原版决定）；路人直接接着走他原来的路
        static void ReleaseHelper(Acc a)
        {
            ushort o = a.HInst; uint k = a.Helper; byte kind = a.HKind; a.HInst = 0; a.HKind = 0;
            if (kind == 0 || !InstOk(o, k) || IRole[o] < 3 || IRole[o] > 5) { if (o != 0 && InstOk(o, k) && IRole[o] >= 3 && IRole[o] <= 5) IRole[o] = 0; return; }
            IRole[o] = 0;
            if (kind == 1)
            {
                var cm = Singleton<CitizenManager>.instance; var insts = cm.m_instances.m_buffer; var cits = cm.m_citizens.m_buffer;
                try
                {
                    if (insts[o].m_path != 0) { Singleton<PathManager>.instance.ReleasePath(insts[o].m_path); insts[o].m_path = 0u; }
                    ushort tgt = insts[o].m_targetBuilding; if (tgt == 0 || (insts[o].m_flags & CitizenInstance.Flags.TargetIsNode) != 0) tgt = cits[k].m_homeBuilding;
                    insts[o].Info.m_citizenAI.SetTarget(o, ref insts[o], tgt, false);
                }
                catch (Exception e) { Debug.LogWarning("[CarCrash] 帮手交还原版失败: " + e.Message); }
            }
            CTrace.E("helper_release", $"\"acc\":{a.Id},\"cit\":{k},\"kind\":{kind}");
        }

        internal static void ArriveCurb(Acc a, uint now, bool teleported)
        {
            a.VSt = 3; a.CorpseUntil = now + H(Settings.I.CorpseHours);
            if (a.HKind != 0 && InstOk(a.HInst, a.Helper)) { IRole[a.HInst] = 5; a.HelperUntil = now + H(Settings.I.HelperWaitHours); }
            CTrace.E("at_curb", $"\"acc\":{a.Id},\"cit\":{a.Victim},\"teleported\":{(teleported ? "true" : "false")}");
        }

        static void StepVictim(Acc a, uint now)
        {
            if (a.Victim == 0 || a.VSt >= 4) { if (a.HKind != 0) ReleaseHelper(a); return; }
            if (a.VSt == 0) { if (now >= a.VictimAt) SpawnVictim(a, now); return; }
            ushort o = a.VInst;
            if (!InstOk(o, a.Victim) || IRole[o] == 0)
            {
                CTrace.E("anomaly", $"\"acc\":{a.Id},\"what\":\"victim_instance_lost\",\"cit\":{a.Victim}");
                a.VInst = 0; if (a.Dead) FinishDeath(a); else GoHome(a, "实体丢失"); return;
            }
            if (a.VSt == 1)
            {
                if (IRole[o] == 2) a.VSt = 2;
                else if (a.HKind == 0 || !InstOk(a.HInst, a.Helper) || now - a.VictimAt > H(0.3f)) { ReleaseHelper(a); IRole[o] = 2; a.VSt = 2; }   // 帮手没来：自己挪
            }
            else if (a.VSt == 2 && (IRole[o] == 1 || IRole[o] == 8)) { ArriveCurb(a, now, false); Log($"{CName(a.Victim)}已被{(a.Helper != 0 ? CName(a.Helper) : "自己")}挪到路边", PosOf(o), EvBlue, a.Victim); }
            else if (a.VSt == 3)
            {
                if (a.HKind != 0 && now >= a.HelperUntil) ReleaseHelper(a);
                if (a.Dead && !Settings.I.SendHearse && now >= a.CorpseUntil) FinishDeath(a);   // 不派灵车：照旧躺一阵后记成死在家里
                else if (a.Dead && Settings.I.SendHearse && now - a.VictimAt > H(Settings.I.HearseWaitHours) && !AmbParked(a)) FinishDeath(a);   // 等不到灵车的兜底
                else if (!a.Dead && now - a.VictimAt > H(Settings.I.InjuryWaitHours) && !AmbParked(a)) GoHome(a, "等不到救护车");
            }
        }
        static bool AmbParked(Acc a) { foreach (var r in a.Resc) if ((r.Kind == 1 || r.Kind == 5) && r.St == 2) return true; return false; }
        static Vector3 PosOf(ushort o) => Singleton<CitizenManager>.instance.m_instances.m_buffer[o].GetLastFramePosition();

        // 伤员等不到车：收回实体，人回家（记成在家生病，原版会按在家病人处理；未实机核实）；没家的游客记成在最近的楼里
        static void GoHome(Acc a, string why)
        {
            var cm = Singleton<CitizenManager>.instance; var cits = cm.m_citizens.m_buffer; uint c = a.Victim;
            ReleaseHelper(a);
            Vector3 p = a.Curb;
            if (InstOk(a.VInst, c)) { p = PosOf(a.VInst); IRole[a.VInst] = 0; cm.ReleaseCitizenInstance(a.VInst); }
            a.VInst = 0;
            if ((cits[c].m_flags & Citizen.Flags.Created) != 0)
            {
                if (a.VSt == 0 && cits[c].m_instance != 0) cm.ReleaseCitizenInstance(cits[c].m_instance);   // 还坐在车里（超时收尾）：收回他坐车时的实体，人不变
                if (cits[c].m_vehicle != 0) cits[c].SetVehicle(c, 0, 0u);
                cits[c].Sick = true;
                if (cits[c].m_homeBuilding != 0) { cits[c].SetVisitplace(c, 0, 0u); cits[c].CurrentLocation = Citizen.Location.Home; }
                else { ushort nb = NearestBuilding(p, 3000f); if (nb != 0) { cits[c].SetVisitplace(c, nb, 0u); cits[c].CurrentLocation = Citizen.Location.Visit; } }
            }
            a.VSt = 5; WentHome++;
            Log($"{CName(c)}{why}，自己起身回家养伤", p, EvGray, c);
            CTrace.E("victim_home", $"\"acc\":{a.Id},\"cit\":{c},\"why\":{CTrace.S(why)}");
        }

        // 死者：照 ZombieOutbreak 尸体流程 —— 收回实体，记成死在家里（原版灵车去家里拉）；没家的游客记成死在最近的楼里。不删人
        internal static void FinishDeath(Acc a)
        {
            var cm = Singleton<CitizenManager>.instance; var cits = cm.m_citizens.m_buffer; uint c = a.Victim;
            ReleaseHelper(a);
            Vector3 p = a.Curb;
            if (InstOk(a.VInst, c)) { p = PosOf(a.VInst); IRole[a.VInst] = 0; cm.ReleaseCitizenInstance(a.VInst); }
            a.VInst = 0;
            if ((cits[c].m_flags & Citizen.Flags.Created) != 0)
            {
                if (a.VSt == 0 && cits[c].m_instance != 0) cm.ReleaseCitizenInstance(cits[c].m_instance);   // 还坐在车里（超时收尾）：收回他坐车时的实体，人不变
                if (cits[c].m_vehicle != 0) cits[c].SetVehicle(c, 0, 0u);
                if (cits[c].m_homeBuilding != 0) { cits[c].SetVisitplace(c, 0, 0u); cits[c].CurrentLocation = Citizen.Location.Home; }
                else { ushort nb = NearestBuilding(p, 3000f); if (nb != 0) { cits[c].SetVisitplace(c, nb, 0u); cits[c].CurrentLocation = Citizen.Location.Visit; } }
                cits[c].Sick = false; cits[c].Dead = true;
            }
            a.VSt = 6;
            Log($"{CName(c)}的遗体已移走（记成死在家里，灵车去家里收）", p, EvGray, c);
            CTrace.E("corpse_done", $"\"acc\":{a.Id},\"cit\":{c},\"home\":{cits[c].m_homeBuilding}");
        }

        internal static ushort NearestBuilding(Vector3 p, float r)
        {
            var bs = Singleton<BuildingManager>.instance.m_buildings.m_buffer; ushort best = 0; float bd = r * r;
            for (int i = 1; i < bs.Length; i++)
            {
                if ((bs[i].m_flags & (Building.Flags.Created | Building.Flags.Deleted | Building.Flags.Abandoned | Building.Flags.Collapsed)) != Building.Flags.Created || bs[i].m_parentBuilding != 0) continue;
                float d = (bs[i].m_position - p).sqrMagnitude; if (d < bd) { bd = d; best = (ushort)i; }
            }
            return best;
        }

        // ---- 医护：照原版 AmbulanceAI.CreateParamedic（反编译 424655，private，照写）：Adult0、从下车门出来、登记在救护车上 ----
        static void SpawnMedics(Acc a, Resc r, uint now)
        {
            var cm = Singleton<CitizenManager>.instance; var cits = cm.m_citizens.m_buffer; var insts = cm.m_instances.m_buffer; var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer;
            var svc = vs[r.V].Info.m_class.m_service;
            bool hearse = r.Kind == 5;   // 0.1.1 灵车：照原版 HearseAI.CreateDriver（439949）用 Male + Senior0，模型的 AI 是 HearseDriverAI
            for (int k = 0; k < 2; k++)
            {
                var info = cm.GetGroupCitizenInfo(ref rnd, svc, hearse ? Citizen.Gender.Male : Citizen.Gender.Female, Citizen.SubCulture.Generic, hearse ? Citizen.AgePhase.Senior0 : Citizen.AgePhase.Adult0);
                if (info == null) break;
                uint mc; if (!cm.CreateCitizen(out mc, 90, rnd.Int32(256u), ref rnd, info.m_gender)) break;
                ushort mi; if (!cm.CreateCitizenInstance(out mi, ref rnd, info, mc)) { cm.ReleaseCitizen(mc); break; }   // 只有临时医护会这样删，和原版一样
                cits[mc].m_instance = mi;
                Vector3 door = vs[r.V].GetRandomDoorPosition(ref rnd, VehicleInfo.DoorType.Exit);
                InitInst(mi, door, vs[r.V].GetLastFrameData().m_rotation);
                try { insts[mi].Spawn(mi); } catch { }
                cits[mc].SetVehicle(mc, r.V, 0u);   // ParamedicAI 逐帧里车为 0 就收回实体（反编译 100268）
                try { info.m_citizenAI.SetTarget(mi, ref insts[mi], vs[r.V].m_sourceBuilding); } catch { }   // ParamedicAI.SetTarget(非 0) 只登记目标、不寻路；留给之后 SetTarget(0) 走原版回车
                SetRole(mi, 6, mc, a); IMate[mi] = a.VInst; ISide[mi] = (sbyte)(k == 0 ? 1 : -1);
                if (k == 0) { a.Med1 = mi; a.MedCit1 = mc; } else { a.Med2 = mi; a.MedCit2 = mc; }
            }
            CTrace.E("medics", $"\"acc\":{a.Id},\"amb\":{r.V},\"m1\":{a.Med1},\"m2\":{a.Med2}");
        }

        // 抬上担架：收回伤员实体，人上救护车（Sick、SetVehicle、m_transferSize++，照原版 ArriveAtTarget 424558–424566）；
        // 删一名医护（原版 CanLeave 同样删多余的那名），另一名的 Info 换成 Adult1 担架模型（ParamedicAI.m_hasStretcher），SetTarget(实体,0) 走回装载门上车
        static void LoadVictim(Acc a, Resc r, uint now)
        {
            var cm = Singleton<CitizenManager>.instance; var cits = cm.m_citizens.m_buffer; var insts = cm.m_instances.m_buffer; var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer;
            uint c = a.Victim;
            if (InstOk(a.VInst, c)) { IRole[a.VInst] = 0; cm.ReleaseCitizenInstance(a.VInst); }
            a.VInst = 0;
            if (a.Dead) { cits[c].Sick = false; cits[c].Dead = true; } else cits[c].Sick = true;   // 0.1.1 死者上灵车：原版 HearseAI.ArriveAtSource 只收 Dead 的人（440087）
            cits[c].SetVehicle(c, r.V, 0u); cits[c].CurrentLocation = Citizen.Location.Moving;
            if (cits[c].m_vehicle != r.V) { if (a.Dead) FinishDeath(a); else GoHome(a, "救护车没位置"); return; }
            vs[r.V].m_transferSize++;
            a.VSt = 4; AmbLoaded++; a.LoadAt = now;
            ReleaseHelper(a);
            if (InstOk(a.Med2, a.MedCit2) && IRole[a.Med2] >= 6) { IRole[a.Med2] = 0; cm.ReleaseCitizenInstance(a.Med2); }
            a.Med2 = 0;
            if (InstOk(a.Med1, a.MedCit1))
            {
                IRole[a.Med1] = 0;
                bool hearse = r.Kind == 5;   // 灵车：原版 CanLeave 换成 Male + Senior1（抬棺模型，HearseDriverAI.m_hasCoffin，反编译 439935 / 97705）
                var st = cm.GetGroupCitizenInfo(ref rnd, vs[r.V].Info.m_class.m_service, hearse ? Citizen.Gender.Male : Citizen.Gender.Female, Citizen.SubCulture.Generic, hearse ? Citizen.AgePhase.Senior1 : Citizen.AgePhase.Adult1);
                if (st != null) insts[a.Med1].Info = st;
                try { insts[a.Med1].Info.m_citizenAI.SetTarget(a.Med1, ref insts[a.Med1], 0); } catch (Exception e) { Debug.LogWarning("[CarCrash] 担架回车失败: " + e.Message); }
            }
            Log(a.Dead ? $"{CName(c)}的遗体被殡葬人员抬上灵车" : $"{CName(c)}被医护抬上担架送上救护车", vs[r.V].GetLastFramePosition(), a.Dead ? EvGray : EvGreen, c, r.V);
            CTrace.E("loaded", $"\"acc\":{a.Id},\"cit\":{c},\"amb\":{r.V},\"transfer\":{vs[r.V].m_transferSize}");
        }

        static void ReleaseMedics(Acc a)
        {
            var cm = Singleton<CitizenManager>.instance;
            if (InstOk(a.Med1, a.MedCit1) && IRole[a.Med1] >= 6) { IRole[a.Med1] = 0; cm.ReleaseCitizenInstance(a.Med1); }
            if (InstOk(a.Med2, a.MedCit2) && IRole[a.Med2] >= 6) { IRole[a.Med2] = 0; cm.ReleaseCitizenInstance(a.Med2); }
            a.Med1 = a.Med2 = 0;
        }
    }
}
