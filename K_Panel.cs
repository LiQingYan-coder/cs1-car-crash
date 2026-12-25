// 游戏内面板（照 ZombieOutbreak ZPanel）：能折叠、整块可拖动、右下角改大小，位置/大小/折叠状态持久化；有图例、事故列表、事件播报（点一条跳过去，跳前核对对象仍在）。
// 头顶标签、音效也在这里（主线程）。只读模拟线程的快照和事件队列，不等模拟线程。
using System;
using System.Collections.Generic;
using ColossalFramework;
using ColossalFramework.UI;
using UnityEngine;

namespace CarCrash
{
    public class CPanel : UIPanel
    {
        static CPanel inst;
        UILabel label, legend, listTitle, feedTitle, mini; UIDragHandle dragHandle; UIButton collapseBtn, sizer; Sizer resize; float next;
        readonly List<UIComponent> fixedParts = new List<UIComponent>();
        readonly List<UIButton> rows = new List<UIButton>(), feed = new List<UIButton>(), tools = new List<UIButton>();
        readonly List<int> rowAcc = new List<int>(); readonly List<C.Ev> feedEv = new List<C.Ev>();
        int rowCount, feedCount;
        const float CollapsedHeight = 40f;

        public static void Create() { if (inst == null) inst = (CPanel)UIView.GetAView().AddUIComponent(typeof(CPanel)); }
        public static void Destroy()
        {
            if (inst == null) return;
            foreach (var t in inst.tags) if (t != null) UnityEngine.Object.Destroy(t.gameObject);
            if (inst.src != null) UnityEngine.Object.Destroy(inst.src.gameObject);
            UnityEngine.Object.Destroy(inst.gameObject); inst = null;
        }
        public static void Toggle() { if (inst != null) inst.isVisible = !inst.isVisible; }
        public static void ResetPos() { if (inst != null) { inst.relativePosition = new Vector3(80, 140); inst.size = new Vector2(380, 560); inst.Layout(); inst.ApplyCollapse(); } }

        public override void Start()
        {
            base.Start();
            backgroundSprite = "MenuPanel2"; isVisible = true;
            size = new Vector2(Mathf.Max(340, Settings.I.PanelW), Mathf.Max(320, Settings.I.PanelH));
            relativePosition = new Vector3(Settings.I.PanelX, Settings.I.PanelY);
            dragHandle = AddUIComponent<UIDragHandle>(); dragHandle.relativePosition = Vector3.zero; dragHandle.target = this;
            dragHandle.eventMouseUp += (c, p) => { ClampOnScreen(); Settings.I.PanelX = relativePosition.x; Settings.I.PanelY = relativePosition.y; Settings.Save(); };
            var title = AddUIComponent<UILabel>(); title.isInteractive = false; title.text = "车祸 0.1.2"; title.textScale = 1.1f; title.relativePosition = new Vector3(12, 10);
            fixedParts.Add(dragHandle); fixedParts.Add(title);
            collapseBtn = AddUIComponent<UIButton>(); collapseBtn.width = 28; collapseBtn.height = 26; collapseBtn.tooltip = "折叠 / 展开面板";
            collapseBtn.normalBgSprite = "ButtonMenu"; collapseBtn.hoveredBgSprite = "ButtonMenuHovered"; collapseBtn.pressedBgSprite = "ButtonMenuPressed";
            collapseBtn.eventClick += (c, p) => { Settings.I.PanelCollapsed = !Settings.I.PanelCollapsed; Settings.Save(); ApplyCollapse(); };
            fixedParts.Add(collapseBtn);
            mini = AddUIComponent<UILabel>(); mini.isInteractive = false; mini.textScale = 0.75f; mini.relativePosition = new Vector3(120, 14); fixedParts.Add(mini);
            label = AddUIComponent<UILabel>(); label.isInteractive = false; label.textScale = 0.75f; label.autoSize = false; label.wordWrap = true; label.height = 100; label.relativePosition = new Vector3(12, 40);
            string[] names = { "镜头处：轻微", "中等", "严重", "清除全部" };
            for (int i = 0; i < names.Length; i++)
            {
                int k = i; var b = AddUIComponent<UIButton>(); b.text = names[i]; b.textScale = 0.72f; b.height = 28;
                b.normalBgSprite = "ButtonMenu"; b.hoveredBgSprite = "ButtonMenuHovered"; b.pressedBgSprite = "ButtonMenuPressed";
                b.tooltip = k < 3 ? "在镜头看着的地方找两辆挨着的车，手动制造一起车祸（测试用）" : "立即收尾所有进行中的事故（按兜底处理）";
                b.eventClick += (c, p) => ToolClick(k); tools.Add(b);
            }
            legend = AddUIComponent<UILabel>(); legend.isInteractive = false; legend.textScale = 0.68f; legend.autoSize = false; legend.wordWrap = true; legend.height = 84;
            legend.text = "图例（按住面板空白处可拖动）：地上大圈 = 事故点，黄 = 轻微、橙 = 中等、红 = 严重\n白色小圈 = 伤员，深红小圈 + 暗红色小人 = 死者　蓝圈 = 赶来/在场的救援车\n伤员躺着被人拉到路边（借原版平躺朝向，不是 bug）；救护车、警车、养护拖车都停路边\nCtrl+Shift+K 显示/隐藏面板";
            listTitle = AddUIComponent<UILabel>(); listTitle.isInteractive = false; listTitle.textScale = 0.8f; listTitle.text = "进行中的事故（点一行跳过去）";
            for (int i = 0; i < 6; i++) rows.Add(MakeRow(i, true));
            feedTitle = AddUIComponent<UILabel>(); feedTitle.isInteractive = false; feedTitle.textScale = 0.8f; feedTitle.text = "事件播报（点一条跳过去）";
            for (int i = 0; i < 14; i++) feed.Add(MakeRow(i, false));
            sizer = Sizer.Handle(this); resize = new Sizer(this, sizer, new Vector2(340, 320)); fixedParts.Add(sizer);
            Layout(); ApplyCollapse();
        }

        UIButton MakeRow(int i, bool isAcc)
        {
            var b = AddUIComponent<UIButton>(); b.height = 24; b.textScale = 0.7f; b.textHorizontalAlignment = UIHorizontalAlignment.Left; b.textPadding = new RectOffset(6, 4, 5, 0);
            b.normalBgSprite = "ButtonMenu"; b.hoveredBgSprite = "ButtonMenuHovered"; b.isVisible = false;
            int idx = i; b.eventClick += (c, p) => { if (isAcc) JumpAcc(idx); else JumpEv(idx); };
            if (isAcc) rowAcc.Add(0); else feedEv.Add(default(C.Ev));
            return b;
        }

        void Layout()
        {
            dragHandle.width = width; dragHandle.height = height;
            collapseBtn.relativePosition = new Vector3(width - 36, 6);
            label.width = width - 24;
            float bw = (width - 24 - 9) / 4f;
            for (int i = 0; i < tools.Count; i++) { tools[i].width = bw; tools[i].relativePosition = new Vector3(12 + i * (bw + 3), 146); }
            legend.width = width - 24; legend.relativePosition = new Vector3(12, 180);
            float y = 268; listTitle.relativePosition = new Vector3(12, y); y += 20;
            int maxRows = Mathf.Clamp((int)((height - y - 60) / 25 / 2), 1, rows.Count); rowCount = maxRows;
            for (int i = 0; i < rows.Count; i++) { rows[i].width = width - 24; rows[i].relativePosition = new Vector3(12, y + i * 25); }
            y += maxRows * 25 + 6; feedTitle.relativePosition = new Vector3(12, y); y += 20;
            feedCount = Mathf.Clamp((int)((height - y - 22) / 25), 0, feed.Count);
            for (int i = 0; i < feed.Count; i++) { feed[i].width = width - 24; feed[i].relativePosition = new Vector3(12, y + i * 25); }
            sizer.relativePosition = new Vector3(width - 20, height - 20);
            next = 0;
        }

        void ClampOnScreen()
        {
            var v = GetUIView(); if (v == null) return; var res = v.GetScreenResolution();
            relativePosition = new Vector3(Mathf.Clamp(relativePosition.x, 0, Mathf.Max(0, res.x - 60)), Mathf.Clamp(relativePosition.y, 0, Mathf.Max(0, res.y - 40)));
        }

        void ApplyCollapse()
        {
            bool col = Settings.I.PanelCollapsed;
            foreach (var c in components) if (!fixedParts.Contains(c)) c.isVisible = !col;
            height = col ? CollapsedHeight : Mathf.Max(320, Settings.I.PanelH);
            mini.isVisible = col; sizer.isVisible = !col;
            collapseBtn.text = col ? "＋" : "－";
            Layout(); ClampOnScreen();
            if (!col) { foreach (var b in rows) b.isVisible = false; foreach (var b in feed) b.isVisible = false; }
        }

        void ToolClick(int k)
        {
            var cc = ToolsModifierControl.cameraController; Vector3 pos = cc != null ? cc.m_targetPosition : Vector3.zero;
            if (k < 3) Singleton<SimulationManager>.instance.AddAction(() => C.ManualCrash(pos, (byte)k));
            else Singleton<SimulationManager>.instance.AddAction(() => C.ClearAll("面板按钮"));
        }

        // ---- 跳转：按稳定 ID 跟随（市民 ID；车辆编号 + 车型编号核对），跳之前当场核对对象仍在 ----
        static bool FollowCitizen(uint c)
        {
            var cm = Singleton<CitizenManager>.instance; if (c == 0) return false; ushort i = cm.m_citizens.m_buffer[c].m_instance;
            if (i == 0 || (cm.m_instances.m_buffer[i].m_flags & CitizenInstance.Flags.Created) == 0 || cm.m_instances.m_buffer[i].m_citizen != c) return false;
            var id = InstanceID.Empty; id.Citizen = c; ToolsModifierControl.cameraController.SetTarget(id, cm.m_instances.m_buffer[i].GetLastFramePosition(), true);
            Debug.Log($"[CarCrash] 跳转：市民 {c}「{C.CName(c)}」（实体 {i}）"); return true;
        }
        static bool FollowVehicle(ushort v, ushort info)
        {
            var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer;
            if (v == 0 || (vs[v].m_flags & Vehicle.Flags.Created) == 0 || vs[v].m_infoIndex != info) return false;
            var id = InstanceID.Empty; id.Vehicle = v; ToolsModifierControl.cameraController.SetTarget(id, vs[v].GetLastFramePosition(), true);
            Debug.Log($"[CarCrash] 跳转：车辆 {v}"); return true;
        }
        static void GoPos(Vector3 p)
        {
            var cam = ToolsModifierControl.cameraController; if (cam == null) return;
            cam.ClearTarget(); cam.m_targetPosition = p; cam.m_targetSize = Mathf.Min(cam.m_targetSize, 250f);
            Debug.Log($"[CarCrash] 跳转：坐标 {p}");
        }
        void JumpAcc(int idx)
        {
            if (ToolsModifierControl.cameraController == null || idx >= rowAcc.Count) return;
            foreach (var a in C.Snap)
            {
                if (a.Id != rowAcc[idx]) continue;
                if (a.Victim != 0 && FollowCitizen(a.Victim)) return;
                for (int i = 0; i < a.CarV.Length; i++) if (FollowVehicle(a.CarV[i], a.CarInfo[i])) return;
                GoPos(a.Pos); return;
            }
        }
        void JumpEv(int idx)
        {
            if (ToolsModifierControl.cameraController == null || idx >= feedEv.Count) return;
            var e = feedEv[idx];
            if (e.Cit != 0 && FollowCitizen(e.Cit)) return;
            if (e.Veh != 0 && FollowVehicle(e.Veh, e.VehInfo)) return;
            if (e.Pos != Vector3.zero) GoPos(e.Pos);
        }

        int err;
        public override void Update()
        {
            base.Update();
            bool done;
            if (resize != null && resize.Update(out done)) Layout();
            if (resize != null) { resize.Update(out done); if (done) { Settings.I.PanelW = width; Settings.I.PanelH = height; Settings.Save(); } }
            try { PlaySounds(); } catch (Exception e) { if (err++ < 3) Debug.LogWarning("[CarCrash] 音效异常: " + e.Message); }
            try { UpdateTags(); } catch (Exception e) { if (err++ < 3) Debug.LogWarning("[CarCrash] 标签异常: " + e.Message); }
            if (C.JumpReq) { C.JumpReq = false; if (!FollowVehicle(C.JumpVeh, Singleton<VehicleManager>.instance.m_vehicles.m_buffer[C.JumpVeh].m_infoIndex)) GoPos(C.JumpPos); }
            if (Time.realtimeSinceStartup < next) return;
            next = Time.realtimeSinceStartup + 0.5f;
            var snap = C.Snap; int n0 = 0, n1 = 0, n2 = 0; foreach (var a in snap) { if (a.Level == 0) n0++; else if (a.Level == 1) n1++; else n2++; }
            float slick = 0, fog = 0; try { C.Weather(out slick, out fog); } catch { }
            bool night = Singleton<SimulationManager>.instance.m_isNightTime;
            label.text = $"进行中 {snap.Length} 起（轻微 {n0}，中等 {n1}，严重 {n2}）　全城上限 {(int)Settings.I.MaxActive}\n近 1 游戏小时：检测到撞上 {C.Contacts.Count} 次，变成事故 {C.Crashes.Count} 起\n累计：事故 {C.TotalAcc}，受伤 {C.Injured}，死亡 {C.Killed}，送医 {C.AmbLoaded}，拖走 {C.Towed}，淡出 {C.Faded}，派车失败 {C.DispatchFail}\n路滑 {slick * 100f:0}%　雾 {fog * 100f:0}%　{(night ? "夜间" : "白天")}　基础几率 {Settings.I.BasePermille:0}‰{(Settings.I.Enabled ? "" : "　【总开关已关】")}";
            mini.text = $"进行中 {snap.Length} 起　近 1 小时撞上 {C.Contacts.Count} 次";
            if (Settings.I.PanelCollapsed) return;
            for (int i = 0; i < rows.Count; i++)
            {
                bool show = i < snap.Length && i < rowCount; rows[i].isVisible = show; if (!show) continue;
                var a = snap[i]; rowAcc[i] = a.Id;
                rows[i].text = $"{a.When} {C.LevelName(a.Level)}「{a.Where}」{(a.Victim != 0 ? (a.Dead ? "死者 " : "伤员 ") + C.CName(a.Victim) + "：" : "")}{a.Phase}";
                rows[i].textColor = C.LevelColor(a.Level); rows[i].tooltip = rows[i].text;
            }
            C.Ev[] evs; lock (C.UiLock) evs = C.Events.ToArray();
            for (int i = 0; i < feed.Count; i++)
            {
                int e = evs.Length - 1 - i; bool show = Settings.I.Feed && e >= 0 && i < feedCount; feed[i].isVisible = show; if (!show) continue;
                feed[i].text = $"{evs[e].When}  {evs[e].Text}"; feed[i].textColor = evs[e].Col; feed[i].hoveredTextColor = Color.white; feed[i].tooltip = feed[i].text; feedEv[i] = evs[e];
            }
        }

        // ---- 音效：合成「砰」+ 短促金属声（不用快速颤音）；每类单独限频 ----
        AudioSource src; AudioClip[] clips; readonly float[] nextByKind = new float[2];
        static AudioClip Make(string name, float secs, Func<float, float> wave)
        {
            int rate = 22050, n = (int)(rate * secs); var d = new float[n];
            for (int i = 0; i < n; i++) d[i] = Mathf.Clamp(wave(i / (float)rate), -1f, 1f);
            var c = AudioClip.Create(name, n, 1, rate, false); c.SetData(d, 0); return c;
        }
        void PlaySounds()
        {
            C.Snd[] q; lock (C.UiLock) { q = C.Sounds.ToArray(); C.Sounds.Clear(); }
            if (q.Length == 0 || !Settings.I.Sound) return;
            if (src == null)
            {
                var go = new GameObject("CarCrashAudio"); src = go.AddComponent<AudioSource>(); src.spatialBlend = 0f; src.playOnAwake = false;
                var rng = new System.Random(11); Func<float> noise = () => (float)(rng.NextDouble() * 2 - 1);
                clips = new[] {
                    Make("crash", 0.5f, t => (0.8f * Mathf.Sin(2 * Mathf.PI * 70f * t) * Mathf.Exp(-t * 10f)) + 0.7f * noise() * Mathf.Exp(-t * 22f)),
                    Make("metal", 0.6f, t => { float e = Mathf.Exp(-t * 9f); return e * (0.3f * Mathf.Sin(2 * Mathf.PI * 850f * t) + 0.22f * Mathf.Sin(2 * Mathf.PI * 1370f * t) + 0.15f * Mathf.Sin(2 * Mathf.PI * 2210f * t)) + 0.2f * noise() * Mathf.Exp(-t * 40f); }) };
            }
            var cam = Camera.main; var cc = ToolsModifierControl.cameraController; if (cam == null) return;
            Vector3 focus = cc != null ? cc.m_currentPosition : cam.transform.position;
            foreach (var e in q)
            {
                if (e.Kind < 0 || e.Kind > 1 || Time.realtimeSinceStartup < nextByKind[e.Kind]) continue;
                Vector3 dv = e.Pos - focus; dv.y = 0; float d = dv.magnitude; if (d > Settings.I.SoundDistance) continue;
                float k = 1f - d / Settings.I.SoundDistance; float vol = Settings.I.Volume * k * k; if (vol < 0.02f) continue;
                Vector3 sp = cam.WorldToScreenPoint(e.Pos); src.panStereo = sp.z > 0 ? Mathf.Clamp((sp.x / Screen.width - 0.5f) * 1.6f, -0.8f, 0.8f) : 0f;
                src.PlayOneShot(clips[e.Kind], vol);
                nextByKind[e.Kind] = Time.realtimeSinceStartup + Settings.I.SoundGap;
            }
        }

        // ---- 头顶标签：按市民 ID 取名；标签池复用、同字近距去重、数量和距离上限 ----
        readonly List<UILabel> tags = new List<UILabel>(); int used; readonly List<KeyValuePair<string, Vector3>> shown = new List<KeyValuePair<string, Vector3>>();
        void Tag(Vector3 world, string text, Color col, Camera cam, UIView view, float ratio, Vector3 camPos)
        {
            if (used >= (int)Settings.I.LabelMax) return;
            if ((world - camPos).sqrMagnitude > Settings.I.LabelDistance * Settings.I.LabelDistance) return;
            Vector3 sp = cam.WorldToScreenPoint(world);
            if (sp.z <= 0 || sp.x < 0 || sp.x > Screen.width || sp.y < 0 || sp.y > Screen.height) return;
            foreach (var prev in shown) if (prev.Key == text && (prev.Value - sp).sqrMagnitude < 3600f) return;
            shown.Add(new KeyValuePair<string, Vector3>(text, sp));
            UILabel l;
            if (used < tags.Count) l = tags[used];
            else { l = view.AddUIComponent(typeof(UILabel)) as UILabel; l.textScale = 0.8f; l.backgroundSprite = "GenericPanel"; l.padding = new RectOffset(5, 5, 3, 2); l.autoSize = true; l.isInteractive = false; tags.Add(l); }
            used++;
            l.text = text; l.textColor = col; l.color = new Color32(20, 20, 20, 200); l.isVisible = true;
            l.absolutePosition = new Vector3(sp.x * ratio - l.width / 2f, (Screen.height - sp.y) * ratio - l.height);
        }
        void UpdateTags()
        {
            used = 0; shown.Clear();
            var cam = Camera.main; var view = UIView.GetAView();
            if (Settings.I.Labels && cam != null && view != null && C.Loaded)
            {
                float ratio = view.fixedHeight / (float)Screen.height; Vector3 camPos = cam.transform.position;
                var insts = Singleton<CitizenManager>.instance.m_instances.m_buffer; var vs = Singleton<VehicleManager>.instance.m_vehicles.m_buffer;
                foreach (var a in C.Snap)
                {
                    var col = C.LevelColor(a.Level);
                    for (int i = 0; i < a.CarV.Length; i++) { ushort v = a.CarV[i]; if ((vs[v].m_flags & Vehicle.Flags.Created) == 0 || vs[v].m_infoIndex != a.CarInfo[i]) continue; Tag(vs[v].GetSmoothPosition(v) + Vector3.up * 5f, C.LevelName(a.Level) + "车祸", col, cam, view, ratio, camPos); }
                    if (a.VInst != 0 && (insts[a.VInst].m_flags & CitizenInstance.Flags.Created) != 0 && insts[a.VInst].m_citizen == a.Victim)
                        Tag(insts[a.VInst].GetSmoothPosition(a.VInst) + Vector3.up * 2.5f, (a.Dead ? "死者：" : "伤员：") + C.CName(a.Victim), a.Dead ? C.LvRed : Color.white, cam, view, ratio, camPos);
                    if (a.HInst != 0 && (insts[a.HInst].m_flags & CitizenInstance.Flags.Created) != 0 && insts[a.HInst].m_citizen == a.Helper)
                        Tag(insts[a.HInst].GetSmoothPosition(a.HInst) + Vector3.up * 3.5f, "帮忙：" + C.CName(a.Helper), C.EvBlue, cam, view, ratio, camPos);
                    if (a.Med1 != 0 && (insts[a.Med1].m_flags & CitizenInstance.Flags.Created) != 0 && insts[a.Med1].m_citizen == a.MedCit1)
                        Tag(insts[a.Med1].GetSmoothPosition(a.Med1) + Vector3.up * 3.5f, "医护", C.EvGreen, cam, view, ratio, camPos);
                    for (int i = 0; i < a.RescV.Length; i++) { ushort v = a.RescV[i]; if ((vs[v].m_flags & Vehicle.Flags.Created) == 0 || vs[v].m_infoIndex != a.RescInfo[i]) continue; Tag(vs[v].GetSmoothPosition(v) + Vector3.up * 6f, C.KindName(a.RescKind[i]), C.EvBlue, cam, view, ratio, camPos); }
                }
            }
            for (int i = used; i < tags.Count; i++) if (tags[i].isVisible) tags[i].isVisible = false;
        }
    }
}
