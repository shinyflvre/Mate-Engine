using System;
using System.Runtime.InteropServices;
using UnityEngine;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using RECT = AvatarWindowHandler.RECT;
#endif

[DisallowMultipleComponent]
[DefaultExecutionOrder(-50)]
public sealed class AvatarWindowMoveController : MonoBehaviour
{
    [Header("Window peek and push")]
    public bool enableWindowMove = true;
    [Min(0.05f)] public float releaseDelay = 0.18f;
    [Min(0f)] public float cooldownSeconds = 12f;
    [Tooltip("Maximum horizontal movement of the other application in desktop pixels.")]
    [Min(1)] public int maxPushPixels = 280;

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    enum Phase { Waiting, Drag, Released, Peek, Push }
    Phase phase;
    Animator animator;
    AvatarAnimatorController avatar;
    AvatarWindowHandler windows;
    Transform leftHand, rightHand, torso;
    RuntimeAnimatorController bound;
    int[] blockers;
    bool supported, primary, moved, waveHeartsPlayed;
    float nextAllowed, started, phaseTime, lastRequest;
    IntPtr target;
    uint targetPid;
    RECT initial, self, dropped;
    Rect frame, work;
    int side, requested, confirmed, limit;
    float unit, rootX, rootY, plannedUnit;
    Vector2Int destination, expectedPlayer;

    const float PeekOffset = .178f;
    const float PalmDepth = .016f;
    const float ContactStart = .88f, ContactEnd = 1.53f;
    static readonly int ThreadInfoSize = Marshal.SizeOf<ThreadInfo>();
    static readonly int RectSize = Marshal.SizeOf<RECT>();

    static readonly int Left = Animator.StringToHash("WindowPeekLeft");
    static readonly int Right = Animator.StringToHash("WindowPeekRight");
    static readonly int Push = Animator.StringToHash("WindowPush");
    static readonly int Idle = Animator.StringToHash("Base Layer.Idle");
    static readonly int PeekL = Animator.StringToHash("Base Layer.Window Peek Left");
    static readonly int PeekR = Animator.StringToHash("Base Layer.Window Peek Right");
    static readonly int PushL = Animator.StringToHash("Base Layer.Window Push Left");
    static readonly int PushR = Animator.StringToHash("Base Layer.Window Push Right");
    static readonly string[] Busy = {
        "isDragging", "isDancing", "isSitting", "isWindowSit", "isTaskbarSit",
        "isBigScreen", "isBigScreenAlarm", "isBigScreenSaver", "IsSleeping",
        "isCustomDancing", "isWaitingForDancing", "isEating", "isDrinking",
        "HideLeft", "HideRight", "WalkLeft", "WalkRight", "Headpat", "IntimeRegion", "HairStroke"
    };

    void Start()
    {
        animator = GetComponent<Animator>();
        avatar = GetComponent<AvatarAnimatorController>();
        windows = GetComponent<AvatarWindowHandler>();
        primary = !Array.Exists(Environment.GetCommandLineArgs(), a => string.Equals(a, "--instance", StringComparison.OrdinalIgnoreCase));
    }

    void Bind()
    {
        bound = animator.runtimeAnimatorController;
        var parameters = animator.parameters;
        bool HasBool(int id) => Array.Exists(parameters, p => p.nameHash == id && p.type == AnimatorControllerParameterType.Bool);
        supported = HasBool(Left) && HasBool(Right) && HasBool(Push) && animator.HasState(0, Idle) &&
                    animator.HasState(0, PeekL) && animator.HasState(0, PeekR) &&
                    animator.HasState(0, PushL) && animator.HasState(0, PushR);
        if (!supported) return;
        blockers = Array.FindAll(Array.ConvertAll(Busy, Animator.StringToHash), HasBool);
        leftHand = animator.GetBoneTransform(HumanBodyBones.LeftHand);
        rightHand = animator.GetBoneTransform(HumanBodyBones.RightHand);
        torso = animator.GetBoneTransform(HumanBodyBones.Chest) ?? animator.GetBoneTransform(HumanBodyBones.Spine);
        supported = leftHand && rightHand;
    }

    bool Available()
    {
        if (!animator || !animator.isActiveAndEnabled || !animator.isInitialized || !animator.isHuman ||
            !animator.runtimeAnimatorController || !windows || !windows.isActiveAndEnabled || !windows.CanCoverAvatar ||
            !avatar || avatar.isDragging || avatar.BlockDraggingOverride || avatar.isDancing ||
            MenuActions.IsMovementBlocked() || TutorialMenu.IsActive || Time.timeScale <= 0f || animator.speed <= 0f) return false;
        if (bound != animator.runtimeAnimatorController)
        {
            Bind();
            if (phase != Phase.Waiting) return false;
        }
        if (!supported || !leftHand || !rightHand) return false;
        foreach (int id in blockers) if (animator.GetBool(id)) return false;
        return phase >= Phase.Peek || (!animator.IsInTransition(0) && animator.GetCurrentAnimatorStateInfo(0).fullPathHash == Idle);
    }

    void LateUpdate()
    {
        if (!primary || !enableWindowMove)
        {
            if (phase != Phase.Waiting) End();
            return;
        }
        bool held = Down(1);
        float now = Time.unscaledTime;
        if (phase == Phase.Waiting && (!held || now < nextAllowed)) return;
        var info = new ThreadInfo { size = ThreadInfoSize };
        if (!GetGUIThreadInfo(0, ref info) || (info.flags & MenuFlags) != 0) { End(); return; }
        bool moving = (info.flags & Moving) != 0;
        if (phase == Phase.Waiting && !moving) return;
        if (!Available() || Down(2) || Down(27)) { End(); return; }

        IntPtr foreground = GetForegroundWindow();
        if (phase == Phase.Waiting)
        {
            if (foreground == IntPtr.Zero || info.moveSize != foreground || !windows.IsMoveCandidate(foreground, out initial)) return;
            target = foreground;
            GetWindowThreadProcessId(target, out targetPid);
            frame = VisibleFrame(target, initial);
            moved = false;
            phase = Phase.Drag;
        }
        if (foreground != target || GetWindowThreadProcessId(target, out uint pid) == 0 || pid != targetPid ||
            !GetWindowRect(target, out RECT current) || !SameSize(initial, current) ||
            !IsWindowVisible(target) || IsIconic(target) || IsZoomed(target)) { End(); return; }

        if (phase == Phase.Drag)
        {
            if (moving && info.moveSize != target) { End(); return; }
            if (moving && held) Kirurobo.UniWindowController.PassThroughThisFrame();
            if (!moved && (Math.Abs(current.Left - initial.Left) > 4 || Math.Abs(current.Top - initial.Top) > 4)) moved = true;
            if (!moved && !held && !moving) { End(); return; }
            if (!moved) return;
            if (held || moving)
            {
                windows.WindowCover = OffsetFrame(initial, current);
                return;
            }
            if (!Measure(out RECT client)) { End(); return; }
            Rect visible = VisibleFrame(target, current);
            Vector3 chest = windows.targetCamera.WorldToViewportPoint(torso.position);
            bool covered = visible.Contains(new Vector2(client.Left + chest.x * (client.Right - client.Left),
                                                       client.Bottom - chest.y * (client.Bottom - client.Top)));
            if (!covered || !Plan(current, visible)) { End(); return; }
            windows.WindowCover = visible;
            phase = Phase.Released;
            phaseTime = now;
            return;
        }

        if (held || moving || !CheckPlacement(current, now) || !windows.IsMoveCandidate(target, out _) ||
            !Measure(out _) || !GetWindowRect(windows.PlayerHandle, out RECT player) || !SameSize(self, player) ||
            player.Left != expectedPlayer.x || player.Top != expectedPlayer.y)
        { End(); return; }
        windows.WindowCover = OffsetFrame(dropped, current);
        if (phase == Phase.Released)
        {
            if (now - phaseTime < releaseDelay) return;
            animator.SetBool(side < 0 ? Left : Right, true);
            phase = Phase.Peek;
            phaseTime = started = now;
        }
        if (Mathf.Abs(unit - plannedUnit) > .3f && (!Choose(side) || !Align(player))) { End(); return; }
        if (now - started > 8f || !Animate(now)) End();
    }

    bool Measure(out RECT client)
    {
        Camera cam = windows.targetCamera;
        if (!windows.GetUnityClientRect(out client)) return false;
        Vector3 p = cam.WorldToViewportPoint(transform.position);
        Vector3 q = cam.WorldToViewportPoint(transform.position + cam.transform.up * (animator.humanScale * Mathf.Abs(transform.lossyScale.y)));
        rootX = client.Left + p.x * (client.Right - client.Left);
        rootY = client.Bottom - p.y * (client.Bottom - client.Top);
        unit = (q.y - p.y) * (client.Bottom - client.Top);
        return torso && p.z > 0 && unit >= 12f;
    }

    bool Plan(RECT current, Rect visible)
    {
        if (!GetWindowRect(windows.PlayerHandle, out self) || !TryWorkArea(target, out work)) return false;
        if (visible.width < unit * .85f || visible.height < unit * 1.12f ||
            visible.xMin < work.xMin - 1 || visible.xMax > work.xMax + 1 ||
            visible.yMin < work.yMin - 1 || visible.yMax > work.yMax + 1) return false;

        dropped = current;
        expectedPlayer = new Vector2Int(self.Left, self.Top);
        frame = visible;
        requested = confirmed = 0;
        waveHeartsPlayed = false;
        int closest = rootX < visible.center.x ? -1 : 1;
        if (!Choose(closest) && !Choose(-closest)) return false;
        return Align(self);
    }

    bool Align(RECT player)
    {
        float yMin = Mathf.Max(work.yMin + 1.65f * unit, frame.yMin + 1.56f * unit);
        float yMax = Mathf.Min(work.yMax, frame.yMax + .80f * unit);
        if (yMax < yMin) return false;
        yMin = Mathf.Min(yMax, Mathf.Max(work.yMin + 1.95f * unit, frame.yMin + 1.90f * unit));
        float y = Mathf.Clamp(rootY - player.Top + self.Top, yMin, yMax);
        float edge = side < 0 ? frame.xMin : frame.xMax;
        destination = new Vector2Int(player.Left + Mathf.RoundToInt(edge + side * PeekOffset * unit - rootX),
                                     player.Top + Mathf.RoundToInt(y - rootY));
        plannedUnit = unit;
        return true;
    }

    bool Choose(int direction)
    {
        float leftSpace = frame.xMin - work.xMin, rightSpace = work.xMax - frame.xMax;
        float outside = direction < 0 ? leftSpace : rightSpace;
        float travel = direction < 0 ? rightSpace : leftSpace;
        if (outside < unit * .64f || travel < unit * .31f) return false;
        side = direction;
        limit = Mathf.Min(maxPushPixels, Mathf.FloorToInt(Mathf.Min(travel, unit * .36f)));
        return limit >= unit * .26f;
    }

    bool CheckPlacement(RECT current, float now)
    {
        int displacement = side * (dropped.Left - current.Left);
        if (current.Top != dropped.Top || displacement < confirmed || displacement > requested) return false;
        confirmed = displacement;
        return confirmed == requested || now - lastRequest < .24f;
    }

    bool MovePlayer(Vector2Int point)
    {
        if (point == expectedPlayer) return true;
        if (!SetWindowPos(windows.PlayerHandle, IntPtr.Zero, point.x, point.y, 0, 0, MoveFlags)) return false;
        expectedPlayer = point;
        return true;
    }

    bool Animate(float now)
    {
        var state = animator.GetCurrentAnimatorStateInfo(0);
        if (phase == Phase.Peek)
        {
            float t = now - started;
            int peek = side < 0 ? PeekL : PeekR;
            if (state.fullPathHash != peek && !(animator.IsInTransition(0) && animator.GetNextAnimatorStateInfo(0).fullPathHash == peek))
                return t < .55f && state.fullPathHash == Idle;
            float slide = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.07f, .46f, t));
            int x = Mathf.RoundToInt(Mathf.Lerp(self.Left, destination.x, slide));
            int y = Mathf.RoundToInt(Mathf.Lerp(self.Top, destination.y, slide));
            if (!MovePlayer(new Vector2Int(x, y))) return false;
            if (state.fullPathHash == peek && state.normalizedTime >= .98f)
            {
                animator.SetBool(Push, true);
                phase = Phase.Push;
                phaseTime = now;
            }
            return true;
        }

        if (state.fullPathHash != (side < 0 ? PushL : PushR))
            return now - phaseTime < .45f && state.fullPathHash == (side < 0 ? PeekL : PeekR);
        float seconds = state.normalizedTime * state.length;
        if (!MovePlayer(destination)) return false;
        if (seconds >= ContactStart && seconds <= ContactEnd)
        {
            if (!windows.GetUnityClientRect(out RECT client)) return false;
            var palm = windows.targetCamera.WorldToViewportPoint((leftHand.position + rightHand.position) * .5f);
            float contact = client.Left + palm.x * (client.Right - client.Left) - side * PalmDepth * unit;
            float edge = side < 0 ? frame.xMin : frame.xMax;
            int shift = Mathf.Clamp(Mathf.RoundToInt(side * (edge - contact)), 0, limit);
            if (shift > requested && requested == confirmed)
            {
                int dx = side * shift;
                if (frame.xMin - dx < work.xMin || frame.xMax - dx > work.xMax ||
                    !SetWindowPos(target, IntPtr.Zero, dropped.Left - dx, dropped.Top, 0, 0, MoveFlags | AsyncPosition)) return false;
                lastRequest = now;
                requested = shift;
            }
        }
        // The wave starts at 1.84 s in PET_WINDOW_PUSH_WAVE, after hand contact.
        if (!waveHeartsPlayed && confirmed > 0 && seconds >= 1.84f)
        {
            waveHeartsPlayed = true;
            if (TryGetComponent(out PetVoiceReactionHandler reactions))
                reactions.PlayHeadEffect(windows.targetCamera, AvatarHeartEffects.Reaction.WindowWave, side);
        }
        return state.normalizedTime < .985f;
    }

    void OnDisable() => End();

    void End()
    {
        if (phase >= Phase.Peek)
        {
            if (animator && animator.runtimeAnimatorController == bound && supported && animator.isInitialized)
            {
                animator.SetBool(Left, false);
                animator.SetBool(Right, false);
                animator.SetBool(Push, false);
            }
            nextAllowed = Time.unscaledTime + cooldownSeconds;
        }
        if (windows) windows.WindowCover = null;
        phase = Phase.Waiting;
        target = IntPtr.Zero;
    }

    static bool Down(int key) => GetAsyncKeyState(key) < 0;
    static bool SameSize(RECT a, RECT b) => a.Right - a.Left == b.Right - b.Left && a.Bottom - a.Top == b.Bottom - b.Top;

    Rect OffsetFrame(RECT origin, RECT current)
    {
        return new Rect(frame.x + (current.Left - origin.Left), frame.y + (current.Top - origin.Top), frame.width, frame.height);
    }

    static Rect VisibleFrame(IntPtr hwnd, RECT raw)
    {
        if (DwmGetWindowAttribute(hwnd, 9, out RECT r, RectSize) == 0 &&
            r.Left >= raw.Left && r.Top >= raw.Top && r.Right <= raw.Right && r.Bottom <= raw.Bottom &&
            r.Right > r.Left && r.Bottom > r.Top) raw = r;
        return Rect.MinMaxRect(raw.Left, raw.Top, raw.Right, raw.Bottom);
    }

    static bool TryWorkArea(IntPtr hwnd, out Rect rect)
    {
        var m = new MonitorInfo { size = Marshal.SizeOf<MonitorInfo>() };
        rect = default;
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 0), ref m)) return false;
        rect = Rect.MinMaxRect(m.work.Left, m.work.Top, m.work.Right, m.work.Bottom);
        return true;
    }

    const uint Moving = 0x2, MenuFlags = 0x4 | 0x8 | 0x10;
    const uint MoveFlags = 0x0001 | 0x0004 | 0x0010 | 0x0200;
    const uint AsyncPosition = 0x4000;

    [StructLayout(LayoutKind.Sequential)]
    struct ThreadInfo
    {
        public int size;
        public uint flags;
        public IntPtr active, focus, capture, menuOwner, moveSize, caret;
        public RECT caretRect;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int size; public RECT monitor, work; public uint flags; }

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref ThreadInfo info);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
#endif
}
