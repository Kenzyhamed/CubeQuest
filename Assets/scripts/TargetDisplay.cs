using TMPro;
using UnityEngine;

/// <summary>
/// The target indicator: the letter label and the shape's mesh, scale and colour.
///
/// Lifted out of GameManager, where UpdateMesh and UpdateColor were called from
/// inside a coroutine that also played audio, reset conditions and started a
/// trial. Here it does one thing and reacts to state rather than being pushed.
///
/// A presenter: reads SessionState, writes nothing back.
/// </summary>
public class TargetDisplay : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private CQSessionState state;
    [SerializeField] private TextMeshProUGUI targetLetterText;
    [SerializeField] private GameObject targetShape;

    [Header("Meshes")]
    [SerializeField] private Mesh cubeMesh;
    [SerializeField] private Mesh sphereMesh;
    [SerializeField] private Mesh cylinderMesh;
    [SerializeField] private Mesh noMesh;

    [Header("Colours")]
    [Tooltip("Shown when the level has no colour requirement. Paste the hex " +
             "from the material's Base Map swatch so the two cannot drift.")]
    [SerializeField] private Color neutralColor = new Color(0.6f, 0.6f, 0.6f, 1f);

    [Header("Per-shape scale")]
    [SerializeField] private Vector3 cubeScale = new Vector3(0.25f, 0.21f, 0.2f);
    [SerializeField] private Vector3 sphereScale = new Vector3(0.3f, 0.3f, 0.3f);
    [SerializeField] private Vector3 cylinderScale = new Vector3(0.35f, 0.25f, 0.25f);

    private MeshFilter _filter;
    private MeshRenderer _renderer;

    private void Awake()
    {
        if (targetShape != null)
        {
            _filter = targetShape.GetComponent<MeshFilter>();
            _renderer = targetShape.GetComponent<MeshRenderer>();
        }
    }

    private void OnEnable()
    {
        if (state == null) state = CQSessionState.Instance;
        if (state == null) return;

        state.PhaseChanged += OnPhaseChanged;
    }

    private void OnDisable()
    {
        if (state == null) return;

        state.PhaseChanged -= OnPhaseChanged;
    }

    // Deliberately NOT subscribed to LevelChanged. PhaseDirector shows the new
    // target after its two-second settle, so the previous trial's celebration
    // finishes before the next letter appears - which is what the old
    // LoadLevelRoutine did by ordering, and would be lost if this reacted
    // the instant the level value synced.

    private void OnPhaseChanged(SessionPhase previous, SessionPhase current)
    {
        // No target outside a trial. Free play and the lobby show nothing;
        // the tutorials drive the display themselves through Show/Clear.
        if (current == SessionPhase.FreePlay || current == SessionPhase.Lobby) Clear();
    }

    // ── public surface ────────────────────────────────────────────────────

    /// <summary>Show a level's target. Also called directly by the tutorials.</summary>
    public void Show(LevelSpec spec)
    {
        SetLetter(spec.Letter);
        SetMesh(spec.Mesh);
        SetColor(spec.Color);
    }

    /// <summary>No letter, no shape. Free play and the lobby.</summary>
    public void Clear()
    {
        SetLetter("");
        SetMesh("none");
    }

    public void SetLetter(string letter)
    {
        if (targetLetterText != null) targetLetterText.text = letter;
    }

    /// <summary>Valid names: cube, sphere, cylinder, none.</summary>
    public void SetMesh(string meshName)
    {
        if (_filter == null) return;

        switch (meshName?.ToLower())
        {
            case "sphere":
                _filter.mesh = sphereMesh;
                targetShape.transform.localScale = sphereScale;
                break;
            case "cube":
                _filter.mesh = cubeMesh;
                targetShape.transform.localScale = cubeScale;
                break;
            case "cylinder":
                _filter.mesh = cylinderMesh;
                targetShape.transform.localScale = cylinderScale;
                break;
            // Kept for the tutorials, which call SetMesh("none") directly to
            // hide the target before revealing it. Protocols never send it.
            case "none":
                _filter.mesh = noMesh;
                break;
            default:
                Debug.LogWarning($"[TargetDisplay] Unknown mesh '{meshName}', unchanged.", this);
                break;
        }
    }

    /// <summary>Valid names: red, green, blue, none. "same" leaves it alone.</summary>
    public void SetColor(string colorName)
    {
        if (_renderer == null) return;

        switch (colorName?.ToLower())
        {
            case "same": return;
            case "red": _renderer.material.color = Color.red; break;
            case "green": _renderer.material.color = Color.green; break;
            case "blue": _renderer.material.color = Color.blue; break;
            // Grey rather than invisible: on a level with no colour requirement
            // the shape still has to be visible as a shape.
            case "grey": _renderer.material.color = neutralColor; break;
            default:
                Debug.LogWarning($"[TargetDisplay] Unknown colour '{colorName}', unchanged.", this);
                break;
        }
    }
}
