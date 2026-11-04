using System.Collections;
using UnityEngine;

public class ConditionA : MonoBehaviour
{
    [SerializeField] float interval = 0.2f;

    public void StartPulse(GameObject target)
    {
        StopPulse(target);
        StartCoroutine(PulseLoop(target));
    }

    public void StopPulse(GameObject target)
    {
        StopAllCoroutines();
        if (target != null) target.SetActive(true);
    }

    IEnumerator PulseLoop(GameObject target)
    {
        while (target != null)
        {
            target.SetActive(false);
            yield return new WaitForSeconds(interval);
            target.SetActive(true);
            yield return new WaitForSeconds(interval);
        }
    }
}