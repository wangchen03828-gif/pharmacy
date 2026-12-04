using System.IO;
using UnityEngine;

/// <summary>
/// 除錯用：在編輯器裡按 Play 時，把 Console 的訊息同時寫到專案的 Logs/PharmacyDebug.log，
/// 方便直接查看整段流程（不用一張張截圖）。每次按 Play 會重新開始一份。打包後不會執行。
/// </summary>
public static class DebugLogToFile
{
#if UNITY_EDITOR
    static StreamWriter writer;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Start()
    {
        try
        {
            string dir = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Logs");
            Directory.CreateDirectory(dir);
            writer?.Dispose();
            writer = new StreamWriter(Path.Combine(dir, "PharmacyDebug.log"), false, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
            writer.WriteLine("=== Play " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===");
            Application.logMessageReceived -= OnLog;
            Application.logMessageReceived += OnLog;
            Application.quitting += () => { Application.logMessageReceived -= OnLog; writer?.Dispose(); writer = null; };
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[DebugLogToFile] 無法建立紀錄檔：" + e.Message);
        }
    }

    static void OnLog(string message, string stackTrace, LogType type)
    {
        if (writer == null) return;
        // 洗版的 SteamVR 警告不寫
        if (message.Contains("No Velocity Estimator")) return;
        writer.WriteLine("[" + Time.frameCount + "][" + type + "] " + message);
        if (type == LogType.Exception || type == LogType.Error)
            writer.WriteLine("    " + stackTrace.Replace("\n", "\n    "));
    }
#endif
}
