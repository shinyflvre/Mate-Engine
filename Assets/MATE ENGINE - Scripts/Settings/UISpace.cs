using System.Collections.Generic;
using UnityEngine;

public static class UISpace
{
    static readonly HashSet<Transform> ancestors = new HashSet<Transform>();

    public static bool TryGetMatrix(Transform from, Transform to, out Matrix4x4 matrix)
    {
        matrix = Matrix4x4.identity;
        if (from == null || to == null) return false;

        ancestors.Clear();
        for (var t = to; t != null; t = t.parent) ancestors.Add(t);

        Matrix4x4 fromToCommon = Matrix4x4.identity;
        Transform common = from;
        while (common != null && !ancestors.Contains(common))
        {
            fromToCommon = Local(common) * fromToCommon;
            common = common.parent;
        }
        if (common == null) return false;

        Matrix4x4 toToCommon = Matrix4x4.identity;
        for (var t = to; t != common; t = t.parent) toToCommon = Local(t) * toToCommon;
        if (Mathf.Abs(toToCommon.determinant) < 1e-12f) return false;

        matrix = toToCommon.inverse * fromToCommon;
        return IsFinite(matrix);
    }

    public static bool TryTransformRect(Transform from, Rect local, Transform space, out Rect result)
    {
        result = default;
        if (from == null || !TryGetMatrix(from, space, out var m)) return false;
        float xMin = float.MaxValue, yMin = float.MaxValue, xMax = float.MinValue, yMax = float.MinValue;
        for (int i = 0; i < 4; i++)
        {
            var p = m.MultiplyPoint3x4(new Vector3(i < 2 ? local.xMin : local.xMax, i % 2 == 0 ? local.yMin : local.yMax, 0f));
            if (p.x < xMin) xMin = p.x;
            if (p.x > xMax) xMax = p.x;
            if (p.y < yMin) yMin = p.y;
            if (p.y > yMax) yMax = p.y;
        }
        if (!IsFinite(xMin) || !IsFinite(xMax) || !IsFinite(yMin) || !IsFinite(yMax)) return false;
        result = Rect.MinMaxRect(xMin, yMin, xMax, yMax);
        return true;
    }

    public static bool TryVerticalRange(RectTransform rt, Transform space, out float bottom, out float top)
    {
        bottom = 0f;
        top = 0f;
        if (rt == null || !TryGetMatrix(rt, space, out var m)) return false;
        Rect r = rt.rect;
        float min = float.MaxValue;
        float max = float.MinValue;
        for (int i = 0; i < 4; i++)
        {
            var p = new Vector3(i < 2 ? r.xMin : r.xMax, i % 2 == 0 ? r.yMin : r.yMax, 0f);
            float y = m.MultiplyPoint3x4(p).y;
            if (y < min) min = y;
            if (y > max) max = y;
        }
        if (!IsFinite(min) || !IsFinite(max)) return false;
        bottom = min;
        top = max;
        return true;
    }

    public static bool TryMoveVertical(Transform t, Transform space, float dy)
    {
        if (t == null || t.parent == null || !IsFinite(dy)) return false;
        if (!TryGetMatrix(t.parent, space, out var m) || Mathf.Abs(m.determinant) < 1e-12f) return false;
        Vector3 local = m.inverse.MultiplyVector(new Vector3(0f, dy, 0f));
        if (!IsFinite(local.x) || !IsFinite(local.y) || !IsFinite(local.z)) return false;
        t.localPosition += local;
        return true;
    }

    public static bool TryPointY(Transform from, float y, Transform to, out float result)
    {
        result = 0f;
        if (!TryGetMatrix(from, to, out var m)) return false;
        result = m.MultiplyPoint3x4(new Vector3(0f, y, 0f)).y;
        return IsFinite(result);
    }

    static Matrix4x4 Local(Transform t)
    {
        Vector3 s = t.localScale;
        if (Mathf.Abs(s.z) < 1e-6f) s.z = 1f;
        return Matrix4x4.TRS(t.localPosition, t.localRotation, s);
    }

    static bool IsFinite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);

    static bool IsFinite(Matrix4x4 m)
    {
        for (int i = 0; i < 16; i++)
            if (!IsFinite(m[i])) return false;
        return true;
    }
}
