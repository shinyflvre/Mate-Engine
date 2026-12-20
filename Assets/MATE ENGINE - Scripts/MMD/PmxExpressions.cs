using System;
using System.Collections.Generic;
using UnityEngine;

namespace MateEngine.Mmd
{
    // Bridge the engine's avatar expressions to the PMX mesh. Zero input
    // releases a channel, leaving native animation curves free to drive it.
    [DefaultExecutionOrder(11000)]
    public sealed class PmxExpressions : MonoBehaviour
    {
        readonly List<(int index, Func<float> read)> channels = new();
        float[] applied;
        SkinnedMeshRenderer body;
        UniversalBlendshapes face;

        void Start()
        {
            body = GetComponent<PmxRig>().Renderer;
            face = GetComponent<UniversalBlendshapes>();
            if (!face || !body) { enabled = false; return; }
            var mesh = body.sharedMesh;
            void Map(Func<float> read, params string[] aliases)
            {
                foreach (string key in aliases)
                {
                    int index = mesh.GetBlendShapeIndex(key);
                    if (index < 0) continue;
                    channels.Add((index,read));
                    return;
                }
            }
            Map(() => face.Blink, "まばたき","瞬き","Blink");
            Map(() => face.Blink_L, "ウィンク","ウィンク２","ウィンク左","Blink_L");
            Map(() => face.Blink_R, "ウィンク右","ｳｨﾝｸ２右","Blink_R");
            Map(() => face.A, "あ","A");
            Map(() => face.I, "い","I");
            Map(() => face.U, "う","U");
            Map(() => face.E, "え","E");
            Map(() => face.O, "お","O");
            Map(() => face.Joy, "にこり","にっこり","Joy");
            Map(() => face.Angry, "怒り","Angry");
            Map(() => face.Sorrow, "困る","悲しい","Sorrow");
            Map(() => face.Fun, "笑い","Fun");
            Map(() => face.Neutral, "真面目","Neutral");
            applied = new float[channels.Count];
        }

        void LateUpdate()
        {
            if (!face || !body) return;
            for (int i = 0; i < channels.Count; ++i)
            {
                var channel = channels[i];
                float weight = 100f * Mathf.Clamp01(channel.read());
                if (weight > 0 || (applied[i] > 0 && Mathf.Approximately(body.GetBlendShapeWeight(channel.index), applied[i])))
                    body.SetBlendShapeWeight(channel.index, weight);
                applied[i] = weight;
            }
        }
    }
}
