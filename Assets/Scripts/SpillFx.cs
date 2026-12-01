using System.Collections;
using UnityEngine;

/// <summary>
/// 潑灑處理步驟共用的小工具（StepSkipper 跳步、WrinkledPadController 等都會用到）。
/// </summary>
public static class SpillFx
{
    /// <summary>
    /// 吸附墊收成團：停止吸附動畫、把所有吸附墊藏起來，團狀吸附墊出現在原地。
    /// 團狀吸附墊設成 kinematic，避免一出現就穿過地板掉下去（看起來像「直接不見」）。
    /// </summary>
    public static void ShowWrinkledPad(GameObject pad6, GameObject wrinkled)
    {
        if (wrinkled == null)
            return;

        Vector3 pos = wrinkled.transform.position;
        Quaternion rot = wrinkled.transform.rotation;
        if (pad6 != null)
        {
            pos = pad6.transform.position;
            rot = pad6.transform.rotation;

            // 吸附動畫可能還在跑（每秒換一張吸附墊），先停掉，免得收成團之後又冒出吸附墊
            var absorb = pad6.GetComponentInParent<AbsorbPadController>(true);
            if (absorb != null)
            {
                absorb.StopAllCoroutines();
                if (absorb.absorbentPads != null)
                    foreach (var p in absorb.absorbentPads)
                        if (p != null) p.SetActive(false);
            }
            pad6.SetActive(false);
        }

        wrinkled.transform.SetParent(null);
        wrinkled.transform.SetPositionAndRotation(pos + Vector3.up * 0.03f, rot);
        var rb = wrinkled.GetComponent<Rigidbody>();
        if (rb != null)
        {
            rb.isKinematic = true;
            rb.velocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }
        wrinkled.SetActive(true);
    }

    /// <summary>
    /// 倒水動畫：瓶子飛到目標上方 → 打開瓶蓋 → 傾斜 → 水柱出現 1 秒 → 收起水柱、瓶子轉回來放下。
    /// </summary>
    public static IEnumerator Pour(MonoBehaviour runner, GameObject bottle, GameObject stream, Vector3 above, float flyTime)
    {
        if (bottle == null)
            yield break;

        var rb = bottle.GetComponent<Rigidbody>();
        if (rb != null) { rb.isKinematic = true; rb.velocity = Vector3.zero; }

        // 打開瓶蓋
        var capHidden = bottle.GetComponentInChildren<CapHidden>(true);
        if (capHidden != null && capHidden.cap != null)
            capHidden.cap.SetActive(false);

        // 飛到目標上方，同時轉正
        Vector3 start = bottle.transform.position;
        Quaternion startRot = bottle.transform.rotation;
        Quaternion upright = Quaternion.Euler(0, startRot.eulerAngles.y, 0);
        for (float t = 0; t < flyTime; t += Time.deltaTime)
        {
            float k = Mathf.SmoothStep(0, 1, t / flyTime);
            bottle.transform.position = Vector3.Lerp(start, above, k) + Vector3.up * Mathf.Sin(k * Mathf.PI) * 0.2f;
            bottle.transform.rotation = Quaternion.Slerp(startRot, upright, k);
            yield return null;
        }
        bottle.transform.SetPositionAndRotation(above, upright);

        // 傾斜
        Quaternion tilted = upright * Quaternion.Euler(0, 0, 115f);
        for (float t = 0; t < 0.4f; t += Time.deltaTime)
        {
            bottle.transform.rotation = Quaternion.Slerp(upright, tilted, t / 0.4f);
            yield return null;
        }
        bottle.transform.rotation = tilted;

        // 水柱
        if (stream != null)
        {
            stream.transform.position = above + Vector3.down * 0.05f;
            stream.transform.rotation = Quaternion.identity;
            stream.SetActive(true);
        }
        yield return new WaitForSeconds(1.0f);
        if (stream != null)
            stream.SetActive(false);

        // 轉回來，放下
        for (float t = 0; t < 0.4f; t += Time.deltaTime)
        {
            bottle.transform.rotation = Quaternion.Slerp(tilted, upright, t / 0.4f);
            yield return null;
        }
        bottle.transform.rotation = upright;
        if (rb != null) rb.isKinematic = false;
    }
}
