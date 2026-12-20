using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using UnityEngine;

public class AvatarHideHandler : MonoBehaviour
{
    [Header("Feature")]
    public bool enableHiding = true;

    [Header("Animator")]
    public Animator animator;
    public string hideLeftParam = "HideLeft";
    public string hideRightParam = "HideRight";
    public string hideLeftState = "Hide Left";
    public string hideRightState = "Hide Right";
    [Tooltip("Animator bools that end hiding when they become true")]
    public string[] releaseIfBoolTrue = { "isBigScreen", "isBigScreenAlarm", "isWindowSit", "isSitting", "IsSleeping", "isCustomDancing", "isWaitingForDancing" };
    [Tooltip("Animator bools whose feature positions the window itself, so the avatar is not moved back inside on release")]
    public string[] windowOwnerBools = { "isBigScreen", "isBigScreenAlarm", "isWindowSit" };

    [Header("Trigger")]
    [Tooltip("Cursor distance in pixels to an outer monitor edge that starts hiding while dragging")]
    public int edgeTriggerPx = 12;
    [Tooltip("Also start hiding when the hips are dragged past an outer monitor edge")]
    public bool triggerWhenHipsPassEdge = true;
    [Tooltip("Pixels the cursor has to be dragged back inward to leave the hide pose")]
    public int releaseDragPx = 90;
    [Tooltip("Seconds to wait for the hide state before giving up")]
    public float maxWaitForHideState = 1.5f;

    [Header("Edge Alignment")]
    [Tooltip("How far the hands sit inside the screen edge, in avatar units (1 = avatar hip height, 0.1 = 10 %). Higher shows more of the avatar")]
    [Range(-0.5f, 0.5f)] public float gripInset = 0.1f;
    [Tooltip("Smoothing time in seconds while the window follows the grip onto the edge")]
    public float slideToEdgeTime = 0.12f;
    [Tooltip("On release without dragging, the avatar root is moved this far inside the monitor (avatar units)")]
    [Range(0f, 2f)] public float returnInsideMargin = 0.6f;

    [Header("Camera")]
    public Camera targetCamera;

    enum Side { None, Left, Right }
    enum Phase { None, Entering, Sliding, Locked }

    Side side = Side.None;
    Phase phase = Phase.None;
    AvatarAnimatorController controller;
    RuntimeAnimatorController cachedController;
    Avatar cachedAvatar;
    Transform hips, leftHand, rightHand;
    int hideLeftHash, hideRightHash;
    bool hasHideParams;
    int[] releaseHashes = new int[0];
    int[] windowOwnerHashes = new int[0];
    IntPtr hwnd = IntPtr.Zero;
    IntPtr hideMonitor = IntPtr.Zero;
    Vector3 anchorLocal;
    float hideStartTime;
    float slideVelocity;
    int referenceInwardPx;
    bool wasDragging;
    bool rearmRequired;

    public bool IsHidden => side != Side.None;

    void OnDisable()
    {
        if (side != Side.None) ClearState();
        rearmRequired = false;
        wasDragging = false;
    }

    void LateUpdate()
    {
        if (Application.isEditor) return;
        if (!Prepare()) return;

        bool dragging = controller != null && controller.isDragging;
        if (GetCursorPos(out POINT cursor))
        {
            if (side == Side.None) UpdateNotHidden(cursor, dragging);
            else UpdateHidden(cursor, dragging);
        }
        if (!dragging) rearmRequired = false;
        wasDragging = dragging;
    }

    bool Prepare()
    {
        if (animator == null) animator = GetComponent<Animator>();
        if (animator == null || !animator.isActiveAndEnabled || animator.runtimeAnimatorController == null) return false;
        if (controller == null) controller = GetComponent<AvatarAnimatorController>();
        if (targetCamera == null) targetCamera = Camera.main;
        if (targetCamera == null) return false;
        if (hwnd == IntPtr.Zero) hwnd = Process.GetCurrentProcess().MainWindowHandle;
        if (hwnd == IntPtr.Zero) return false;
        if (cachedController != animator.runtimeAnimatorController) CacheParameters();
        if (cachedAvatar != animator.avatar) CacheBones();
        if (!hasHideParams)
        {
            if (side != Side.None) ClearState();
            return false;
        }
        return true;
    }

    void CacheParameters()
    {
        cachedController = animator.runtimeAnimatorController;
        hideLeftHash = Animator.StringToHash(hideLeftParam);
        hideRightHash = Animator.StringToHash(hideRightParam);
        var boolNames = new HashSet<string>();
        foreach (var p in animator.parameters)
            if (p.type == AnimatorControllerParameterType.Bool) boolNames.Add(p.name);
        hasHideParams = boolNames.Contains(hideLeftParam) && boolNames.Contains(hideRightParam);
        releaseHashes = ToHashes(releaseIfBoolTrue, boolNames);
        windowOwnerHashes = ToHashes(windowOwnerBools, boolNames);
    }

    static int[] ToHashes(string[] names, HashSet<string> existing)
    {
        var list = new List<int>();
        if (names != null)
            foreach (var n in names)
                if (!string.IsNullOrEmpty(n) && existing.Contains(n)) list.Add(Animator.StringToHash(n));
        return list.ToArray();
    }

    void CacheBones()
    {
        cachedAvatar = animator.avatar;
        bool human = animator.isHuman;
        hips = human ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
        leftHand = human ? animator.GetBoneTransform(HumanBodyBones.LeftHand) : null;
        rightHand = human ? animator.GetBoneTransform(HumanBodyBones.RightHand) : null;
    }

    void UpdateNotHidden(POINT cursor, bool dragging)
    {
        if (!enableHiding || !dragging || AnyTrue(releaseHashes)) return;
        bool triggered = FindTrigger(cursor, out Side s, out IntPtr monitor, out RECT rect);
        if (rearmRequired)
        {
            if (!triggered) rearmRequired = false;
            return;
        }
        if (!triggered) return;

        side = s;
        hideMonitor = monitor;
        phase = Phase.Entering;
        hideStartTime = Time.unscaledTime;
        slideVelocity = 0f;
        referenceInwardPx = InwardPx(cursor.x, rect, side);
        animator.SetBool(hideLeftHash, side == Side.Left);
        animator.SetBool(hideRightHash, side == Side.Right);
    }

    void UpdateHidden(POINT cursor, bool dragging)
    {
        if (!enableHiding || AnyTrue(releaseHashes))
        {
            Release(dragging);
            return;
        }
        if (!TryGetMonitorRect(hideMonitor, out RECT rect))
        {
            hideMonitor = MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST);
            if (!TryGetMonitorRect(hideMonitor, out rect)) return;
        }
        if (dragging)
        {
            int inward = InwardPx(cursor.x, rect, side);
            if (!wasDragging) referenceInwardPx = inward;
            else if (inward - referenceInwardPx > releaseDragPx)
            {
                Release(true);
                rearmRequired = true;
                return;
            }
        }
        if (phase == Phase.Entering)
        {
            if (IsInHideState())
            {
                anchorLocal = transform.InverseTransformPoint(LiveAnchorWorld());
                phase = Phase.Sliding;
            }
            else if (Time.unscaledTime - hideStartTime > maxWaitForHideState)
            {
                Release(dragging);
                rearmRequired = dragging;
                return;
            }
        }
        AlignGripToEdge(rect);
    }

    bool FindTrigger(POINT cursor, out Side s, out IntPtr monitor, out RECT rect)
    {
        s = Side.None;
        monitor = MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST);
        if (!TryGetMonitorRect(monitor, out rect)) return false;

        float hipsX = float.NaN;
        if (triggerWhenHipsPassEdge && hips != null && ProjectToDesktop(hips.position, out float hx)) hipsX = hx;

        bool nearLeft = cursor.x - rect.Left <= edgeTriggerPx || (!float.IsNaN(hipsX) && hipsX < rect.Left);
        bool nearRight = (rect.Right - 1) - cursor.x <= edgeTriggerPx || (!float.IsNaN(hipsX) && hipsX > rect.Right);

        if (nearLeft && IsOuterEdge(rect, Side.Left, cursor.y)) s = Side.Left;
        else if (nearRight && IsOuterEdge(rect, Side.Right, cursor.y)) s = Side.Right;
        return s != Side.None;
    }

    static bool IsOuterEdge(RECT rect, Side s, int y)
    {
        var outside = new POINT
        {
            x = s == Side.Left ? rect.Left - 1 : rect.Right,
            y = Mathf.Clamp(y, rect.Top, rect.Bottom - 1)
        };
        return MonitorFromPoint(outside, MONITOR_DEFAULTTONULL) == IntPtr.Zero;
    }

    bool IsInHideState()
    {
        if (animator.IsInTransition(0)) return false;
        return animator.GetCurrentAnimatorStateInfo(0).IsName(side == Side.Left ? hideLeftState : hideRightState);
    }

    Vector3 LiveAnchorWorld()
    {
        Vector3 grip;
        if (leftHand != null && rightHand != null) grip = (leftHand.position + rightHand.position) * 0.5f;
        else if (leftHand != null) grip = leftHand.position;
        else if (rightHand != null) grip = rightHand.position;
        else grip = hips != null ? hips.position : transform.position;

        Vector3 inwardWorld = targetCamera.transform.right * (side == Side.Left ? 1f : -1f);
        return grip - inwardWorld * (gripInset * AvatarUnitWorld());
    }

    void AlignGripToEdge(RECT rect)
    {
        Vector3 anchorWorld = phase == Phase.Entering ? LiveAnchorWorld() : transform.TransformPoint(anchorLocal);
        if (!ProjectToDesktop(anchorWorld, out float anchorX)) return;
        if (!GetWindowRect(hwnd, out RECT win)) return;

        float edgeX = side == Side.Left ? rect.Left : rect.Right;
        float targetLeft = win.Left + (edgeX - anchorX);
        float nextLeft = targetLeft;
        if (phase == Phase.Entering)
        {
            nextLeft = Mathf.SmoothDamp(win.Left, targetLeft, ref slideVelocity, Mathf.Max(0.01f, slideToEdgeTime), Mathf.Infinity, Time.unscaledDeltaTime);
        }
        else if (phase == Phase.Sliding)
        {
            nextLeft = Mathf.SmoothDamp(win.Left, targetLeft, ref slideVelocity, Mathf.Max(0.01f, slideToEdgeTime), Mathf.Infinity, Time.unscaledDeltaTime);
            if (Mathf.Abs(targetLeft - nextLeft) <= 1f)
            {
                nextLeft = targetLeft;
                phase = Phase.Locked;
            }
        }
        int x = Mathf.RoundToInt(nextLeft);
        if (x != win.Left) SetWindowPos(hwnd, IntPtr.Zero, x, win.Top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    void Release(bool dragging)
    {
        Side oldSide = side;
        IntPtr oldMonitor = hideMonitor;
        bool windowOwned = AnyTrue(windowOwnerHashes);
        ClearState();
        if (!dragging && !windowOwned) MoveRootInside(oldSide, oldMonitor);
    }

    void ClearState()
    {
        side = Side.None;
        phase = Phase.None;
        slideVelocity = 0f;
        hideMonitor = IntPtr.Zero;
        if (animator != null && animator.isActiveAndEnabled && hasHideParams)
        {
            animator.SetBool(hideLeftHash, false);
            animator.SetBool(hideRightHash, false);
        }
    }

    void MoveRootInside(Side oldSide, IntPtr monitor)
    {
        if (oldSide == Side.None || returnInsideMargin <= 0f) return;
        if (!TryGetMonitorRect(monitor, out RECT rect)) return;
        if (!GetWindowRect(hwnd, out RECT win)) return;

        Vector3 root = transform.position;
        if (!ProjectToDesktop(root, out float rootX)) return;
        if (!ProjectToDesktop(root + targetCamera.transform.right * AvatarUnitWorld(), out float unitX)) return;

        float margin = returnInsideMargin * Mathf.Abs(unitX - rootX);
        float shift = oldSide == Side.Left
            ? Mathf.Max(0f, rect.Left + margin - rootX)
            : Mathf.Min(0f, rect.Right - margin - rootX);
        int dx = Mathf.RoundToInt(shift);
        if (dx != 0) SetWindowPos(hwnd, IntPtr.Zero, win.Left + dx, win.Top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    float AvatarUnitLocal() => animator != null && animator.isHuman ? animator.humanScale : 1f;

    float AvatarUnitWorld() => AvatarUnitLocal() * Mathf.Abs(transform.lossyScale.x);

    bool AnyTrue(int[] hashes)
    {
        for (int i = 0; i < hashes.Length; i++)
            if (animator.GetBool(hashes[i])) return true;
        return false;
    }

    static int InwardPx(int x, RECT rect, Side s) => s == Side.Left ? x - rect.Left : (rect.Right - 1) - x;

    bool ProjectToDesktop(Vector3 world, out float x)
    {
        x = 0f;
        if (!GetClientRect(hwnd, out RECT client)) return false;
        var origin = new POINT();
        if (!ClientToScreen(hwnd, ref origin)) return false;
        Vector3 sp = targetCamera.WorldToScreenPoint(world);
        float clientWidth = Mathf.Max(1, client.Right - client.Left);
        x = origin.x + sp.x * (clientWidth / Mathf.Max(1, targetCamera.pixelWidth));
        return true;
    }

    static bool TryGetMonitorRect(IntPtr monitor, out RECT rect)
    {
        rect = new RECT();
        if (monitor == IntPtr.Zero) return false;
        var info = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
        if (!GetMonitorInfo(monitor, ref info)) return false;
        rect = info.rcMonitor;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    const uint MONITOR_DEFAULTTONULL = 0;
    const uint MONITOR_DEFAULTTONEAREST = 2;
    const uint SWP_NOSIZE = 0x0001;
    const uint SWP_NOZORDER = 0x0004;
    const uint SWP_NOACTIVATE = 0x0010;

    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT point, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
