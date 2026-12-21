using System.Collections.Generic;
using UnityEngine;

namespace MateEngine.Mmd
{
    public sealed class MmdAssets : MonoBehaviour
    {
        readonly List<Object> owned = new List<Object>();

        public T Own<T>(T asset) where T : Object
        {
            if (asset) owned.Add(asset);
            return asset;
        }

        void OnDestroy()
        {
            for (int i = owned.Count - 1; i >= 0; --i)
                if (owned[i]) Destroy(owned[i]);
            owned.Clear();
        }
    }
}
