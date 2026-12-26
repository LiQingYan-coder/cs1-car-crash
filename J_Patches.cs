// Harmony 补丁（签名、参数名都在反编译 _ALL.cs 里核过；selfcheck 再按反射核一次）
//   车辆：VehicleAI.SimulationStep(ushort vehicleID, ref Vehicle vehicleData, ushort leaderID, ref Vehicle leaderData, int lodPhysics)（460021）
//         全游戏没有子类重写它；TM:PE 11.9.4 整段替换的是 CarAI 3 参数版，5 参数版它没补。前缀 Priority.First，只认表里的车。
//   行人：ResidentAI / HumanAI 的帧重载 SimulationStep(ushort instanceID, ref CitizenInstance citizenData, ref CitizenInstance.Frame frameData, bool lodPhysics)
//         （ZombieOutbreak 同款，已实测；游客、医护没有自己的帧重载，走 HumanAI）
//   叠加层：NetManager / ToolManager.EndOverlayImpl 后缀；状态文字：市民两个 GetLocalizedStatus 重载、ParamedicAI、各车辆 AI 的 GetLocalizedStatus 后缀
using System;
using System.Reflection;
using ColossalFramework;
using HarmonyLib;
using UnityEngine;

namespace CarCrash
{
    static class Patches
    {
        const string Id = "kiro.carcrash";
        static bool done;
        public static int Ok, Fail;

        public static void Apply()
        {
            if (done) return;
            var h = new Harmony(Id); Ok = Fail = 0;
            void P(Type t, string name, Type[] args, string method)
            {
                try
                {
                    const BindingFlags BF = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                    var m = args == null ? t.GetMethod(name, BF) : t.GetMethod(name, BF, null, args, null);
                    if (m == null) throw new Exception("找不到方法");
                    var hm = new HarmonyMethod(typeof(Patches).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic));
                    if (method.EndsWith("Prefix")) { hm.priority = Priority.First; h.Patch(m, hm); } else h.Patch(m, null, hm);
                    Ok++;
                }
                catch (Exception e) { Fail++; Debug.LogWarning($"[CarCrash] 补丁失败 {t.Name}.{name}: {e.Message}"); }
            }
            var veh5 = new[] { typeof(ushort), typeof(Vehicle).MakeByRefType(), typeof(ushort), typeof(Vehicle).MakeByRefType(), typeof(int) };
            P(typeof(VehicleAI), "SimulationStep", veh5, nameof(CarPrefix));
            // 0.1.4：救援车开到路线终点时原版调 ArriveAtDestination（CarAI 6 参数逐帧 430728，返回 true 就 Unspawn）；
            // 我们派的车没有目标楼，HearseAI/PoliceCarAI.ArriveAtTarget 见 m_targetBuilding == 0 就删车（439381 / 448617）。改成记下「到终点」交给本模组接管靠边
            var arr = new[] { typeof(ushort), typeof(Vehicle).MakeByRefType() };
            P(typeof(AmbulanceAI), "ArriveAtDestination", arr, nameof(ArrivePrefix));
            P(typeof(HearseAI), "ArriveAtDestination", arr, nameof(ArrivePrefix));
            P(typeof(PoliceCarAI), "ArriveAtDestination", arr, nameof(ArrivePrefix));
            P(typeof(MaintenanceTruckAI), "ArriveAtDestination", arr, nameof(ArrivePrefix));
            var ped = new[] { typeof(ushort), typeof(CitizenInstance).MakeByRefType(), typeof(CitizenInstance.Frame).MakeByRefType(), typeof(bool) };
            P(typeof(ResidentAI), "SimulationStep", ped, nameof(PedPrefix));
            P(typeof(HumanAI), "SimulationStep", ped, nameof(PedPrefix));
            P(typeof(NetManager), "EndOverlayImpl", null, nameof(OverlayPost));
            P(typeof(ToolManager), "EndOverlayImpl", null, nameof(OverlayPost));
            var st1 = new[] { typeof(ushort), typeof(CitizenInstance).MakeByRefType(), typeof(InstanceID).MakeByRefType() };
            var st2 = new[] { typeof(uint), typeof(Citizen).MakeByRefType(), typeof(InstanceID).MakeByRefType() };
            P(typeof(ResidentAI), "GetLocalizedStatus", st1, nameof(StatusPost));
            P(typeof(TouristAI), "GetLocalizedStatus", st1, nameof(StatusPost));
            P(typeof(ParamedicAI), "GetLocalizedStatus", st1, nameof(StatusPost));
            P(typeof(HearseDriverAI), "GetLocalizedStatus", st1, nameof(StatusPost));   // 0.1.1
            P(typeof(ResidentAI), "GetLocalizedStatus", st2, nameof(StatusPost2));
            P(typeof(TouristAI), "GetLocalizedStatus", st2, nameof(StatusPost2));
            var vst = new[] { typeof(ushort), typeof(Vehicle).MakeByRefType(), typeof(InstanceID).MakeByRefType() };
            P(typeof(PassengerCarAI), "GetLocalizedStatus", vst, nameof(VehStatusPost));
            P(typeof(CargoTruckAI), "GetLocalizedStatus", vst, nameof(VehStatusPost));
            P(typeof(BusAI), "GetLocalizedStatus", vst, nameof(VehStatusPost));
            P(typeof(TaxiAI), "GetLocalizedStatus", vst, nameof(VehStatusPost));
            P(typeof(AmbulanceAI), "GetLocalizedStatus", vst, nameof(VehStatusPost));
            P(typeof(HearseAI), "GetLocalizedStatus", vst, nameof(VehStatusPost));   // 0.1.1
            P(typeof(PoliceCarAI), "GetLocalizedStatus", vst, nameof(VehStatusPost));
            P(typeof(MaintenanceTruckAI), "GetLocalizedStatus", vst, nameof(VehStatusPost));
            P(typeof(DisasterResponseVehicleAI), "GetLocalizedStatus", vst, nameof(VehStatusPost));
            P(typeof(FireTruckAI), "GetLocalizedStatus", vst, nameof(VehStatusPost));
            done = true;
            Debug.Log($"[CarCrash] Patching result: {(Fail == 0 ? "Success" : "Partial")}，成功 {Ok}，失败 {Fail}");
        }

        public static void Remove() { if (done) { new Harmony(Id).UnpatchAll(Id); done = false; } }

        static int vehErr, pedErr;
        static bool CarPrefix(VehicleAI __instance, ushort vehicleID, ref Vehicle vehicleData, ushort leaderID, ref Vehicle leaderData, int lodPhysics)
        {
            C.VehHits++;
            if (C.VRole[vehicleID] == 0) return true;
            try
            {
                if ((vehicleData.m_flags & Vehicle.Flags.Spawned) == 0) return true;
                return !C.StepVehicle(__instance, vehicleID, ref vehicleData);
            }
            catch (Exception e) { if (vehErr++ < 5) Debug.LogError("[CarCrash] 车辆接管异常（交还原版）: " + e); C.ClearV(vehicleID); return true; }
        }

        static int arrErr;
        static bool ArrivePrefix(ushort vehicleID, ref Vehicle vehicleData, ref bool __result)
        {
            try
            {
                if (!C.Loaded || C.VRole[vehicleID] != 2 || C.VInfo[vehicleID] != vehicleData.m_infoIndex) return true;
                var r = C.VObj[vehicleID] as Resc; if (r == null) return true;
                r.PathEnd = true; __result = false; return false;   // 不让原版删车，下一步 StepVehicle 接管靠边
            }
            catch (Exception e) { if (arrErr++ < 5) Debug.LogError("[CarCrash] 到终点接管异常（交还原版）: " + e); return true; }
        }

        static bool PedPrefix(ushort instanceID, ref CitizenInstance citizenData, ref CitizenInstance.Frame frameData)
        {
            if (C.IRole[instanceID] == 0) return true;
            try { if (C.StepPed(instanceID, ref citizenData, ref frameData)) { C.PedHits++; return false; } return true; }
            catch (Exception e) { if (pedErr++ < 5) Debug.LogError("[CarCrash] 行人接管异常（交还原版）: " + e); C.IRole[instanceID] = 0; return true; }
        }

        // 叠加层：事故点按等级上色画圈（黄/橙/红），伤员脚下小圈，救援车蓝圈。只读快照，不等模拟线程
        static int lastFrame = -1;
        static void OverlayPost(RenderManager.CameraInfo cameraInfo)
        {
            if (!C.Loaded || !Settings.I.Rings) return;
            if (Time.frameCount == lastFrame) return; lastFrame = Time.frameCount;
            var snap = C.Snap; if (snap == null || snap.Length == 0) return;
            try
            {
                var fx = Singleton<RenderManager>.instance.OverlayEffect;
                var insts = Singleton<CitizenManager>.instance.m_instances.m_buffer; var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer;
                float pulse = 1f + 0.15f * Mathf.Sin(Time.realtimeSinceStartup * 5f);
                foreach (var a in snap)
                {
                    var col = C.LevelColor(a.Level); col.a = 0.75f;
                    fx.DrawCircle(cameraInfo, col, a.Pos, Settings.I.RingSize * 2f * pulse, a.Pos.y - 20f, a.Pos.y + 20f, false, true);
                    if (a.VInst != 0 && (insts[a.VInst].m_flags & CitizenInstance.Flags.Created) != 0 && insts[a.VInst].m_citizen == a.Victim)
                    { Vector3 p = insts[a.VInst].GetSmoothPosition(a.VInst); fx.DrawCircle(cameraInfo, a.Dead ? new Color(0.5f, 0f, 0f, 0.9f) : new Color(1f, 1f, 1f, 0.85f), p, 3f, p.y - 10f, p.y + 10f, false, true); }
                    for (int i = 0; i < a.RescV.Length; i++)
                    {
                        ushort v = a.RescV[i]; if ((vs[v].m_flags & Vehicle.Flags.Created) == 0 || vs[v].m_infoIndex != a.RescInfo[i]) continue;
                        Vector3 p = vs[v].GetSmoothPosition(v); fx.DrawCircle(cameraInfo, new Color(0.3f, 0.55f, 1f, 0.8f), p, 6f, p.y - 10f, p.y + 10f, false, true);
                    }
                }
            }
            catch { }
        }

        static void StatusPost(ref CitizenInstance data, ref InstanceID target, ref string __result) => Status(data.m_citizen, ref target, ref __result);
        static void StatusPost2(uint citizenID, ref InstanceID target, ref string __result) => Status(citizenID, ref target, ref __result);
        static void Status(uint citizen, ref InstanceID target, ref string __result)
        {
            if (!C.Loaded || citizen == 0) return;
            ushort o = Singleton<CitizenManager>.instance.m_citizens.m_buffer[citizen].m_instance;
            if (o == 0 || C.IRole[o] == 0 || C.ICit[o] != citizen) return;
            switch (C.IRole[o])
            {
                case 1: __result = "车祸受伤，躺在路边等救护车"; break;
                case 2: __result = C.IDead[o] ? "车祸身亡，遗体正被移到路边" : "车祸受伤，正被拉到路边"; break;
                case 3: __result = "看到车祸，过去帮忙"; break;
                case 4: __result = "正把伤员拉到路边"; break;
                case 5: __result = "守在伤员身边"; break;
                case 6: case 7: __result = Singleton<CitizenManager>.instance.m_instances.m_buffer[o].Info?.m_citizenAI is HearseDriverAI ? "殡葬人员：收殓车祸遇难者" : "医护：抢救车祸伤员"; break;
                case 8: __result = "车祸身亡（躺在路边）"; break;
                default: return;
            }
            C.Relabel(o, ref __result);   // 0.1.8：外部伤亡（如被直升机枪击）把「车祸」换成原因
            target = InstanceID.Empty;
        }

        static void VehStatusPost(ushort vehicleID, ref string __result)
        {
            if (!C.Loaded || C.VRole[vehicleID] == 0) return;
            if (Singleton<VehicleManager>.instance.m_vehicles.m_buffer[vehicleID].m_infoIndex != C.VInfo[vehicleID]) return;
            switch (C.VRole[vehicleID])
            {
                case 1: { Acc a = null; try { C.Accs.TryGetValue(C.VAcc[vehicleID], out a); } catch { } byte lv = a != null ? a.Level : (byte)0; __result = $"发生{C.LevelName(lv)}车祸，{(lv == 0 ? "双闪停车" : "稍后清走")}"; break; }
                case 2: __result = "赶往车祸现场 · " + __result; break;
                case 3: __result = "在车祸现场靠边停车处理"; break;
                case 4: __result = "事故车，正被拖走"; break;
            }
        }
    }
}
