using UnityEngine;
using System.Linq;

public class AvatarBigScreenTouchHandler : MonoBehaviour
{
    [Header("Spring Bone Touch Settings")]
    public float mouseColliderRadius = 0.04f;

    private AvatarBigScreenHandler bigScreenHandler;
    private Animator avatarAnimator;
    private Camera mainCamera;

    private GameObject mouseColliderObj;
    private VRM.VRMSpringBoneColliderGroup mouseSpringColliderGroupVRM0;
    private UniVRM10.VRM10SpringBoneColliderGroup mouseSpringColliderGroupVRM1;
    private UniVRM10.VRM10SpringBoneCollider mouseSpringColliderVRM1;
    private static readonly int HairStrokeHash = Animator.StringToHash("HairStroke");
    private bool hasHairStrokeParam;
    private bool trackingFace;
    private Vector2 lastFacePoint;
    private float strokeDistance;
    private float nextFaceBurst;


    void Awake()
    {
        bigScreenHandler = GetComponent<AvatarBigScreenHandler>();
        mainCamera = Camera.main;
        SetAnimator(GetComponent<Animator>());
    }

    void Start()
    {
        // Imported models receive their behaviours one at a time after Awake.
        if (!bigScreenHandler) bigScreenHandler = GetComponent<AvatarBigScreenHandler>();
        if (bigScreenHandler && bigScreenHandler.MainCamera) mainCamera = bigScreenHandler.MainCamera;
        if (!avatarAnimator) SetAnimator(GetComponentInChildren<Animator>());
    }

    public void SetAnimator(Animator value)
    {
        avatarAnimator = value;
        trackingFace = false;
        hasHairStrokeParam = avatarAnimator != null && AnimatorHasBool(avatarAnimator, "HairStroke");
    }
    void Update()
    {
        if (bigScreenHandler == null || avatarAnimator == null || mainCamera == null)
            return;

        if (bigScreenHandler.IsBigScreenActive)
        {
            if (Input.GetMouseButton(0))
            {
                HandleSpringBoneTouch();
                TrackFaceStroke(Input.mousePosition);
                if (hasHairStrokeParam) avatarAnimator.SetBool(HairStrokeHash, true);
            }
            else
            {
                CleanupMouseCollider();
                if (hasHairStrokeParam) avatarAnimator.SetBool(HairStrokeHash, false);
            }
        }
        else
        {
            CleanupMouseCollider();
            if (hasHairStrokeParam) avatarAnimator.SetBool(HairStrokeHash, false);
        }
    }

    bool AnimatorHasBool(Animator anim, string name)
    {
        foreach (var p in anim.parameters)
            if (p.type == AnimatorControllerParameterType.Bool && p.name == name)
                return true;
        return false;
    }

    void OnDisable()
    {
        if (avatarAnimator != null && hasHairStrokeParam) avatarAnimator.SetBool(HairStrokeHash, false);
        CleanupMouseCollider();
    }


    void TrackFaceStroke(Vector2 mouse)
    {
        if (!bigScreenHandler.CanStrokeFace || MenuActions.IsReactionBlocked() ||
            !mainCamera.pixelRect.Contains(mouse) ||
            !AvatarHeartEffects.ProjectHead(avatarAnimator, mainCamera, out var center, out float unit))
        {
            trackingFace = false;
            return;
        }

        // Match the projected face regardless of camera zoom and avatar height.
        Vector2 offset = (mouse - center) / unit;
        if (offset.x * offset.x / (.20f * .20f) + offset.y * offset.y / (.23f * .23f) > 1f)
        {
            trackingFace = false;
            return;
        }
        if (!trackingFace)
        {
            trackingFace = true;
            lastFacePoint = mouse;
            strokeDistance = 0f;
            return;
        }

        float delta = Vector2.Distance(lastFacePoint, mouse);
        if (delta < 1f) return;
        lastFacePoint = mouse;
        if (Time.unscaledTime < nextFaceBurst) return;
        strokeDistance += delta;
        if (strokeDistance < Mathf.Clamp(.028f * unit, 4f, 35f)) return;
        strokeDistance = 0f;
        nextFaceBurst = Time.unscaledTime + .83f;
        if (TryGetComponent(out PetVoiceReactionHandler reactions))
            reactions.PlayHeadEffect(mainCamera, AvatarHeartEffects.Reaction.FaceStroke, offset.x < 0f ? -1 : 1);
    }

    void HandleSpringBoneTouch()
    {
        if (mouseColliderObj == null)
        {
            mouseColliderObj = new GameObject("MouseSpringBoneCollider");
            mouseColliderObj.hideFlags = HideFlags.HideAndDontSave;

            // VRM0
            var vrmSpringBones = avatarAnimator.GetComponentsInChildren<VRM.VRMSpringBone>();
            if (vrmSpringBones != null && vrmSpringBones.Length > 0)
            {
                mouseSpringColliderGroupVRM0 = mouseColliderObj.AddComponent<VRM.VRMSpringBoneColliderGroup>();
                var sc = new VRM.VRMSpringBoneColliderGroup.SphereCollider
                {
                    Offset = Vector3.zero,
                    Radius = mouseColliderRadius
                };
                mouseSpringColliderGroupVRM0.Colliders = new VRM.VRMSpringBoneColliderGroup.SphereCollider[] { sc };

                foreach (var sb in vrmSpringBones)
                {
                    var list = sb.ColliderGroups?.ToList() ?? new System.Collections.Generic.List<VRM.VRMSpringBoneColliderGroup>();
                    if (!list.Contains(mouseSpringColliderGroupVRM0))
                    {
                        list.Add(mouseSpringColliderGroupVRM0);
                        sb.ColliderGroups = list.ToArray();
                    }
                }
            }
            // VRM1
            var vrm10SpringBones = avatarAnimator.GetComponentsInChildren<UniVRM10.VRM10SpringBoneJoint>();
            if (vrm10SpringBones != null && vrm10SpringBones.Length > 0)
            {
                mouseSpringColliderGroupVRM1 = mouseColliderObj.AddComponent<UniVRM10.VRM10SpringBoneColliderGroup>();
                mouseSpringColliderGroupVRM1.Name = "MouseColliderGroup";
                mouseSpringColliderGroupVRM1.Colliders = new System.Collections.Generic.List<UniVRM10.VRM10SpringBoneCollider>();
                mouseSpringColliderVRM1 = mouseColliderObj.AddComponent<UniVRM10.VRM10SpringBoneCollider>();
                mouseSpringColliderVRM1.ColliderType = UniVRM10.VRM10SpringBoneColliderTypes.Sphere;
                mouseSpringColliderVRM1.Offset = Vector3.zero;
                mouseSpringColliderVRM1.Radius = mouseColliderRadius;
                mouseSpringColliderGroupVRM1.Colliders.Add(mouseSpringColliderVRM1);

                var vrm10Root = avatarAnimator.GetComponentInParent<UniVRM10.Vrm10Instance>();
                if (vrm10Root != null && vrm10Root.SpringBone != null)
                {
                    if (!vrm10Root.SpringBone.ColliderGroups.Contains(mouseSpringColliderGroupVRM1))
                        vrm10Root.SpringBone.ColliderGroups.Add(mouseSpringColliderGroupVRM1);
                }
            }
        }

        // ColliderObjekt an Mausposition setzen (auf 3D-Position in Avatarnähe)
        Vector3 mouse = Input.mousePosition;
        float zDist = 1.0f;
        if (bigScreenHandler.attachBone != HumanBodyBones.LastBone)
        {
            var bone = avatarAnimator.GetBoneTransform(bigScreenHandler.attachBone);
            if (bone)
            {
                Vector3 boneScreen = mainCamera.WorldToScreenPoint(bone.position);
                zDist = Mathf.Max(0.4f, boneScreen.z);
            }
        }
        mouse.z = zDist;
        Vector3 world = mainCamera.ScreenToWorldPoint(mouse);
        mouseColliderObj.transform.position = world;
    }

    void CleanupMouseCollider()
    {
        trackingFace = false;
        if (mouseColliderObj != null)
        {
            // VRM0
            if (mouseSpringColliderGroupVRM0 != null && avatarAnimator != null)
            {
                var vrmSpringBones = avatarAnimator.GetComponentsInChildren<VRM.VRMSpringBone>();
                foreach (var sb in vrmSpringBones)
                {
                    var list = sb.ColliderGroups?.ToList() ?? new System.Collections.Generic.List<VRM.VRMSpringBoneColliderGroup>();
                    if (list.Contains(mouseSpringColliderGroupVRM0))
                    {
                        list.Remove(mouseSpringColliderGroupVRM0);
                        sb.ColliderGroups = list.ToArray();
                    }
                }
            }
            // VRM1
            if (mouseSpringColliderGroupVRM1 != null && avatarAnimator != null)
            {
                var vrm10Root = avatarAnimator.GetComponentInParent<UniVRM10.Vrm10Instance>();
                if (vrm10Root != null && vrm10Root.SpringBone != null &&
                    vrm10Root.SpringBone.ColliderGroups.Contains(mouseSpringColliderGroupVRM1))
                {
                    vrm10Root.SpringBone.ColliderGroups.Remove(mouseSpringColliderGroupVRM1);
                }
            }

            Destroy(mouseColliderObj);
            mouseColliderObj = null;
            mouseSpringColliderGroupVRM0 = null;
            mouseSpringColliderGroupVRM1 = null;
            mouseSpringColliderVRM1 = null;
        }
    }
}