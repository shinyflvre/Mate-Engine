using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace MateEngine.Mmd
{
    public static class PmxThumbnail
    {
        const int Resolution = 384;

        // Returns a readable image owned by the caller. Culling is disabled for
        // every scene layer; only the explicitly submitted avatar gets drawn.
        public static Texture2D Create(PmxRig rig)
        {
            if (!rig || !rig.Renderer || !rig.Renderer.sharedMesh ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) return null;
            var oldTarget = RenderTexture.active;
            RenderTexture target = null;
            GameObject preview = null;
            Camera camera = null;
            CommandBuffer draw = null;
            Mesh pose = null;
            Texture2D image = null;
            try
            {
                var renderer = rig.Renderer;
                pose = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                renderer.BakeMesh(pose);
                pose.RecalculateBounds();
                var root = rig.transform;
                var animator = rig.GetComponent<Animator>();
                var head = animator && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
                var bounds = pose.bounds;
                var matrix = renderer.localToWorldMatrix;
                float height = Mathf.Max(.01f, bounds.size.y * matrix.MultiplyVector(Vector3.up).magnitude);
                Vector3 centre = head ? head.position : matrix.MultiplyPoint3x4(bounds.center) + root.up * height * .32f;
                float top = Vector3.Dot(matrix.MultiplyPoint3x4(bounds.center) - centre, root.up) + height * .5f;
                float framing = Mathf.Clamp(top * 1.24f, height * .19f, height * .34f);

                preview = new GameObject("PMX portrait") { hideFlags = HideFlags.HideAndDontSave };
                camera = preview.AddComponent<Camera>();
                camera.enabled = false;
                camera.cameraType = CameraType.Preview;
                camera.cullingMask = 0;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.clear;
                camera.orthographic = true;
                camera.orthographicSize = framing;
                camera.aspect = 1;
                camera.nearClipPlane = .001f;
                camera.farClipPlane = 5 * height;
                camera.allowHDR = false;
                camera.useOcclusionCulling = false;
                preview.transform.SetPositionAndRotation(centre + root.forward * (2 * height),
                    Quaternion.LookRotation(-root.forward, root.up));

                target = RenderTexture.GetTemporary(Resolution, Resolution, 24, RenderTextureFormat.ARGB32);
                camera.targetTexture = target;
                draw = new CommandBuffer { name = "PMX thumbnail" };
                var props = new MaterialPropertyBlock();
                props.SetFloat("_Portrait", 1f);
                var materials = renderer.sharedMaterials;
                for (int pass = 0; pass <= 1; ++pass)
                {
                    for (int i = 0; i < materials.Length && i < pose.subMeshCount; ++i)
                    {
                        var mat = materials[i];
                        if (!mat || (mat.renderQueue >= (int)RenderQueue.Transparent) != (pass == 1)) continue;
                        bool mtoon = mat.HasProperty("_MToonVersion");
                        draw.DrawMesh(pose, matrix, mat, i, 0, mtoon ? null : props);
                        if (mat.GetFloat(mtoon ? "_OutlineWidth" : "_EdgeSize") > 0)
                            draw.DrawMesh(pose, matrix, mat, i, 1, mtoon ? null : props);
                    }
                }
                camera.AddCommandBuffer(CameraEvent.AfterEverything, draw);
                camera.Render();
                RenderTexture.active = target;
                image = new Texture2D(Resolution, Resolution, TextureFormat.RGBA32, false);
                image.ReadPixels(new Rect(0, 0, Resolution, Resolution), 0, 0, false);
                image.Apply(false, false);
                return image;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[PMX] Could not render avatar thumbnail: " + e.Message);
                if (image) Release(image);
                return null;
            }
            finally
            {
                RenderTexture.active = oldTarget;
                if (camera)
                {
                    camera.RemoveAllCommandBuffers();
                    camera.targetTexture = null;
                }
                draw?.Release();
                if (target) RenderTexture.ReleaseTemporary(target);
                if (pose) Release(pose);
                if (preview) Release(preview);
            }
        }

        static void Release(Object item)
        {
            if (Application.isPlaying) Object.Destroy(item);
            else Object.DestroyImmediate(item);
        }
    }
}
