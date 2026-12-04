using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class WrinkledPadController : MonoBehaviour
{
    public GameObject absorbentPad6; 
    public GameObject wrinkledPad;  

    private void OnTriggerEnter(Collider other)
    {
        if (other.CompareTag("hand"))
        {
            StartCoroutine(HidePadAndShowWrinkledPad());
        }
    }

    private IEnumerator HidePadAndShowWrinkledPad()
    {
        yield return new WaitForSeconds(0.5f);
        // 停掉吸附動畫、收成團，團狀吸附墊固定在原地（避免穿過地板掉下去，看起來像直接不見）
        SpillFx.ShowWrinkledPad(absorbentPad6, wrinkledPad);
    }
}
