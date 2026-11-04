using UnityEngine;

public class ShapeEffector : MonoBehaviour
{
    public enum EffectType { Red, Blue, Green, TurnSphere, TurnCylinder }

    [SerializeField] private EffectType effectType; // set per-disk in the Inspector
    public GameManager gameManager;
    public SoundStateMachine stateMachine;
    private string Condition => gameManager.currentcondition;

    public Mesh sphereMesh;
    public Mesh cylinderMesh;

    void OnTriggerEnter(Collider other)
    {
        Transform parent = other.transform.parent;
        if (parent == null || !parent.CompareTag("Cube")) return;
        if (!IsTargetMatch()) return; // non-matching disks do nothing at all

        var visual = other.transform.Find("Visual");
        if (visual == null) return;

        var rend = visual.GetComponent<Renderer>();
        var meshFilter = visual.GetComponent<MeshFilter>();

        switch (effectType)
        {
            case EffectType.Red:
                ApplyColor(other, rend, Color.red, "red");
                break;

            case EffectType.Blue:
                ApplyColor(other, rend, Color.blue, "blue");
                break;

            case EffectType.Green:
                ApplyColor(other, rend, Color.green, "green");
                break;

            case EffectType.TurnSphere:
                meshFilter.mesh = sphereMesh;
                visual.localScale = new Vector3(1f, 1.3f, 1f);
                if (Condition == "A") stateMachine?.OnCorrectShapeHit();
                break;

            case EffectType.TurnCylinder:
                meshFilter.mesh = cylinderMesh;
                visual.localScale = new Vector3(1f, 1f, 1f);
                if (Condition == "A") stateMachine?.OnCorrectShapeHit();
                break;
        }
    }
    void ApplyColor(Collider other, Renderer rend, Color color, string colorName)
    {
        if (rend != null) rend.material.color = color;
        if (Condition == "A") stateMachine?.OnCorrectColorHit();

        SnapToPoint snap = other.GetComponentInParent<SnapToPoint>();
        if (snap == null)
        {
            Debug.LogWarning($"[ShapeEffector] No SnapToPoint found on {other.name} or its parents — home slot unchanged.");
            return;
        }

        if (snap.IsOwner)
            snap.OnColorHit(colorName);
    }
    private bool IsTargetMatch()
    {
        return effectType switch
        {
            EffectType.Red => gameManager.IsCorrectColor("red"),
            EffectType.Blue => gameManager.IsCorrectColor("blue"),
            EffectType.Green => gameManager.IsCorrectColor("green"),
            EffectType.TurnSphere => gameManager.IsCorrectShape("sphere"),
            EffectType.TurnCylinder => gameManager.IsCorrectShape("cylinder"),
            _ => false
        };
    }
}