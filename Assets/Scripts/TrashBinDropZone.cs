using UnityEngine;
using Valve.VR.InteractionSystem;

/// <summary>
/// 垃圾桶的「投入區」：在垃圾桶上方放一個看不見的觸發範圍，夾鏈袋只要掉進／丟進這個範圍就算丟進垃圾桶。
/// 原本的 TrashBinCollision 只看「碰撞」，垃圾桶是實心的，東西常常只是放在桶上、彈開，或卡在桶蓋，不會被判定。
/// 由 PracticeCompletion 在進入練習場景時自動為每個垃圾桶加上，不用手動掛。
/// </summary>
public class TrashBinDropZone : MonoBehaviour
{
    public TrashBinCollision bin;

    public static void AddTo(TrashBinCollision bin)
    {
        if (bin == null)
            return;

        // 用垃圾桶的外觀大小決定投入區
        Bounds bounds = new Bounds(bin.transform.position, Vector3.one * 0.3f);
        bool hasBounds = false;
        foreach (var r in bin.GetComponentsInChildren<Renderer>())
        {
            if (!hasBounds) { bounds = r.bounds; hasBounds = true; }
            else bounds.Encapsulate(r.bounds);
        }

        var go = new GameObject("[垃圾桶投入區] " + bin.name);
        go.transform.position = new Vector3(bounds.center.x, bounds.max.y + 0.1f, bounds.center.z);
        var box = go.AddComponent<BoxCollider>();
        box.isTrigger = true;
        box.size = new Vector3(Mathf.Max(bounds.size.x, 0.3f) + 0.1f, 0.45f, Mathf.Max(bounds.size.z, 0.3f) + 0.1f);
        go.layer = 2;   // Ignore Raycast：不擋滑鼠點選
        var zone = go.AddComponent<TrashBinDropZone>();
        zone.bin = bin;
    }

    static bool IsSameObjectTree(GameObject a, GameObject b)
    {
        if (a == null || b == null) return false;
        Transform ta = a.transform, tb = b.transform;
        return ta == tb || ta.IsChildOf(tb) || tb.IsChildOf(ta);
    }

    void OnTriggerEnter(Collider other)
    {
        if (bin == null || !bin.isActiveAndEnabled)
            return;

        GameObject hit = other.attachedRigidbody != null ? other.attachedRigidbody.gameObject : other.gameObject;

        // 垃圾桶本身（桶身、桶蓋）碰到投入區不算，不然會把垃圾桶自己收起來
        if (IsSameObjectTree(hit, bin.gameObject))
            return;

        GameObject item = null;
        // 只收這一步要丟的物件（夾鏈袋／脫下的裝備）。trashBin 欄位有時是垃圾桶或桶蓋本身，不能收
        foreach (var candidate in new[] { bin.collisionObject })
        {
            if (candidate == null || IsSameObjectTree(candidate, bin.gameObject)) continue;
            if (hit == candidate || hit.transform.IsChildOf(candidate.transform))
            {
                item = candidate;
                break;
            }
        }
        if (item == null || !item.activeInHierarchy)
            return;

        // 跟 TrashBinCollision 一樣：放開手、收起物件、出現下一步
        var interactable = item.GetComponent<Interactable>();
        if (interactable != null && interactable.attachedToHand != null)
            interactable.attachedToHand.DetachObject(item);
        item.SetActive(false);

        if (bin.appear != null)
        {
            bin.appear.SetActive(true);
            if (bin.scoreManager != null)
                bin.scoreManager.AddScore(5);
        }
    }
}
