using System.IO;
using UnityEngine;

/// <summary>
/// 除錯用：把 Console 的訊息同時寫到檔案。編輯器：專案的 Logs/PharmacyDebug.log；打包後：PharmacyVR.exe 旁邊的 PharmacyVR_Log.txt。
/// 方便直接查看整段流程（不用一張張截圖）。每次啟動會重新開始一份。
/// </summary>
public static class DebugLogToFile
{
    static StreamWriter writer;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Start()
    {
        try
        {
#if UNITY_EDITOR
            string dir = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Logs");
#else
            // 打包後：寫在 PharmacyVR.exe 旁邊，方便直接把檔案傳回來看
            string dir = Directory.GetParent(Application.dataPath).FullName;
#endif
            Directory.CreateDirectory(dir);
            writer?.Dispose();
            writer = new StreamWriter(Path.Combine(dir, Application.isEditor ? "PharmacyDebug.log" : "PharmacyVR_Log.txt"), false, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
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
}
