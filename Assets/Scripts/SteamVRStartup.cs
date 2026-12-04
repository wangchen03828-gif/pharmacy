using UnityEngine;
using UnityEngine.XR.Management;

/// <summary>
/// 要頭盔版（打包後）啟動時的兩件事，不用掛在場景上：
///  1. 喚醒 SteamVR：遊戲一開啟就檢查 SteamVR 有沒有在執行，沒有的話先幫忙啟動並等它起來，
///     再讓 Unity 初始化頭盔（Unity 只在啟動那一刻找一次頭盔，錯過就要重開）。
///  2. 沒連上頭盔時在電腦螢幕上直接顯示原因，不用去翻紀錄檔。
/// 免頭盔版（NO_HMD）與編輯器裡都不會執行。
/// </summary>
public static class SteamVRStartup
{
#if !UNITY_EDITOR && !NO_HMD
    const float WaitSeconds = 30f;

    // SubsystemRegistration 比 XR 初始化（AfterAssembliesLoaded）更早執行
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void EnsureSteamVRRunning()
    {
        try
        {
            if (IsSteamVRRunning())
            {
                Debug.Log("[SteamVR] 已在執行");
                return;
            }

            Debug.Log("[SteamVR] 沒有在執行，正在啟動 SteamVR…");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("steam://rungameid/250820")
            {
                UseShellExecute = true,
            });

            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (timer.Elapsed.TotalSeconds < WaitSeconds && !IsSteamVRRunning())
                System.Threading.Thread.Sleep(500);

            if (IsSteamVRRunning())
            {
                System.Threading.Thread.Sleep(5000);   // 給 SteamVR 一點時間接上頭盔
                Debug.Log("[SteamVR] 已啟動（等了 " + timer.Elapsed.TotalSeconds.ToString("0") + " 秒）");
            }
            else
            {
                Debug.LogWarning("[SteamVR] " + WaitSeconds + " 秒內沒有等到 SteamVR，請手動開啟 SteamVR 後重新開啟遊戲");
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[SteamVR] 無法自動啟動 SteamVR：" + e.Message);
        }
    }

    static bool IsSteamVRRunning()
    {
        try { return System.Diagnostics.Process.GetProcessesByName("vrserver").Length > 0; }
        catch { return false; }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void CheckHeadset()
    {
        var manager = XRGeneralSettings.Instance != null ? XRGeneralSettings.Instance.Manager : null;
        var loader = manager != null ? manager.activeLoader : null;
        string loaderName = loader != null ? loader.GetType().Name : "無";
        Debug.Log("[SteamVR] 目前使用的頭盔連線方式：" + loaderName);
        if (loader != null && loaderName.Contains("OpenVR"))
            return;

        var go = new GameObject("[頭盔連線提示]");
        Object.DontDestroyOnLoad(go);
        go.AddComponent<SteamVRHeadsetWarning>().loaderName = loaderName;
    }
#endif
}

#if !UNITY_EDITOR && !NO_HMD
/// <summary>沒連上頭盔時，在電腦螢幕下方顯示原因（由 SteamVRStartup 建立）。</summary>
public class SteamVRHeadsetWarning : MonoBehaviour
{
    public string loaderName;
    GUIStyle style;

    void OnGUI()
    {
        if (style == null)
        {
            style = new GUIStyle(GUI.skin.box) { fontSize = 22, alignment = TextAnchor.MiddleLeft, wordWrap = true };
            style.normal.textColor = Color.white;
            style.padding = new RectOffset(16, 16, 12, 12);
        }
        string msg = "沒有連上 SteamVR 頭盔（目前：" + loaderName + "）\n" +
                     "1. 先在頭盔裡用 VIVE Business Streaming 連上這台電腦\n" +
                     "2. 確認 SteamVR 視窗裡頭盔圖示已亮起\n" +
                     "3. 關掉這個程式再重新開啟\n" +
                     "（程式放的資料夾路徑請不要有中文，例如放在 C:\\PharmacyVR）";
        GUI.Box(new Rect(20, Screen.height - 220, Mathf.Min(Screen.width - 40, 900), 200), msg, style);
    }
}
#endif
