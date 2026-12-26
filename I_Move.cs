// 逐帧接管：车辆（VehicleAI 5 参数逐帧前缀里调 StepVehicle）、行人（ResidentAI/HumanAI 帧重载前缀里调 StepPed）
// 车辆接管时照原版 VehicleAI.SimulationStep 5 参数版（反编译 460021–460058）自己收尾：跨格 RemoveFromGrid/AddToGrid → FrameDataUpdated（重算 m_segment，
// 不然后车会穿过事故车）→ SetFrameData。托管期间每步清 Congestion、m_blockCounter、m_waitCounter，置 Stopped（原版 100/150 删车、PassengerCarAI 清 Stopped 的问题都绕开）。
using ColossalFramework;
using UnityEngine;

namespace CarCrash
{
    public static partial class C
    {
        static void Commit(VehicleAI ai, ushort id, ref Vehicle d, ref Vehicle.Frame f, Vector3 oldPos)
        {
            var vm = Singleton<VehicleManager>.instance;
            if ((d.m_flags & Vehicle.Flags.Spawned) != 0)
            {
                bool large = d.Info != null && d.Info.m_isLargeVehicle;
                float cs = large ? 320f : 32f, off = large ? 27f : 270f; int mx = large ? 53 : 539;
                int x0 = Mathf.Clamp((int)(oldPos.x / cs + off), 0, mx), z0 = Mathf.Clamp((int)(oldPos.z / cs + off), 0, mx);
                int x1 = Mathf.Clamp((int)(f.m_position.x / cs + off), 0, mx), z1 = Mathf.Clamp((int)(f.m_position.z / cs + off), 0, mx);
                if (x0 != x1 || z0 != z1) { vm.RemoveFromGrid(id, ref d, large, x0, z0); vm.AddToGrid(id, ref d, large, x1, z1); }
            }
            d.m_flags = (d.m_flags | Vehicle.Flags.Stopped) & ~Vehicle.Flags.Congestion;
            d.m_blockCounter = 0; d.m_waitCounter = 0;
            ai.FrameDataUpdated(id, ref d, ref f);
            d.SetFrameData(Singleton<SimulationManager>.instance.m_currentFrameIndex, f);
        }

        // 返回 true = 我们推进了这一步（前缀 return false）
        internal static bool StepVehicle(VehicleAI ai, ushort id, ref Vehicle d)
        {
            if (VInfo[id] != d.m_infoIndex || VObj[id] == null) { ClearV(id); return false; }
            byte role = VRole[id]; uint now = Singleton<SimulationManager>.instance.m_currentFrameIndex;
            var f = d.GetLastFrameData(); Vector3 old = f.m_position;
            bool blink = ((now + id) & 0x10) != 0;
            if (role == 1)
            {   // 事故车：先滑行、车头甩出去，再停住打双闪
                var car = (Car)VObj[id];
                if (car.Sliding)
                {   // 0.1.4：按撞成一团后的共同速度滑（CreateAccident 里算的 SlideV），总滑行不超过 SlideMax 米
                    Vector3 v = car.SlideV * Settings.I.BrakeKeep; v.y = 0;
                    float left = Mathf.Max(0f, Settings.I.SlideMax - car.Slid), m = v.magnitude;
                    if (m > left) { v = m > 1e-4f ? v * (left / m) : Vector3.zero; m = left; }
                    if (m < 0.05f) { v = Vector3.zero; car.Sliding = false; }
                    car.SlideV = v; car.Slid += m;
                    f.m_position += v; f.m_velocity = v;
                    f.m_rotation = Quaternion.RotateTowards(f.m_rotation, car.SpinTo, 12f);
                }
                else { f.m_velocity = Vector3.zero; f.m_rotation = Quaternion.RotateTowards(f.m_rotation, car.SpinTo, 4f); }
                f.m_swayVelocity = Vector3.zero; f.m_steerAngle = 0f; f.m_angleVelocity = 0f;
                f.m_lightIntensity = new Vector4(5f, 5f, blink ? 5f : 0f, blink ? 5f : 0f);
                Commit(ai, id, ref d, ref f, old); HeldHits++; return true;
            }
            if (role == 4)
            {   // 被拖：每步放在拖车后方一个车长，朝向跟着拖车
                var car = (Car)VObj[id]; var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer;
                if (Alive(car.TowBy, car.TowInfo))
                {
                    var tf = vs[car.TowBy].GetLastFrameData(); Vector3 tfw = tf.m_rotation * Vector3.forward;
                    float tl = vs[car.TowBy].Info.m_generatedInfo.m_size.z;
                    Vector3 want = tf.m_position - tfw * (tl * 0.5f + car.Len * 0.5f + 0.6f);
                    float k = now - car.TowAt < 96 ? 0.35f : 1f;
                    f.m_position = Vector3.Lerp(f.m_position, want, k); f.m_rotation = Quaternion.Slerp(f.m_rotation, tf.m_rotation, k < 1f ? 0.3f : 1f); f.m_velocity = tf.m_velocity;
                }
                else f.m_velocity = Vector3.zero;
                f.m_lightIntensity = new Vector4(0f, 0f, blink ? 5f : 0f, blink ? 5f : 0f);
                Commit(ai, id, ref d, ref f, old); HeldHits++; return true;
            }
            var r = VObj[id] as Resc; if (r == null) { ClearV(id); return false; }
            if (role == 2)
            {   // 救援车在途：只看距离，到了就接管靠边；没到交还原版这一步
                float rad = (r.Kind == 1 || r.Kind == 5) ? Settings.I.AmbStopDist : Settings.I.ArriveRadius;   // 0.1.1 灵车同救护车
                Vector3 to = r.Goal - f.m_position; bool near = new Vector2(to.x, to.z).sqrMagnitude < rad * rad && Mathf.Abs(to.y) < 8f;
                float gd = new Vector2(to.x, to.z).magnitude; if (gd < r.MinDist) r.MinDist = gd; r.LastPos = f.m_position; r.LastSeen = now;   // 0.1.4 诊断
                bool vanillaArrived = (d.m_flags & (Vehicle.Flags.WaitingPath | Vehicle.Flags.Spawned)) == Vehicle.Flags.Spawned && (d.m_flags & Vehicle.Flags.Stopped) != 0 && now - r.Sent > 64;
                // 0.1.9（用户 2026-12-26「医护人员也别走了，肯定都是出车……哪有医护人员走过去的？」）：0.1.6/0.1.7 日志里救护车/灵车「到了」却停在 300–500 米外，
                // 恰好是医院/墓地到现场的距离——车半路被原版改成回站（GoingBack），开回站门口才触发路线终点，医护再从那里走过去。
                // 现在：在途中一发现回站，或路线终点离现场超过 FarPark，就从当前位置重新寻路到现场（RePath）；不再在远处停车让人走过去。
                bool goingBack = (d.m_flags & Vehicle.Flags.GoingBack) != 0;
                if (!near && (goingBack || ((r.PathEnd || vanillaArrived) && gd > Settings.I.FarPark)))
                {
                    Acc ra; if (!Accs.TryGetValue(VAcc[id], out ra)) { ClearV(id); return false; }
                    RePath(ra, r, id, ref d, f.m_position, goingBack ? "going_back" : "path_end_far", gd, now);
                    return false;   // 和原版 InvalidPath 一样在逐帧里重新寻路，这一步交还原版
                }
                if (!near && !vanillaArrived && !r.PathEnd) return false;
                if (!near && gd > Settings.I.FarPark) return false;   // 原版临时停住（排队、红灯）不算到场，接着开
                Acc a; if (!Accs.TryGetValue(VAcc[id], out a)) { ClearV(id); return false; }
                Vector3 fw = f.m_rotation * Vector3.forward; Vector3 nearP; float shift;
                if (r.Kind == 1 || r.Kind == 5) { nearP = a.Curb; shift = 3f; }
                else if (r.Kind == 0) { nearP = a.Pos; shift = -14f; }
                else { var car = r.CarIdx >= 0 && r.CarIdx < a.Cars.Count ? a.Cars[r.CarIdx] : null; nearP = car != null && Alive(car.V, car.InfoIdx) ? Singleton<VehicleManager>.instance.m_vehicles.m_buffer[car.V].GetLastFramePosition() : a.Pos; shift = (car != null ? car.Len * 0.5f : 2f) + d.Info.m_generatedInfo.m_size.z * 0.5f + 2f; }
                // 走到这里时车离现场不超过 FarPark（更远的已在上面重新寻路），直接靠边停到伤员/现场旁边
                if (!CurbSpot(nearP, fw, shift, out r.Park, out r.ParkRot)) { r.Park = f.m_position; r.ParkRot = f.m_rotation; }
                VRole[id] = 3; role = 3; r.St = 1; r.T = now;
                CTrace.E("arrive", $"\"acc\":{a.Id},\"kind\":{r.Kind},\"veh\":{id},\"park\":{CTrace.P(r.Park)},\"by\":{(near ? "\"radius\"" : r.PathEnd ? "\"path_end\"" : "\"vanilla_stop\"")},\"dist\":{CTrace.N(gd)},\"min_dist\":{CTrace.N(r.MinDist)},\"minutes\":{CTrace.N((now - r.Sent) / (float)H(1f) * 60f)}");
            }
            if (role == 3)
            {   // 靠边：减速，车头慢慢转向路边；停好后原地开警灯
                if (r.St == 1)
                {
                    Vector3 to = r.Park - f.m_position; float dy = to.y; to.y = 0; float dist = to.magnitude;
                    if (dist < 0.4f || now - r.T > 1200) { f.m_position = new Vector3(r.Park.x, f.m_position.y, r.Park.z); f.m_velocity = Vector3.zero; r.St = 2; r.T = now; }
                    else
                    {
                        float sp = new Vector2(f.m_velocity.x, f.m_velocity.z).magnitude;
                        float want = Mathf.Min(Mathf.Max(sp * 0.8f, 1.2f), Mathf.Max(0.3f, dist * 0.4f), dist);
                        Vector3 fw = f.m_rotation * Vector3.forward; fw.y = 0; if (fw.sqrMagnitude < 0.01f) fw = to; fw.Normalize();
                        Vector3 dir = to / dist; Vector3 nf = Vector3.RotateTowards(fw, dir, 30f * Mathf.Deg2Rad, 0f);
                        Vector3 step = (Vector3.Dot(nf, dir) > 0.3f ? nf : dir) * want;
                        f.m_position += step; f.m_position.y += dy * Mathf.Clamp01(want / dist); f.m_velocity = step;
                        f.m_rotation = dist < 6f ? Quaternion.RotateTowards(f.m_rotation, r.ParkRot, 10f) : Quaternion.LookRotation(nf);
                    }
                }
                else { f.m_velocity = Vector3.zero; f.m_rotation = Quaternion.RotateTowards(f.m_rotation, r.ParkRot, 5f); }
                f.m_swayVelocity = Vector3.zero; f.m_steerAngle = 0f;
                if (r.Kind == 2) d.m_flags |= Vehicle.Flags.Emergency1; else d.m_flags |= Vehicle.Flags.Emergency2;
                f.m_blinkState = r.Kind == 2 ? 0f : 10f;
                Commit(ai, id, ref d, ref f, old); HeldHits++; return true;
            }
            return false;
        }

        // 行人。返回 true = 我们推进了这一帧（前缀 return false）
        internal static bool StepPed(ushort id, ref CitizenInstance data, ref CitizenInstance.Frame f)
        {
            byte role = IRole[id];
            if (data.m_citizen != ICit[id] || (data.m_flags & CitizenInstance.Flags.Created) == 0) { IRole[id] = 0; return false; }
            if ((data.m_flags & (CitizenInstance.Flags.Underground | CitizenInstance.Flags.Transition)) != 0 || f.m_underground) return false;
            uint now = Singleton<SimulationManager>.instance.m_currentFrameIndex;
            uint dt = ILast[id] == 0 ? 1 : System.Math.Min(now - ILast[id], 16u); ILast[id] = now;
            float walk = (data.Info != null ? Mathf.Max(0.2f, data.Info.m_walkSpeed) : 1f) * MetersPerFrame * Settings.I.WalkSpeed * dt;
            var insts = Singleton<CitizenManager>.instance.m_instances.m_buffer;
            ushort mate = IMate[id]; bool mateOk = mate != 0 && IRole[mate] != 0 && IAcc[mate] == IAcc[id] && (insts[mate].m_flags & CitizenInstance.Flags.Created) != 0;
            f.m_insideBuilding = false;
            switch (role)
            {
                case 1: case 8:   // 躺着不动（死者暗红色）
                    f.m_velocity = Vector3.zero; f.m_rotation = ILie[id]; return true;
                case 2:
                    {   // 被拉向路边（全程躺着）；没帮手时速度再减半
                        float sp = walk * Settings.I.DragSpeed * (mateOk && IRole[mate] == 4 ? 1f : 0.5f);
                        Vector3 mv; bool arrived = MoveTo(ref f, IDest[id], sp, dt, out mv);
                        if (mv.sqrMagnitude > 1e-6f) ILie[id] = Quaternion.LookRotation(new Vector3(-mv.x, 0, -mv.z)) * Quaternion.Euler(-90f, 0f, 0f);
                        f.m_rotation = ILie[id];
                        if (arrived) IRole[id] = IDead[id] ? (byte)8 : (byte)1;
                        return true;
                    }
                case 3:
                    {   // 帮手走到伤员身边
                        if (!mateOk) { f.m_velocity = Vector3.zero; return true; }
                        Vector3 vp = insts[mate].GetLastFramePosition(); Vector3 mv;
                        MoveTo(ref f, vp, walk, dt, out mv); face(ref f, mv);
                        Vector3 d = vp - f.m_position; d.y = 0;
                        if (d.sqrMagnitude < 1.3f * 1.3f && (IRole[mate] == 1 || IRole[mate] == 8)) { IRole[mate] = 2; IRole[id] = 4; }
                        return true;
                    }
                case 4:
                    {   // 拉人：贴在伤员身边，面朝路边
                        if (!mateOk) { IRole[id] = 5; return true; }
                        Vector3 vp = insts[mate].GetLastFramePosition(); Vector3 toDest = IDest[mate] - vp; toDest.y = 0;
                        Vector3 side = toDest.sqrMagnitude > 0.01f ? Vector3.Cross(Vector3.up, toDest.normalized) : Vector3.right;
                        Vector3 want = vp + side * 0.8f + (toDest.sqrMagnitude > 0.01f ? toDest.normalized * 0.6f : Vector3.zero);
                        Vector3 mv = want - f.m_position; f.m_position = want; f.m_velocity = dt > 0 ? mv / dt : Vector3.zero;
                        if (toDest.sqrMagnitude > 0.01f) f.m_rotation = Quaternion.LookRotation(toDest);
                        if (IRole[mate] == 1 || IRole[mate] == 8) IRole[id] = 5;
                        return true;
                    }
                case 5: case 7:   // 守在伤员身边
                    f.m_velocity = Vector3.zero;
                    if (mateOk) { Vector3 d = insts[mate].GetLastFramePosition() - f.m_position; d.y = 0; if (d.sqrMagnitude > 0.01f) f.m_rotation = Quaternion.RotateTowards(f.m_rotation, Quaternion.LookRotation(d), 20f); }
                    return true;
                case 6:
                    {   // 医护走到伤员身边（两人分在两侧）
                        if (!mateOk) { f.m_velocity = Vector3.zero; return true; }
                        Vector3 vp = insts[mate].GetLastFramePosition(); Vector3 toMe = f.m_position - vp; toMe.y = 0;
                        Vector3 side = Vector3.Cross(Vector3.up, (ILie[mate] * Vector3.up)); side.y = 0; if (side.sqrMagnitude < 0.01f) side = toMe.sqrMagnitude > 0.01f ? toMe : Vector3.right; side.Normalize();
                        Vector3 dest = vp + side * 0.9f * ISide[id]; Vector3 mv;
                        bool arrived = MoveTo(ref f, dest, walk, dt, out mv); face(ref f, mv);
                        if (arrived && (IRole[mate] == 1 || IRole[mate] == 8)) IRole[id] = 7;
                        return true;
                    }
            }
            return false;
        }

        static void face(ref CitizenInstance.Frame f, Vector3 mv) { if (mv.sqrMagnitude > 1e-6f) f.m_rotation = Quaternion.LookRotation(new Vector3(mv.x, 0, mv.z)); }

        // 直线走向目标；高度按水平进度插值（不采样地形，桥上也不会掉下去）
        static bool MoveTo(ref CitizenInstance.Frame f, Vector3 dest, float step, uint dt, out Vector3 mv)
        {
            Vector3 to = dest - f.m_position; float dy = to.y; to.y = 0; float dist = to.magnitude; mv = Vector3.zero;
            if (dist < 0.35f) { f.m_velocity = Vector3.zero; return true; }
            float len = Mathf.Min(step, dist); mv = to / dist * len; mv.y = dy * (len / dist);
            f.m_position += mv; f.m_velocity = dt > 0 ? mv / dt : Vector3.zero;
            return dist - len < 0.35f;
        }
    }
}
