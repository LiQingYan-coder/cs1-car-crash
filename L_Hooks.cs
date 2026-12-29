// 游戏挂钩：读档/退出、模拟线程逐帧、主线程快捷键、存档前删自己的推特消息。
// 进行中的事故不存档：读档后从零开始（存档时正躺在路边的人，原版会按没路径的行人处理，未实机核实）。
using System;
using ColossalFramework;
using ICities;
using UnityEngine;

namespace CarCrash
{
    public class Loading : LoadingExtensionBase
    {
        public override void OnLevelLoaded(LoadMode mode)
        {
            if (mode != LoadMode.LoadGame && mode != LoadMode.NewGame && mode != LoadMode.NewGameFromScenario) return;
            C.Reset(); C.FindDaySlow(); C.FindEffects();
            C.Loaded = true;
            CTrace.Open(); CTrace.E("session_start", $"\"version\":\"0.1.10\",\"accept_external\":{(Settings.I.AcceptExternal ? "true" : "false")},\"per_hour\":{CTrace.N(Settings.I.PerHour)},\"patch_ok\":{Patches.Ok},\"patch_fail\":{Patches.Fail}");
            CPanel.Create();
            Debug.Log("[CarCrash] 已就绪。Ctrl+Shift+K 开关面板");
        }
        public override void OnLevelUnloading() { CTrace.E("session_end"); CTrace.Close(); C.Loaded = false; CPanel.Destroy(); C.Reset(); C.DeleteMsgs(); }
    }

    public class Threading : ThreadingExtensionBase
    {
        public override void OnAfterSimulationFrame() { C.Tick(); }
        public override void OnUpdate(float realTimeDelta, float simulationTimeDelta)
        {
            if (!C.Loaded) return;
            C.AddPlayTime(realTimeDelta);
            bool mod = (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift));
            if (mod && Input.GetKeyDown(KeyCode.K)) CPanel.Toggle();
        }
    }

    public class Data : SerializableDataExtensionBase
    {
        public override void OnSaveData()
        {
            try { C.DeleteMsgs(); } catch (Exception e) { Debug.LogWarning("[CarCrash] 存档前删推特消息失败: " + e.Message); }
        }
    }
}
