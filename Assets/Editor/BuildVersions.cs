using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.XR.Management;
using UnityEngine;
using UnityEngine.XR.Management;

/// <summary>
/// 選單「打包」：一鍵產生「要頭盔」與「免頭盔」兩種執行檔。
///  - 要頭盔：啟動時初始化 XR，直接進 VR。
///  - 免頭盔：不初始化 XR，並加上 NO_HMD 定義，SteamVR Player 會自動切到鍵盤滑鼠 (2D Fallback)。
/// 打包完成後會把 XR 設定與 NO_HMD 還原成打包前的狀態，不影響平常在編輯器裡測試（測試模式見「打包 > 測試模式」）。
/// 輸出位置：專案資料夾/Builds/要頭盔執行檔、Builds/免頭盔執行檔
/// </summary>
public static class BuildVersions
{
    // 執行檔與資料夾都用英文：SteamVR（OpenVR）在路徑含中文時常常初始化失敗，
    // 失敗後遊戲會退回假頭盔（左右分割畫面），頭盔也不會被喚醒。
    const string ExeName = "PharmacyVR.exe";
    const string VRFolder = "PharmacyVR_Headset";      // 要頭盔版
    const string NoHmdFolder = "PharmacyVR_NoHeadset"; // 免頭盔版

    [MenuItem("打包/要頭盔版 (VR)")]
    public static void BuildVR()
    {
        Build(VRFolder, useVR: true);
    }

    [MenuItem("打包/免頭盔版 (鍵盤滑鼠)")]
    public static void BuildNoHmd()
    {
        Build(NoHmdFolder, useVR: false);
    }

    [MenuItem("打包/兩個版本都打包")]
    public static void BuildBoth()
    {
        if (Build(VRFolder, useVR: true))
            Build(NoHmdFolder, useVR: false);
    }

    static bool Build(string folderName, bool useVR)
    {
        string[] scenes = EditorBuildSettings.scenes
            .Where(s => s.enabled)
            .Select(s => s.path)
            .ToArray();

        if (scenes.Length == 0)
        {
            Debug.LogError("[BuildVersions] Build Settings 裡沒有勾選任何場景。");
            return false;
        }

        var xrSettings = XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(BuildTargetGroup.Standalone);
        bool originalInit = xrSettings != null && xrSettings.InitManagerOnStart;
        // 編輯器若切在「免頭盔」測試模式，Player Settings 會留著 NO_HMD；打包要頭盔版時先拿掉，打包完再放回去
        bool originalNoHmd = TestModeMenu.HasNoHmdDefine();

        string outputDir = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Builds", folderName);

        List<XRLoader> originalLoaders = null;

        var options = new BuildPlayerOptions
        {
            scenes = scenes,
            locationPathName = Path.Combine(outputDir, ExeName),
            target = BuildTarget.StandaloneWindows64,
            targetGroup = BuildTargetGroup.Standalone,
            options = BuildOptions.None,
            extraScriptingDefines = useVR ? new string[0] : new[] { "NO_HMD" },
        };

        try
        {
            if (xrSettings != null)
            {
                xrSettings.InitManagerOnStart = useVR;
                EditorUtility.SetDirty(xrSettings);
            }
            if (useVR && originalNoHmd)
                TestModeMenu.SetNoHmdDefine(false);

            // 要頭盔版只留 OpenVR（SteamVR）。OpenXR、Mock HMD 若也勾著，SteamVR 一時沒接上時
            // 遊戲會改用它們啟動：Mock HMD 是假頭盔，畫面只會在電腦螢幕上分成左右眼，頭盔裡什麼都沒有。
            if (useVR && xrSettings != null && xrSettings.Manager != null)
            {
                originalLoaders = new List<XRLoader>(xrSettings.Manager.activeLoaders);
                foreach (var loader in originalLoaders)
                    if (loader != null && !loader.GetType().Name.Contains("OpenVR"))
                        xrSettings.Manager.TryRemoveLoader(loader);
                EditorUtility.SetDirty(xrSettings.Manager);
                Debug.Log("[BuildVersions] 要頭盔版使用的 XR：" +
                    string.Join(", ", xrSettings.Manager.activeLoaders.Select(l => l.name)));
            }

            BuildReport report = BuildPipeline.BuildPlayer(options);
            bool ok = report.summary.result == BuildResult.Succeeded;

            if (ok)
                Debug.Log($"[BuildVersions] {folderName} 打包完成：{outputDir}");
            else
                Debug.LogError($"[BuildVersions] {folderName} 打包失敗：{report.summary.result}");

            return ok;
        }
        finally
        {
            // 還原 NO_HMD 與 XR 設定，避免影響編輯器 Play 測試
            if (useVR && originalNoHmd)
                TestModeMenu.SetNoHmdDefine(true);
            if (originalLoaders != null && xrSettings != null && xrSettings.Manager != null)
            {
                xrSettings.Manager.TrySetLoaders(originalLoaders);
                EditorUtility.SetDirty(xrSettings.Manager);
            }
            if (xrSettings != null)
            {
                xrSettings.InitManagerOnStart = originalInit;
                EditorUtility.SetDirty(xrSettings);
                AssetDatabase.SaveAssets();
            }
        }
    }
}
