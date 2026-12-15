using System.Collections.Generic;
using Unity.Barracuda;
using UnityEngine;

namespace MapfV2
{
    /// <summary>Trained models available to the scene by name (filled by Tools > MAPF v2 > Import Trained Models).</summary>
    public class ModelLibrary : MonoBehaviour
    {
        [System.Serializable]
        public class Entry { public string name; public NNModel model; }
        public List<Entry> models = new List<Entry>();

        public NNModel Find(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (var e in models) if (e.name == name) return e.model;
            Debug.LogError($"[MAPFv2] Model '{name}' is not in the Model Library");
            return null;
        }
    }
}
