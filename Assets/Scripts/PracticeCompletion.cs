using System.Collections;
using System.Reflection;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// 練習完成紀錄（每個帳號各自記在資料庫），不用掛在場景上，自動啟用：
///  - 登入成功時 Login.cs 會把帳號存到 CurrentUser。
///  - 練習場景（有「提示語/藥局」）：走到最後一個提示（清潔手部）並打開洗手槽的水，或把最後一個提示關掉，
///    就算完成 → 跳出「練習完成！請脫下頭盔，並按下X離開此模式」，同時暫停場景裡其他腳本，
///    按 X（鍵盤 X、左手把 X 或螢幕左上角紅色 X）回到選擇模式畫面（換場景時恢復），並把紀錄（帳號、場景、分數、頭盔/免頭盔）寫進資料庫。
///    用 N / 右手側鍵跳到最後也算。
///  - 選擇模式畫面（Practice）：向資料庫查這個帳號做完過哪些練習，按鈕右邊顯示「已完成」。
///
/// 伺服器端：Server/unitymysql/SaveCompletion.php、GetCompletions.php，資料表 practice_records
/// （Server/database/practice_records.sql）。
/// 沒有登入（例如在編輯器直接開練習場景）時一樣會跳完成視窗，但不會寫進資料庫。
/// </summary>
public class PracticeCompletion : MonoBehaviour
{
    public static string CurrentUser;

    const string ServerUrl = "http://localhost/unitymysql/";
    const string MenuScene = "Practice";
    const string FinishMessage = "練習完成！\n請脫下頭盔，並按下X離開此模式";
    const string ExitScene = "Practice";   // 跟左上角「結束」一樣回到選擇模式

    // 選擇模式畫面的按鈕名稱 → 對應的練習場景
    static readonly string[,] ButtonToScene =
    {
        { "液體潑灑", "調配室液體(練習)" },
        { "固體潑灑", "調配室固體(練習)" },
    };

    GameObject lastPopup;
    GameObject finishPopup;
    bool lastSeen;
    bool done;
    bool saving;
    bool waitingForExit;
    string sceneName;
    SinkSwitch[] sinks;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Register()
    {
        SceneManager.sceneLoaded += (scene, mode) =>
        {
            // 上一個模式做完時暫停了遊戲，換到新場景（選擇模式／重新開始模式）一律恢復
            Time.timeScale = 1f;

            if (scene.name == MenuScene)
            {
                var loader = new GameObject("[PracticeCompletion]");
                loader.hideFlags = HideFlags.HideInHierarchy;
                loader.AddComponent<PracticeCompletion>().StartCoroutine(LoadLabels(scene));
                return;
            }

            Transform popups = FindPopupRoot(scene);
            if (popups == null || popups.childCount == 0)
                return;
            MoveExitButton(scene);
            AddMirrorLabel(scene);
            var go = new GameObject("[PracticeCompletion]");
            go.hideFlags = HideFlags.HideInHierarchy;
            var tracker = go.AddComponent<PracticeCompletion>();
            tracker.sceneName = scene.name;
            tracker.lastPopup = popups.GetChild(popups.childCount - 1).gameObject;
            tracker.CollectRemovalGuards(scene, popups);
            tracker.ApplyFlowFixes(popups);
            tracker.SetupTrace(popups);
        };
    }

    // ───────── 練習場景：偵測完成 ─────────

    // ───────── 卸除用的裝備（鏡子下面那組手套等）：還沒到卸除步驟前一律藏著 ─────────

    class RemovalGuard
    {
        public GameObject target;
        public readonly System.Collections.Generic.List<GameObject> stepPopups = new System.Collections.Generic.List<GameObject>();
        public readonly System.Collections.Generic.List<GameObject> wornObjects = new System.Collections.Generic.List<GameObject>();
        public bool released;
        public bool warned;
        public bool wornHidden;
    }
    readonly System.Collections.Generic.List<RemovalGuard> removalGuards = new System.Collections.Generic.List<RemovalGuard>();

    /// <summary>
    /// 卸除步驟要丟進垃圾桶的裝備（ShowOnTouch 的 targetObject，例如鏡子下面那組手套），
    /// 原本應該等到對應的「卸除…」提示出現、碰身體時才出現。
    /// 原作者有一個 ShowOnTouch 設錯（條件是「拿潑灑箱＋請求支援」，卻會叫出乳膠手套），會讓手套提早出現；
    /// 這裡在對應的卸除提示出現之前，把這些裝備一律收起來，到了卸除步驟再交給原本的腳本。
    /// </summary>
    void CollectRemovalGuards(Scene scene, Transform popups)
    {
        var byTarget = new System.Collections.Generic.Dictionary<GameObject, RemovalGuard>();
        System.Func<GameObject, RemovalGuard> GuardFor = target =>
        {
            RemovalGuard found;
            if (!byTarget.TryGetValue(target, out found))
            {
                found = new RemovalGuard { target = target };
                byTarget.Add(target, found);
                removalGuards.Add(found);
            }
            return found;
        };

        // 1) 從垃圾桶找：卸除步驟要丟進垃圾桶的物件（脫下來的那一份），它身上的 WearableItem 指向鏡子裡人形模型身上的那件。
        //    （不靠 ShowOnTouch：那個腳本掛在玩家的手上，頭盔版的玩家物件可能不在這個場景裡，會找不到。）
        foreach (var bin in FindObjectsOfType<TrashBinCollision>(true))
        {
            var target = bin.collisionObject;
            if (target == null || bin.appear == null || target.activeSelf)
                continue;
            if (target.transform.IsChildOf(bin.transform) || bin.transform.IsChildOf(target.transform))
                continue;   // 垃圾桶自己
            var wearables = new System.Collections.Generic.List<MonoBehaviour>();
            foreach (var mb in target.GetComponentsInChildren<MonoBehaviour>(true))
            {
                string typeName = mb.GetType().Name;
                if (typeName == "WearableItem" || typeName == "gogglesWearableItem")
                    wearables.Add(mb);
            }
            if (wearables.Count == 0)
                continue;   // 夾鏈袋之類，不是脫下來的裝備

            var guard = GuardFor(target);
            // 這一步的提示 = 丟進垃圾桶後出現的提示（appear）的前一個
            int appearIndex = bin.appear.transform.GetSiblingIndex();
            if (bin.appear.transform.parent == popups && appearIndex > 0)
                guard.stepPopups.Add(popups.GetChild(appearIndex - 1).gameObject);

            foreach (var mb in wearables)
            {
                var field = mb.GetType().GetField("correspondingWornObject");
                var worn = field != null ? field.GetValue(mb) as GameObject : null;
                if (worn != null && !guard.wornObjects.Contains(worn))
                    guard.wornObjects.Add(worn);
                // 原作者在「脫下來的那一份」身上也掛了 WearableItem，拿在手上靠近身體就會被當成「又穿回去」，直接移除
                Destroy(mb);
            }
        }

        // 2) ShowOnTouch（若找得到）：補上鏡子對應的裝備；設錯的觸發（不是卸除步驟卻會叫出卸除物件）直接移除
        foreach (var show in FindObjectsOfType<ShowOnTouch>(true))
        {
            if (show.targetObject == null || show.prerequisiteObjectB == null)
                continue;
            if (!show.prerequisiteObjectB.name.Contains("卸除"))
            {
                Destroy(show);   // 只關掉 enabled 擋不住 OnTriggerEnter，所以用 Destroy
                continue;
            }
            RemovalGuard guard;
            if (!byTarget.TryGetValue(show.targetObject, out guard))
                continue;
            if (!guard.stepPopups.Contains(show.prerequisiteObjectB))
                guard.stepPopups.Add(show.prerequisiteObjectB);
            if (show.prerequisiteObjectA != null && !guard.wornObjects.Contains(show.prerequisiteObjectA))
                guard.wornObjects.Add(show.prerequisiteObjectA);
        }
    }

    // ───────── 除錯追蹤：卸除裝備與鏡子人形模型身上的裝備，什麼時候被打開／關掉 ─────────

    readonly System.Collections.Generic.Dictionary<GameObject, bool> traced = new System.Collections.Generic.Dictionary<GameObject, bool>();
    Transform popupRoot;

    void SetupTrace(Transform popups)
    {
        popupRoot = popups;
        foreach (var g in removalGuards)
        {
            if (g.target != null) traced[g.target] = g.target.activeSelf;
            foreach (var w in g.wornObjects)
                if (w != null) traced[w] = w.activeSelf;
        }
        foreach (var g in removalGuards)
            Debug.Log("[追蹤] 卸除物件 " + g.target.name + " → 鏡子裡的 " +
                string.Join("、", g.wornObjects.ConvertAll(w => w != null ? w.name : "null")) +
                "（步驟：" + string.Join("、", g.stepPopups.ConvertAll(p => p != null ? p.name : "null")) + "）");
    }

    string CurrentPopupName()
    {
        if (popupRoot == null) return "-";
        for (int i = popupRoot.childCount - 1; i >= 0; i--)
            if (popupRoot.GetChild(i).gameObject.activeSelf) return popupRoot.GetChild(i).name;
        return "（沒有提示）";
    }

    void TraceChanges()
    {
        if (traced.Count == 0) return;
        var keys = new System.Collections.Generic.List<GameObject>(traced.Keys);
        foreach (var go in keys)
        {
            if (go == null) continue;
            bool now = go.activeSelf;
            if (now == traced[go]) continue;
            traced[go] = now;
            Debug.Log("[追蹤] " + go.name + (now ? " 出現" : " 消失") + "（目前提示：" + CurrentPopupName() + "）");
        }
    }

    void GuardRemovalItems()
    {
        foreach (var g in removalGuards)
        {
            if (g.target == null)
                continue;
            if (g.released)
            {
                // 脫下來的裝備（手上那份）丟進垃圾桶後，鏡子裡人形模型身上的那件也要跟著脫掉
                // 手上出現「脫下來的那一份」就代表已經脫掉了：鏡子裡人形模型身上的那件立刻跟著消失
                if (g.target.activeSelf && !g.wornHidden)
                {
                    Debug.Log("[追蹤] 脫下 " + g.target.name + "，鏡子同步隱藏");
                    g.wornHidden = true;
                    foreach (var worn in g.wornObjects)
                        if (worn != null) worn.SetActive(false);
                }
                continue;
            }
            foreach (var popup in g.stepPopups)
                if (popup != null && popup.activeSelf) { g.released = true; break; }
            if (g.released || !g.target.activeSelf)
                continue;
            g.target.SetActive(false);
            if (!g.warned)
            {
                g.warned = true;
                Debug.LogWarning("[卸除裝備] " + g.target.name + " 在卸除步驟之前就被叫出來了，先收起來。");
            }
        }
    }

    // ───────── 提示文字：穿戴、脫除、需要雙手或倒水的動作，一律改成用 N／右手側鍵完成 ─────────

    // 文字來源：提示文字清單.txt（使用者編修版）。液體、固體各一份，同名提示可以有不同文字。
    static readonly System.Collections.Generic.Dictionary<string, string> LiquidPopupTexts =
        new System.Collections.Generic.Dictionary<string, string>
    {
        { "拿潑灑箱 (1)", "地面發生潑灑，請取得潑灑緊急處理箱並放置於藥櫃。" },
        { "請求支援", "請求支援:\n通知備藥區藥師內部發生潑灑，並請求協助通知環管科。" },
        { "通知環管人員", "聯絡環管人員(分機1179)前往潑灑區協助最後清理。" },
        { "抓取蓋子 (1)", "食指點擊抓取蓋子即可打開潑灑箱。" },
        { "警示牌 (1)", "警示與隔離:\n從潑灑箱中拿警示牌，擺置門前觸發點。" },
        { "拿出封鎖線 (1)", "警世與隔離:從潑灑箱中拿取黃色警示帶，並觸碰牆上觸發點，標示潑灑範圍。" },
        { "穿戴防護用品", "請依照以下順序穿戴防護用品:\nN95口罩、紙帽、內層6號滅菌手術手套，並找到鏡子檢查是否穿戴正確。" },
        { "取得口罩", "首先從潑灑箱取得口罩盒\n使用N或是右手把側鍵進行穿戴" },
        { "口罩穿戴細節", "(1)確認口罩無破損\n(2)戴上N95口罩\n(3)輕壓鼻樑片\n(4)檢查是否與臉部密合\n對著鏡子確認完成後，使用N或是右手把側鍵進行下一步" },
        { "拿帽套", "下一步:夾鏈袋內拿帽套\n使用N或是右手把側鍵進行穿戴" },
        { "帽套穿戴細節", "確認毛髮無外漏\n對著鏡子確認完成後，使用N或是右手把側鍵進行下一步" },
        { "拿六號滅菌手套", "從潑灑箱取得6號滅菌手套\n使用N或是右手把側鍵進行穿戴" },
        { "穿戴六號滅菌手套細節", "過程須避免碰觸到無菌物品以外的東西而污染\n對著鏡子確認完成後，使用N或是右手把側鍵進行下一步" },
        { "拿隔離衣", "下一步:至潑灑箱拿拋棄式防水隔離衣\n使用N或是右手把側鍵進行穿戴" },
        { "防護衣穿戴細節", "(1)確認已穿上隔離衣\n(2)檢查隔離衣是否覆蓋至小腿\n(3)檢查是否綁緊頸部和手腕\n對著鏡子確認完成後，使用N或是右手把側鍵進行下一步" },
        { "拿七號滅菌手套", "從潑灑箱取得7號滅菌手套\n使用N或是右手把側鍵進行穿戴" },
        { "穿戴七號滅菌手套細節", "過程須避免碰觸到無菌物品以外的東西而污染\n對著鏡子確認完成後，使用N或是右手把側鍵進行下一步" },
        { "穿戴護目鏡", "從潑灑箱取得護目鏡\n使用N或是右手把側鍵進行穿戴" },
        { "穿戴護目鏡細節", "(1)確認已戴上護目鏡\n(2)檢查護目鏡是否完整覆蓋眼睛\n對著鏡子確認完成後，使用N或是右手把側鍵進行下一步" },
        { "拿鞋套", "下一步:再次至夾鏈袋內拿取鞋套\n使用N或是右手把側鍵進行穿戴" },
        { "鞋套穿戴細節", "確認已包裹好腳部\n對著鏡子確認完成後，使用N或是右手把側鍵進行下一步" },
        { "處理潑灑藥品", "處理潑灑液體藥品:\n至潑灑箱內拿取吸附墊，放到潑灑藥物上吸附" },
        { "吸附墊吸附", "處理潑灑液體藥品:\n吸附墊會向內旋轉收緊，之後變成團狀\n使用N或是右手把側鍵進行該動作" },
        { "吸附墊取出夾鏈袋", "丟棄吸附墊:\n從潑灑箱拿10號夾鏈袋，取出單個夾鏈袋\n使用N或是右手把側鍵進行該動作" },
        { "丟棄吸附墊", "丟棄吸附墊:\n將吸附墊與夾鏈袋碰撞，垃圾會進到夾鏈袋裡面\n使用N或是右手把側鍵進行該動作" },
        { "丟棄吸附墊到垃圾桶", "丟棄吸附墊:\n將夾鏈袋丟進生物廢棄垃圾桶\n使用N或是右手把側鍵進行下一步" },
        { "拿礦泉水", "清水清潔:\n從潑灑箱拿取礦泉水\n或使用N或是右手把側鍵將水倒在潑灑區域" },
        { "礦泉水的擦手紙 (1)", "清水清潔:\n拿取整盒擦手紙，取出數張\n使用N或是右手把側鍵進行該動作" },
        { "擦手紙覆蓋礦泉水 (1)", "清水清潔:\n將擦手紙放到潑灑區域，吸附水和藥物\n使用N或是右手把側鍵進行該動作" },
        { "礦泉水的擦手紙吸附 (1)", "清水清潔:\n擦手紙會向內旋轉收緊，之後變成團狀\n使用N或是右手把側鍵進行該動作" },
        { "礦泉水的擦手紙取出夾鏈袋", "丟棄擦手紙:\n拿取10號夾鏈袋，取出單個夾鏈袋\n使用N或是右手把側鍵進行該動作" },
        { "丟棄礦泉水的擦手紙 (1)", "丟棄擦手紙:\n將擦手紙與夾鏈袋碰撞，垃圾會進到夾鏈袋裡面\n使用N或是右手把側鍵進行該動作" },
        { "丟棄礦泉水的擦手紙到垃圾桶", "丟棄擦手紙:\n將夾鏈袋丟進生物廢棄垃圾桶" },
        { "重複動作礦泉水 (1)", "清水清潔:\n實際情況需重複擦拭至少兩次\n使用N或是右手把側鍵進行下一步" },
        { "拿空罐子 (1)", "漂白水清潔:\n至潑灑箱取得空罐子，打開罐子瓶蓋\n使用N或是右手把側鍵進行該動作" },
        { "拿漂白水 (1)", "漂白水清潔:\n拿取漂白水，打開瓶蓋並倒入空罐子內\n使用N或是右手把側鍵進行該動作" },
        { "拿礦泉水到空罐 (1)", "漂白水清潔:\n拿取礦泉水，倒入些許至罐子內\n使用N或是右手把側鍵進行該動作" },
        { "雙手觸碰關起瓶蓋 (1)", "漂白水清潔:\n蓋上罐子瓶蓋，上下搖晃使其混合均勻\n使用N或是右手把側鍵進行該動作" },
        { "打開瓶蓋 (1)", "漂白水清潔:\n再次打開瓶蓋，將罐內液體倒入潑灑區域\n使用N或是右手把側鍵進行該動作" },
        { "漂白水的擦手紙 (1)", "漂白水清潔:\n拿取整盒擦手紙，取出數張\n使用N或是右手把側鍵進行該動作" },
        { "擦手紙覆蓋漂白水 (1)", "漂白水清潔:\n將擦手紙放到潑灑區域，吸附稀釋漂白水\n使用N或是右手把側鍵進行該動作" },
        { "漂白水的擦手紙吸附 (1)", "漂白水清潔:\n擦手紙會向內旋轉收緊，之後變成團狀\n使用N或是右手把側鍵進行該動作" },
        { "漂白水的擦手紙取出夾鏈袋", "丟棄擦手紙:\n拿取10號夾鏈袋，取出單個夾鏈袋\n使用N或是右手把側鍵進行該動作" },
        { "丟漂白水的擦手紙 (1)", "丟棄擦手紙:\n將擦手紙與夾鏈袋碰撞，垃圾會進到夾鏈袋裡面\n使用N或是右手把側鍵進行該動作" },
        { "丟棄漂白水的擦手紙到垃圾桶", "丟棄擦手紙:\n將夾鏈袋丟進生物廢棄垃圾桶\n使用N或是右手把側鍵進行下一步" },
        { "重複動作漂白水 (1)", "漂白水清潔:\n實際情況需重複擦拭至少兩次\n使用N或是右手把側鍵進行下一步" },
        { "卸除防護裝備 (1)", "卸除個人防護裝備:\nN95口罩、紙帽、拋棄式隔離衣、滅菌手套、鞋套\n使用N或是右手把側鍵進行下一步" },
        { "卸除外層滅菌手套", "卸除個人防護裝備:\n脫掉外層滅菌手術手套，放入基因毒性廢棄桶內\n使用N或是右手把側鍵進行卸除" },
        { "卸除隔離衣", "卸除個人防護裝備:\n脫掉拋棄式防水隔離衣，放入基因毒性廢棄桶內\n使用N或是右手把側鍵進行卸除" },
        { "卸除內層滅菌手套", "卸除個人防護裝備:\n脫掉內層滅菌手術手套，放入基因毒性廢棄桶內\n使用N或是右手把側鍵進行卸除" },
        { "卸除乳膠檢診手套", "卸除個人防護裝備:\n從和帽套、鞋套一樣的袋子取出乳膠檢診手套\n使用N或是右手把側鍵進行穿戴，並對著鏡子檢查" },
        { "卸除護目鏡", "卸除個人防護裝備:\n脫掉護目鏡，放入基因毒性廢棄桶內\n使用N或是右手把側鍵進行卸除" },
        { "卸除紙帽", "卸除個人防護裝備:\n脫掉紙帽，放入基因毒性廢棄桶內\n使用N或是右手把側鍵進行卸除" },
        { "卸除乳膠檢診手套在戴上", "卸除個人防護裝備:\n脫掉乳膠檢診手套放入基因毒性廢棄桶內，再戴上另一雙\n使用N或是右手把側鍵進行該動作" },
        { "卸除口罩", "卸除個人防護裝備:\n脫掉N95口罩，放入基因毒性廢棄桶內\n使用N或是右手把側鍵進行卸除" },
        { "卸除乳膠檢診手套在戴上 (1)", "卸除個人防護裝備:\n脫掉乳膠檢診手套放入基因毒性廢棄桶內，再戴上另一雙\n使用N或是右手把側鍵進行該動作" },
        { "卸除鞋套", "卸除個人防護裝備:\n脫掉鞋套，放入基因毒性廢棄桶內\n使用N或是右手把側鍵進行卸除" },
        { "清潔手部", "洗手再清潔:\n走到洗手槽，觸碰水龍頭開關即可洗手\n或使用N或是右手把側鍵完成洗手" },
    };

    static readonly System.Collections.Generic.Dictionary<string, string> SolidPopupTexts =
        new System.Collections.Generic.Dictionary<string, string>
    {
        { "拿潑灑箱 (1)", "地面發生潑灑，請取得潑灑緊急處理箱並放置於藥櫃。" },
        { "請求支援", "請求支援:\n通知備藥區藥師內部發生潑灑，並請求協助通知環管科。" },
        { "通知環管人員", "聯絡環管人員(分機1179)前往潑灑區協助最後清理。" },
        { "抓取蓋子 (1)", "食指點擊抓取蓋子即可打開潑灑箱。" },
        { "警示牌 (1)", "警示與隔離:\n從潑灑箱中拿警示牌，擺置門前觸發點。" },
        { "拿出封鎖線 (1)", "警世與隔離:從潑灑箱中拿取黃色警示帶，並觸碰牆上觸發點，標示潑灑範圍。" },
        { "穿戴防護用品", "請依照以下順序穿戴防護用品:\nN95口罩、紙帽、內層6號滅菌手術手套，並找到鏡子檢查是否穿戴正確。" },
        { "取得口罩", "首先從潑灑箱取得口罩盒\n使用N或是右手把側鍵進行穿戴" },
        { "口罩穿戴細節", "(1)確認口罩無破損\n(2)戴上N95口罩\n(3)輕壓鼻樑片\n(4)檢查是否與臉部密合\n對著鏡子確認完成後，使用N或是右手把側鍵進行下一步" },
        { "拿帽套", "下一步:夾鏈袋內拿帽套\n使用N或是右手把側鍵進行穿戴" },
        { "帽套穿戴細節", "確認毛髮無外漏\n對著鏡子確認完成後，使用N或是右手把側鍵進行下一步" },
        { "拿六號滅菌手套", "從潑灑箱取得6號滅菌手套\n使用N或是右手把側鍵進行穿戴" },
        { "穿戴六號滅菌手套細節", "過程須避免碰觸到無菌物品以外的東西而污染\n對著鏡子確認完成後，使用N或是右手把側鍵進行下一步" },
        { "拿隔離衣", "下一步:至潑灑箱拿拋棄式防水隔離衣\n使用N或是右手把側鍵進行穿戴" },
        { "防護衣穿戴細節", "(1)確認已穿上隔離衣\n(2)檢查隔離衣是否覆蓋至小腿\n(3)檢查是否綁緊頸部和手腕\n對著鏡子確認完成後，使用N或是右手把側鍵進行下一步" },
        { "拿七號滅菌手套", "從潑灑箱取得7號滅菌手套\n使用N或是右手把側鍵進行穿戴" },
        { "穿戴七號滅菌手套細節", "過程須避免碰觸到無菌物品以外的東西而污染\n對著鏡子確認完成後，使用N或是右手把側鍵進行下一步" },
        { "穿戴護目鏡", "從潑灑箱取得護目鏡\n使用N或是右手把側鍵進行穿戴" },
        { "穿戴護目鏡細節", "(1)確認已戴上護目鏡\n(2)檢查護目鏡是否完整覆蓋眼睛\n對著鏡子確認完成後，使用N或是右手把側鍵進行下一步" },
        { "拿鞋套", "下一步:再次至夾鏈袋內拿取鞋套\n使用N或是右手把側鍵進行穿戴" },
        { "鞋套穿戴細節", "確認已包裹好腳部\n對著鏡子確認完成後，使用N或是右手把側鍵進行下一步" },
        { "拿畚箕", "處理潑灑固體藥品:\n到潑灑箱拿取小刷子、畚箕，掃起玻璃碎片\n使用N或是右手把側鍵進行該動作" },
        { "拿硬閉塑膠容器", "處理潑灑固體藥品:\n至潑灑箱拿取塑膠容器，打開瓶蓋\n使用N或是右手把側鍵進行該動作" },
        { "丟進塑膠容器", "處理潑灑固體藥品:\n將畚箕裡的碎片倒入塑膠容器，再蓋上瓶蓋\n使用N或是右手把側鍵進行該動作" },
        { "拿礦泉水", "清水清潔:\n從潑灑箱拿取礦泉水\n使用N或是右手把側鍵將水倒在潑灑區域" },
        { "礦泉水的擦手紙 (1)", "清水清潔:\n拿取整盒擦手紙，取出數張\n使用N或是右手把側鍵進行該動作" },
        { "擦手紙覆蓋礦泉水 (1)", "清水清潔:\n將擦手紙放到潑灑區域，吸附水和藥物\n使用N或是右手把側鍵進行該動作" },
        { "礦泉水的擦手紙吸附 (1)", "清水清潔:\n擦手紙會向內旋轉收緊，之後變成團狀\n使用N或是右手把側鍵進行該動作" },
        { "礦泉水的擦手紙取出夾鏈袋", "丟棄擦手紙:\n拿取10號夾鏈袋，取出單個夾鏈袋\n使用N或是右手把側鍵進行該動作" },
        { "丟棄礦泉水的擦手紙 (1)", "丟棄擦手紙:\n將擦手紙與夾鏈袋碰撞，垃圾會進到夾鏈袋裡面\n或使用N或是右手把側鍵進行該動作" },
        { "丟棄礦泉水的擦手紙到垃圾桶", "丟棄擦手紙:\n將夾鏈袋丟進生物廢棄垃圾桶\n或使用N或是右手把側鍵進行下一步" },
        { "重複動作礦泉水 (1)", "清水清潔:\n實際情況需重複擦拭至少兩次" },
        { "拿空罐子 (1)", "漂白水清潔:\n至潑灑箱取得空罐子，打開罐子瓶蓋\n使用N或是右手把側鍵進行該動作" },
        { "拿漂白水 (1)", "漂白水清潔:\n拿取漂白水，打開瓶蓋並倒入空罐子內\n使用N或是右手把側鍵進行該動作" },
        { "拿礦泉水到空罐 (1)", "漂白水清潔:\n拿取礦泉水，倒入些許至罐子內\n使用N或是右手把側鍵進行該動作" },
        { "雙手觸碰關起瓶蓋 (1)", "漂白水清潔:\n蓋上罐子瓶蓋，上下搖晃使其混合均勻\n使用N或是右手把側鍵進行該動作" },
        { "打開瓶蓋 (1)", "漂白水清潔:\n再次打開瓶蓋，將罐內液體倒入潑灑區域\n使用N或是右手把側鍵進行該動作" },
        { "漂白水的擦手紙 (1)", "漂白水清潔:\n拿取整盒擦手紙，取出數張\n使用N或是右手把側鍵進行該動作" },
        { "擦手紙覆蓋漂白水 (1)", "漂白水清潔:\n將擦手紙放到潑灑區域，吸附稀釋漂白水\n使用N或是右手把側鍵進行該動作" },
        { "漂白水的擦手紙吸附 (1)", "漂白水清潔:\n擦手紙會向內旋轉收緊，之後變成團狀\n使用N或是右手把側鍵進行該動作" },
        { "漂白水的擦手紙取出夾鏈袋", "丟棄擦手紙:\n拿取10號夾鏈袋，取出單個夾鏈袋\n使用N或是右手把側鍵進行該動作" },
        { "丟漂白水的擦手紙 (1)", "丟棄擦手紙:\n將擦手紙與夾鏈袋碰撞，垃圾會進到夾鏈袋裡面\n使用N或是右手把側鍵進行該動作" },
        { "丟棄漂白水的擦手紙到垃圾桶", "丟棄擦手紙:\n將夾鏈袋丟進生物廢棄垃圾桶\n使用N或是右手把側鍵進行下一步" },
        { "重複動作漂白水 (1)", "漂白水清潔:\n實際情況需重複擦拭至少兩次\n使用N或是右手把側鍵進行下一步" },
        { "卸除防護裝備 (1)", "卸除個人防護裝備:\nN95口罩、紙帽、拋棄式隔離衣、滅菌手套、鞋套\n使用N或是右手把側鍵進行下一步" },
        { "卸除外層滅菌手套", "卸除個人防護裝備:\n脫掉外層滅菌手術手套，放入基因毒性廢棄桶內\n使用N或是右手把側鍵進行卸除" },
        { "卸除隔離衣", "卸除個人防護裝備:\n脫掉拋棄式防水隔離衣，放入基因毒性廢棄桶內\n使用N或是右手把側鍵進行卸除" },
        { "卸除內層滅菌手套", "卸除個人防護裝備:\n脫掉內層滅菌手術手套，放入基因毒性廢棄桶內\n使用N或是右手把側鍵進行卸除" },
        { "卸除乳膠檢診手套", "卸除個人防護裝備:\n從和帽套、鞋套一樣的袋子取出乳膠檢診手套\n使用N或是右手把側鍵進行穿戴，並對著鏡子檢查" },
        { "卸除護目鏡", "卸除個人防護裝備:\n脫掉護目鏡，放入基因毒性廢棄桶內\n使用N或是右手把側鍵進行卸除" },
        { "卸除紙帽", "卸除個人防護裝備:\n脫掉紙帽，放入基因毒性廢棄桶內\n使用N或是右手把側鍵進行卸除" },
        { "卸除乳膠檢診手套在戴上", "卸除個人防護裝備:\n脫掉乳膠檢診手套放入基因毒性廢棄桶內，再戴上另一雙\n使用N或是右手把側鍵進行該動作" },
        { "卸除口罩", "卸除個人防護裝備:\n脫掉N95口罩，放入基因毒性廢棄桶內\n使用N或是右手把側鍵進行卸除" },
        { "卸除乳膠檢診手套在戴上 (1)", "卸除個人防護裝備:\n脫掉乳膠檢診手套放入基因毒性廢棄桶內，再戴上另一雙\n使用N或是右手把側鍵進行該動作" },
        { "卸除鞋套", "卸除個人防護裝備:\n脫掉鞋套，放入基因毒性廢棄桶內\n使用N或是右手把側鍵進行卸除" },
        { "清潔手部", "洗手再清潔:\n走到洗手槽，觸碰水龍頭開關即可洗手\n或使用N或是右手把側鍵完成洗手" },
    };

    static void ApplyPopupTexts(Transform popups)
    {
        var texts = popups.gameObject.scene.name.Contains("固體") ? SolidPopupTexts : LiquidPopupTexts;
        foreach (Transform popup in popups)
        {
            string newText;
            if (!texts.TryGetValue(popup.name, out newText))
                continue;
            Text main = null;
            foreach (var t in popup.GetComponentsInChildren<Text>(true))
                if (main == null || t.text.Length > main.text.Length) main = t;
            if (main == null)
                continue;
            main.text = newText;
            // 字變多時自動縮小，避免超出提示框
            main.resizeTextForBestFit = true;
            main.resizeTextMaxSize = main.fontSize;
            main.resizeTextMinSize = Mathf.Max(8, main.fontSize / 2);
        }
    }

    // ───────── 液體潑灑：吸附墊那幾步的修正 ─────────

    // 液體潑灑第 22–26 步的提示框，原作者擺在另一邊的調配室，但潑灑、吸附墊、夾鏈袋、垃圾桶其實都在藥局這一側的潑灑箱旁。
    static readonly string[] MisplacedPopups = { "處理潑灑藥品", "吸附墊吸附", "吸附墊取出夾鏈袋", "丟棄吸附墊", "丟棄吸附墊到垃圾桶" };
    const string PopupNearBox = "鞋套穿戴細節";   // 穿戴步驟的提示框就在潑灑箱旁邊

    GameObject absorbPopup;          // 「吸附墊吸附」：原作者沒有任何腳本會叫出它
    GameObject[] spillObjects;
    bool absorbPopupShown;

    void ApplyFlowFixes(Transform popups)
    {
        ApplyPopupTexts(popups);
        foreach (var bin in FindObjectsOfType<TrashBinCollision>(true))
            if (bin.gameObject.scene == popups.gameObject.scene)
                TrashBinDropZone.AddTo(bin);

        Transform reference = popups.Find(PopupNearBox);
        foreach (var name in MisplacedPopups)
        {
            Transform popup = popups.Find(name);
            if (popup == null || reference == null)
                continue;
            popup.SetPositionAndRotation(reference.position, reference.rotation);
        }

        Transform absorb = popups.Find("吸附墊吸附");
        if (absorb != null)
        {
            absorbPopup = absorb.gameObject;
            try { spillObjects = GameObject.FindGameObjectsWithTag("SpillObject"); }
            catch (UnityException) { spillObjects = new GameObject[0]; }
        }
    }

    /// <summary>吸附墊碰到潑灑藥物（潑灑物件被收起來）之後，叫出「吸附墊吸附」提示，告訴學員接下來要碰吸附墊。</summary>
    void WatchAbsorbStep()
    {
        if (absorbPopup == null || absorbPopupShown || spillObjects == null || spillObjects.Length == 0)
            return;
        foreach (var spill in spillObjects)
            if (spill != null && spill.activeSelf)
                return;
        absorbPopupShown = true;
        if (!absorbPopup.activeSelf)
            absorbPopup.SetActive(true);
    }

    void Update()
    {
        GuardRemovalItems();
        TraceChanges();
        WatchAbsorbStep();

        if (waitingForExit)
        {
            KeepOnlyFinishPopup();
            if (ExitPressed())
            {
                waitingForExit = false;
                StartCoroutine(Exit());
            }
            return;
        }

        if (lastPopup == null || done)
            return;

        if (lastPopup.activeInHierarchy)
        {
            lastSeen = true;
            if (SinkWaterOn())
                Finish();
        }
        else if (lastSeen)
        {
            // 最後一個提示出現過、現在被關掉了
            Finish();
        }
    }

    void Finish()
    {
        done = true;
        Debug.Log("[完成紀錄] " + sceneName + " 完成");
        StartCoroutine(ShowFinishPopup());
        StartCoroutine(Save());
    }

    /// <summary>完成後畫面上只留「練習完成」這個提示，其他提示（不管誰叫出來的）一律收掉。</summary>
    void KeepOnlyFinishPopup()
    {
        if (finishPopup == null || finishPopup.transform.parent == null)
            return;
        foreach (Transform sibling in finishPopup.transform.parent)
            if (sibling.gameObject != finishPopup && sibling.gameObject.activeSelf)
                sibling.gameObject.SetActive(false);
        if (!finishPopup.activeSelf)
            finishPopup.SetActive(true);
    }

    /// <summary>X 鍵：鍵盤 X 或左手把 X。螢幕左上角的紅色 X 也可以退出（那顆是原本的 SceneSwitcher）。</summary>
    static bool ExitPressed()
    {
        if (Input.GetKeyDown(KeyCode.X))
            return true;
        return VRInput.Ready && Valve.VR.SteamVR_Actions.default_XButtonaction.GetStateDown(Valve.VR.SteamVR_Input_Sources.Any);
    }

    IEnumerator Exit()
    {
        // 等資料庫寫完再換場景，最多等 3 秒
        float t = 0f;
        while (saving && t < 3f) { t += Time.unscaledDeltaTime; yield return null; }
        SceneManager.LoadScene(ExitScene);
    }

    bool SinkWaterOn()
    {
        if (sinks == null)
            sinks = FindObjectsOfType<SinkSwitch>(true);
        foreach (var sink in sinks)
            if (sink.waterObject != null && sink.waterObject.activeInHierarchy)
                return true;
        return false;
    }

    /// <summary>複製最後一個提示當作「完成」視窗，外觀一樣。</summary>
    IEnumerator ShowFinishPopup()
    {
        // 等一下再跳，避免關掉上一個提示的那次 X 也把完成視窗一起關掉
        yield return new WaitForSecondsRealtime(0.4f);

        var popup = Instantiate(lastPopup, lastPopup.transform.parent);
        popup.name = "練習完成";
        var once = popup.GetComponent<PopupOnce>();
        if (once != null) DestroyImmediate(once);   // 不受「只出現一次」影響
        popup.SetActive(false);

        // 完成視窗按 X 是退出此模式，不是關掉視窗，所以拿掉 closewindow
        foreach (var mb in popup.GetComponentsInChildren<MonoBehaviour>(true))
            if (mb.GetType().Name == "closewindow")
                DestroyImmediate(mb);

        Text message = null;
        foreach (var t in popup.GetComponentsInChildren<Text>(true))
            if (message == null || t.name == "message") message = t;
        if (message != null)
            message.text = FinishMessage;

        // 其他提示先收起來，只留完成視窗
        foreach (Transform sibling in lastPopup.transform.parent)
            if (sibling.gameObject != popup && sibling.gameObject.activeSelf && sibling.GetComponent<PopupOnce>() != null)
                sibling.gameObject.SetActive(false);

        popup.transform.SetPositionAndRotation(lastPopup.transform.position, lastPopup.transform.rotation);
        finishPopup = popup;
        popup.SetActive(true);
        waitingForExit = true;
        PauseEverythingElse();
    }

    /// <summary>
    /// 做完之後把場景裡其他的腳本都暫停，只留下「按 X 離開」需要的：
    /// 這個腳本、左上角紅色 X（SceneSwitcher）、UI 與 SteamVR 本身（頭盔追蹤不能停，不然會暈）。
    /// 另外把時間暫停（timeScale = 0），物理碰撞也不會再觸發其他腳本。
    /// 離開此模式（換場景）時會自動恢復，見 Register。
    /// </summary>
    void PauseEverythingElse()
    {
        var scene = gameObject.scene;
        int count = 0;
        foreach (var mb in FindObjectsOfType<MonoBehaviour>())
        {
            if (mb == null || mb == this || mb.gameObject.scene != scene || !mb.enabled)
                continue;
            var type = mb.GetType();
            if (!string.IsNullOrEmpty(type.Namespace))
                continue;   // UnityEngine（UI、EventSystem）、Valve（SteamVR）、TMPro 等外掛不動
            if (mb is SceneSwitcher)
                continue;   // 左上角紅色 X
            mb.StopAllCoroutines();
            mb.enabled = false;
            count++;
        }
        Time.timeScale = 0f;
        Debug.Log("[完成紀錄] 已暫停其他 " + count + " 個腳本，按 X 離開此模式");
    }

    IEnumerator Save()
    {
        if (string.IsNullOrEmpty(CurrentUser))
        {
            Debug.LogWarning("[完成紀錄] 沒有登入，這次的完成紀錄不會寫進資料庫。");
            yield break;
        }
        saving = true;

        var form = new WWWForm();
        form.AddField("username", CurrentUser);
        form.AddField("scene", sceneName);
        int? score = ReadScore();
        if (score.HasValue) form.AddField("score", score.Value);
        form.AddField("mode", VRInput.Ready ? "VR" : "NoHMD");

        using (var www = UnityWebRequest.Post(ServerUrl + "SaveCompletion.php", form))
        {
            yield return www.SendWebRequest();
            if (www.result != UnityWebRequest.Result.Success)
                Debug.LogError("[完成紀錄] 寫入資料庫失敗：" + www.error);
            else
                Debug.Log("[完成紀錄] " + CurrentUser + " / " + sceneName + "：" + www.downloadHandler.text);
        }
        saving = false;
    }

    static int? ReadScore()
    {
        var sm = FindObjectOfType<ScoreManager>();
        if (sm == null) return null;
        var f = typeof(ScoreManager).GetField("score", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        return f != null ? (int?)(int)f.GetValue(sm) : null;
    }

    /// <summary>左上角紅色 X（結束）的位置：離左邊 56、離上面 98。要調整就改這兩個數字。</summary>
    static readonly Vector2 ExitButtonPosition = new Vector2(56, -98);

    static void MoveExitButton(Scene scene)
    {
        foreach (var sw in FindObjectsOfType<SceneSwitcher>(true))
        {
            if (sw.gameObject.scene != scene || sw.gameObject.name != "結束")
                continue;
            var rt = sw.transform as RectTransform;
            if (rt != null)
                rt.anchoredPosition = ExitButtonPosition;
        }
    }

    /// <summary>在牆上的鏡子（看自己穿了什麼的畫面）正上方加一塊「鏡子」標示（World Space Canvas）。</summary>
    const string MirrorLabel = "鏡子";

    static void AddMirrorLabel(Scene scene)
    {
        GameObject mirror = null;
        foreach (var rootObj in scene.GetRootGameObjects())
            if (rootObj.name == "Mirror") { mirror = rootObj; break; }
        var mirrorRenderer = mirror != null ? mirror.GetComponent<Renderer>() : null;
        if (mirrorRenderer == null)
            return;

        // 借用場景裡提示框的字型，中文才會正常顯示
        Font font = null;
        foreach (var existing in FindObjectsOfType<Text>(true))
            if (existing.gameObject.scene == scene && existing.font != null) { font = existing.font; break; }
        if (font == null)
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        var bounds = mirrorRenderer.bounds;
        var go = new GameObject("鏡子標示", typeof(RectTransform));
        SceneManager.MoveGameObjectToScene(go, scene);

        var canvas = go.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        var rt = (RectTransform)go.transform;
        rt.sizeDelta = new Vector2(160, 56);                     // 畫布大小（像素）
        rt.localScale = Vector3.one * 0.004f;                    // 0.64 x 0.22 公尺
        rt.rotation = mirror.transform.rotation;                 // 跟鏡子同方向，站在鏡子前就看得到
        Vector3 front = -mirror.transform.forward;               // Quad 看得到的那一面
        rt.position = new Vector3(bounds.center.x, bounds.max.y + 0.16f, bounds.center.z) + front * 0.01f;

        var bg = new GameObject("背景", typeof(RectTransform));
        bg.transform.SetParent(go.transform, false);
        var bgRt = (RectTransform)bg.transform;
        bgRt.anchorMin = Vector2.zero; bgRt.anchorMax = Vector2.one;
        bgRt.offsetMin = bgRt.offsetMax = Vector2.zero;
        var image = bg.AddComponent<Image>();
        image.color = new Color(1f, 1f, 1f, 0.92f);
        image.raycastTarget = false;

        var label = new GameObject("文字", typeof(RectTransform));
        label.transform.SetParent(go.transform, false);
        var labelRt = (RectTransform)label.transform;
        labelRt.anchorMin = Vector2.zero; labelRt.anchorMax = Vector2.one;
        labelRt.offsetMin = labelRt.offsetMax = Vector2.zero;
        var text = label.AddComponent<Text>();
        text.text = MirrorLabel;
        text.font = font;
        text.fontSize = 36;
        text.fontStyle = FontStyle.Bold;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = new Color(0.12f, 0.36f, 0.6f);
        text.raycastTarget = false;
    }

    static Transform FindPopupRoot(Scene scene)
    {
        foreach (var rootObj in scene.GetRootGameObjects())
        {
            if (rootObj.name != "提示語")
                continue;
            Transform t = rootObj.transform.Find("藥局");
            if (t != null)
                return t;
        }
        return null;
    }

    // ───────── 選擇模式畫面：顯示已完成 ─────────

    [System.Serializable]
    class CompletionList { public string[] scenes; }

    static IEnumerator LoadLabels(Scene scene)
    {
        if (string.IsNullOrEmpty(CurrentUser))
            yield break;

        var form = new WWWForm();
        form.AddField("username", CurrentUser);
        using (var www = UnityWebRequest.Post(ServerUrl + "GetCompletions.php", form))
        {
            yield return www.SendWebRequest();
            if (www.result != UnityWebRequest.Result.Success)
            {
                Debug.LogError("[完成紀錄] 讀取資料庫失敗：" + www.error);
                yield break;
            }

            CompletionList list = null;
            try { list = JsonUtility.FromJson<CompletionList>(www.downloadHandler.text); }
            catch { Debug.LogError("[完成紀錄] 伺服器回傳格式不對：" + www.downloadHandler.text); }
            if (list == null || list.scenes == null)
                yield break;

            for (int i = 0; i < ButtonToScene.GetLength(0); i++)
            {
                if (System.Array.IndexOf(list.scenes, ButtonToScene[i, 1]) < 0)
                    continue;
                foreach (var button in FindObjectsOfType<Button>(true))
                {
                    if (button.gameObject.scene != scene || button.name != ButtonToScene[i, 0])
                        continue;
                    AddLabel(button);
                    break;
                }
            }
        }
    }

    static void AddLabel(Button button)
    {
        if (button.transform.Find("已完成") != null)
            return;
        var source = button.GetComponentInChildren<Text>(true);
        var go = new GameObject("已完成", typeof(RectTransform));
        go.transform.SetParent(button.transform, false);

        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = new Vector2(1, 0.5f);
        rt.pivot = new Vector2(0, 0.5f);
        rt.anchoredPosition = new Vector2(12, 0);
        rt.sizeDelta = new Vector2(140, 48);

        var text = go.AddComponent<Text>();
        text.text = "已完成";
        text.color = new Color(0.1f, 0.6f, 0.2f);
        text.alignment = TextAnchor.MiddleLeft;
        text.raycastTarget = false;
        if (source != null)
        {
            text.font = source.font;
            text.fontSize = source.fontSize;
            text.fontStyle = FontStyle.Bold;
        }
        else
        {
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = 24;
        }
    }
}
