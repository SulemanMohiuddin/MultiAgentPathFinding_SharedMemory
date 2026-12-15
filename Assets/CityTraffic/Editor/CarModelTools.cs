using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Unity.Barracuda;
using Unity.MLAgents.Policies;

namespace CityTraffic.EditorTools
{
    /// <summary>
    /// Tools > City Traffic > Freeze Cars With Trained Model
    ///   Copies a trained CarAgent .onnx into the project and puts it on every car in the open scene in
    ///   Inference Only mode: the cars drive with that brain but never learn and never connect to the
    ///   trainer. Used for stage 2 (train the master only) and for demos / evaluation runs.
    /// Tools > City Traffic > Unfreeze Cars (train them again)
    ///   Back to Default mode with no model, so mlagents-learn trains the cars.
    /// </summary>
    public static class CarModelTools
    {
        const string ModelDir = "Assets/CityTraffic/Models";

        [MenuItem("Tools/City Traffic/Freeze Cars With Trained Model...")]
        public static void FreezeCars()
        {
            string resultsDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "results"));
            string start = Directory.Exists(Path.Combine(resultsDir, "CityCarsStopGo"))
                ? Path.Combine(resultsDir, "CityCarsStopGo") : resultsDir;
            string src = EditorUtility.OpenFilePanel("Pick the trained car model (e.g. results/CityCarsStopGo/CarAgent.onnx)", start, "onnx");
            if (string.IsNullOrEmpty(src)) return;

            if (!AssetDatabase.IsValidFolder(ModelDir)) AssetDatabase.CreateFolder("Assets/CityTraffic", "Models");
            string run = new DirectoryInfo(Path.GetDirectoryName(src)).Name;
            if (run == "CarAgent") run = new DirectoryInfo(Path.GetDirectoryName(Path.GetDirectoryName(src))).Name;
            string dst = $"{ModelDir}/CarAgent_{run}.onnx";
            File.Copy(src, Path.GetFullPath(Path.Combine(Application.dataPath, "..", dst)), true);
            AssetDatabase.ImportAsset(dst, ImportAssetOptions.ForceUpdate);
            var model = AssetDatabase.LoadAssetAtPath<NNModel>(dst);
            if (model == null) { EditorUtility.DisplayDialog("Freeze cars", $"Could not load {dst} as a model.", "OK"); return; }

            int n = SetAllCars(model, BehaviorType.InferenceOnly);
            Debug.Log($"Froze {n} cars with {dst} (Inference Only). Stage 2 will now train only the master.");
            EditorUtility.DisplayDialog("Freeze cars", $"{n} cars now drive with {Path.GetFileName(dst)} and will not learn.\n\nThe scene was saved.", "OK");
        }

        [MenuItem("Tools/City Traffic/Unfreeze Cars (train them again)")]
        public static void UnfreezeCars()
        {
            int n = SetAllCars(null, BehaviorType.Default);
            Debug.Log($"Unfroze {n} cars: no model, Default behaviour (the trainer will train them).");
        }

        static int SetAllCars(NNModel model, BehaviorType type)
        {
            int n = 0;
            foreach (var agent in Object.FindObjectsOfType<CarAgent>(true))
            {
                var bp = agent.GetComponent<BehaviorParameters>();
                Undo.RecordObject(bp, "Set car model");
                bp.Model = model;
                bp.BehaviorType = type;
                EditorUtility.SetDirty(bp);
                n++;
            }
            var scene = EditorSceneManager.GetActiveScene();
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            return n;
        }
    }
}
