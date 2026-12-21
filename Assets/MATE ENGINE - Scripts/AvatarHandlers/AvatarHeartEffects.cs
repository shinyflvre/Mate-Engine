using UnityEngine;
using UnityEngine.UI;

// One small, non-interactive canvas per active avatar. Two overlapping bursts
// cover continuous strokes without allocating new objects on every mouse move.
[DisallowMultipleComponent]
[DefaultExecutionOrder(110)]
public sealed class AvatarHeartEffects : MonoBehaviour
{
    internal enum Reaction { HeadPat, WindowWave, FaceStroke }

    struct Burst
    {
        public Reaction kind;
        public float start;
        public int side;
        public Vector2 origin;
        public float scale;
        public int count;
    }

    const int HeartsPerBurst = 5;
    readonly Burst[] bursts = new Burst[2];
    readonly RawImage[] hearts = new RawImage[2 * HeartsPerBurst];
    Canvas surface;
    AudioSource pops;
    AudioClip wave, pat;
    int slot, patIndex;
    float nextPat;

    static bool Allowed => PetVoiceReactionHandler.GlobalHoverObjectsEnabled &&
        (!SaveLoadHandler.Instance || SaveLoadHandler.Instance.data == null || SaveLoadHandler.Instance.data.enableParticles);

    // Keep distances in projected avatar units, including orthographic zoom.
    internal static bool ProjectHead(Animator avatar, Camera camera, out Vector2 center, out float unit)
    {
        center = default;
        unit = 0;
        if (!avatar || !avatar.isActiveAndEnabled || !avatar.isHuman || !camera) return false;
        var head = avatar.GetBoneTransform(HumanBodyBones.Head);
        if (!head) return false;
        var pos = head.position;
        var screen = camera.WorldToScreenPoint(pos);
        if (screen.z <= 0f) return false;
        var height = avatar.humanScale * Mathf.Abs(avatar.transform.lossyScale.y);
        unit = Mathf.Abs(camera.WorldToScreenPoint(pos + camera.transform.up * height).y - screen.y);
        if (unit < 1f) return false;
        center = (Vector2)screen + Vector2.up * (.085f * unit);
        var left = avatar.GetBoneTransform(HumanBodyBones.LeftEye);
        var right = avatar.GetBoneTransform(HumanBodyBones.RightEye);
        if (left && right)
        {
            Vector2 eyes = camera.WorldToScreenPoint((left.position + right.position) * .5f);
            if ((eyes - (Vector2)screen).sqrMagnitude < unit * unit * .16f) center = eyes;
        }
        return true;
    }

    internal static void Emit(Animator avatar, Camera camera, Reaction kind, int side = 1)
    {
        if (!Allowed || !ProjectHead(avatar, camera, out Vector2 center, out float unit)) return;
        if (!avatar.TryGetComponent(out AvatarHeartEffects fx))
            fx = avatar.gameObject.AddComponent<AvatarHeartEffects>();
        fx.Begin(camera, center, unit, kind, side);
    }

    void Setup(Camera camera)
    {
        var root = new GameObject("Interaction Hearts", typeof(RectTransform), typeof(Canvas));
        root.transform.SetParent(transform, false);
        surface = root.GetComponent<Canvas>();
        surface.renderMode = RenderMode.ScreenSpaceCamera;
        surface.worldCamera = camera;
        surface.planeDistance = camera.nearClipPlane + .05f;
        surface.sortingOrder = -10;
        var atlas = Resources.Load<Texture2D>("MateEngineHearts/Hearts");
        for (int i = 0; i < hearts.Length; i++)
        {
            var obj = new GameObject("Heart", typeof(RectTransform), typeof(RawImage));
            obj.transform.SetParent(root.transform, false);
            var image = obj.GetComponent<RawImage>();
            image.raycastTarget = false;
            image.texture = atlas;
            image.enabled = false;
            hearts[i] = image;
        }
        pops = root.AddComponent<AudioSource>();
        pops.playOnAwake = false;
        pops.spatialBlend = 0f;
        pat = Resources.Load<AudioClip>("MateEngineHearts/Pat");
        wave = Resources.Load<AudioClip>("MateEngineHearts/Wave");
    }

    void Begin(Camera camera, Vector2 center, float unit, Reaction kind, int side)
    {
        float now = Time.unscaledTime;
        bool window = kind == Reaction.WindowWave;
        if (!window && now < nextPat) return;
        if (!surface) Setup(camera);
        if (surface.worldCamera != camera) surface.worldCamera = camera;
        surface.gameObject.SetActive(true);
        enabled = true;

        var viewport = camera.pixelRect;
        float cap = Mathf.Min(viewport.width, viewport.height);
        float size = Mathf.Clamp(unit, cap * .18f, cap * 1.75f);
        if (kind == Reaction.HeadPat) side = (patIndex & 1) == 0 ? 1 : -1;
        if (kind == Reaction.FaceStroke && (side > 0 ? viewport.xMax - center.x : center.x - viewport.xMin) < size * .29f)
            side = -side;

        // Start beside the face so the particles never cover the eyes.
        Vector2 origin = center - viewport.center;
        if (window) origin += new Vector2(side * .31f, .05f) * size;
        if (kind == Reaction.FaceStroke) origin += new Vector2(side * .22f, 0f) * size;
        if (kind == Reaction.HeadPat) origin.y += .18f * size;
        slot = 1 - slot;
        bursts[slot] = new Burst {
            kind = kind, start = now, side = side, origin = origin, scale = size,
            count = window ? 3 : kind == Reaction.FaceStroke ? 2 : 5
        };

        if (!window) nextPat = now + .78f;
        var clip = window ? wave : pat;
        pops.pitch = window ? 1f : (579f - 36f * (patIndex++ % 3)) / 579f;
        var settings = SaveLoadHandler.Instance ? SaveLoadHandler.Instance.data : null;
        pops.volume = Mathf.Clamp01(settings?.effectsVolume ?? 1f);
        if (clip && pops.volume > 0f) pops.PlayOneShot(clip);
    }

    void LateUpdate()
    {
        if (!surface || !surface.worldCamera || !surface.worldCamera.isActiveAndEnabled || !Allowed) { enabled = false; return; }
        bool active = false;
        for (int b = 0; b < bursts.Length; b++)
        {
            ref Burst burst = ref bursts[b];
            if (burst.count == 0) continue;
            float age = Time.unscaledTime - burst.start;
            bool live = false;
            for (int i = 0; i < HeartsPerBurst; i++)
            {
                RawImage heart = hearts[b * HeartsPerBurst + i];
                bool headPat = burst.kind == Reaction.HeadPat;
                float delay = headPat ? .05f * i : burst.kind == Reaction.FaceStroke ? .16f * i : 0f;
                float p = (age - delay) / (headPat ? 1.31f : 1.4f);
                if (i >= burst.count || p >= 1f) { heart.enabled = false; continue; }
                live = true;
                if (p <= 0f) { heart.enabled = false; continue; }
                Draw(heart, burst, i, p);
            }
            if (!live) burst.count = 0;
            active |= live;
        }
        if (!active) enabled = false;
    }

    // Same paths, timing and alternating pink highlights as the X4 trailer.
    static void Draw(RawImage image, Burst burst, int i, float p)
    {
        float dir = burst.side, x, y, diameter, angle, alpha = 1f;
        float pulse = Mathf.Sin(p * Mathf.PI);
        if (burst.kind == Reaction.WindowWave)
        {
            x = dir * (42f * i + 12f * Mathf.Sin(7f * p + i)) / 375f;
            y = (150f * p + 26f * Mathf.Sin(Mathf.PI * p + i * 2f)) / 375f;
            diameter = (i == 0 ? 54f : i == 1 ? 28f : 38f) * pulse / 375f;
            angle = -.19f * dir * Mathf.Sin(i + 6f * p);
        }
        else if (burst.kind == Reaction.HeadPat)
        {
            if ((i & 1) != 0) dir = -dir;
            x = dir * (163f + 44f * i + 129f * p + 16f * Mathf.Sin(7f * p + i)) / 955f;
            y = (297f * p - 39f - 62f * i) / 955f;
            float t = Mathf.Min(1f, p / .24f) - 1f;
            diameter = (50f + 10f * i) * (1f + t * t * (2.45f * t + 1.45f)) / 955f;
            angle = -dir * (.26f + .2f * Mathf.Cos(p * 2f * Mathf.PI));
            alpha = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.61f, 1f, p));
        }
        else
        {
            x = dir * (.047f * i + .032f * p);
            y = .137f * p;
            diameter = .05f * pulse * (1f - .35f * i);
            angle = -dir * (.27f - .42f * i);
        }

        bool light = burst.kind != Reaction.WindowWave && (i & 1) != 0;
        image.uvRect = new Rect(light ? .5f : 0f, 0, .5f, 1f);
        image.color = new Color(1f, 1f, 1f, alpha);
        var rt = image.rectTransform;
        rt.anchoredPosition = burst.origin + burst.scale * new Vector2(x, y);
        rt.localRotation = Quaternion.Euler(0, 0, angle * Mathf.Rad2Deg);
        rt.sizeDelta = Vector2.one * (burst.scale * diameter);
        image.enabled = true;
    }

    void OnDisable()
    {
        if (surface) surface.gameObject.SetActive(false);
        for (int i = 0; i < bursts.Length; i++) bursts[i].count = 0;
        for (int i = 0; i < hearts.Length; i++) if (hearts[i]) hearts[i].enabled = false;
        nextPat = 0f;
    }
}
