using System.Collections;
using System.IO;
using UnityEngine;

namespace MapfV2
{
    /// <summary>
    /// Documentation images: with "-capture_map &lt;file.png&gt;" on the command line, the player runs as usual
    /// (use -mapf_eval with the map settings you want), waits until arena 0 has been running for
    /// -capture_after seconds of simulated time (default 1), renders it from straight above with an
    /// orthographic camera, writes the PNG and quits. Nothing changes when the flag is absent.
    ///   MAPFv2.exe -mapf_eval -map_type 5 -legacy_map 3 -num_robots 2 -eval_episodes 1 -eval_time_scale 1
    ///              -capture_map experiments\C1\maps\map3_sim.png
    /// </summary>
    public class MapCapture : MonoBehaviour
    {
        string outPath;
        float after = 1f;
        int size = 1024;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Init()
        {
            var args = System.Environment.GetCommandLineArgs();
            string path = null; float after = 1f; int size = 1024;
            for (int i = 0; i < args.Length - 1; i++)
            {
                var k = args[i].ToLowerInvariant();
                if (k == "-capture_map") path = args[i + 1];
                else if (k == "-capture_after") float.TryParse(args[i + 1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out after);
                else if (k == "-capture_size") int.TryParse(args[i + 1], out size);
            }
            if (string.IsNullOrEmpty(path)) return;
            var go = new GameObject("MapCapture");
            var c = go.AddComponent<MapCapture>();
            c.outPath = path; c.after = after; c.size = Mathf.Clamp(size, 256, 4096);
        }

        IEnumerator Start()
        {
            Arena arena = null;
            while (arena == null)
            {
                foreach (var a in FindObjectsOfType<Arena>()) if (a.arenaIndex == 0) arena = a;
                yield return null;
            }
            while (!(arena.Running && arena.Elapsed >= after)) yield return null;
            Time.timeScale = 0f; // freeze the scene for the picture

            var camGo = new GameObject("CaptureCamera");
            var cam = camGo.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = arena.ArenaSize * 0.5f * 1.02f;
            cam.aspect = 1f;
            cam.transform.position = arena.transform.position + Vector3.up * 40f;
            cam.transform.rotation = Quaternion.Euler(90f, 0f, 0f); // +z (map "up") at the top of the image
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.2f, 0.2f, 0.2f);
            cam.nearClipPlane = 1f; cam.farClipPlane = 80f;
            var rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            cam.targetTexture = rt;
            cam.Render();

            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(size, size, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            var full = Path.GetFullPath(outPath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllBytes(full, tex.EncodeToPNG());
            Debug.Log($"[MAPFv2] Captured arena 0 ({arena.Grid.W}x{arena.Grid.H} cells, {arena.ArenaSize:0.0} m) to {full}");
            Application.Quit(0);
        }
    }
}
