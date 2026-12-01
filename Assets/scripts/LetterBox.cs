using UnityEngine;
using TMPro;
using Unity.Netcode;

/// <summary>
/// The identity of one cube: its letter, and what it currently looks like.
///
/// Reports its colour in the same vocabulary the protocols use - grey for the
/// untinted state, rather than the old "none". TaskRules.NeutralColor is the
/// single definition of that word, so the two cannot drift apart.
/// </summary>
public class LetterBox : NetworkBehaviour
{
    [HideInInspector] public string letter;
    public TextMeshProUGUI label;

    [HideInInspector] public string meshName;
    [HideInInspector] public string colorName;
    [HideInInspector] public Mesh OrigMesh;
    [HideInInspector] public Color OrigColor;

    public MeshFilter _mf;
    public MeshRenderer _mr;

    public void Start()
    {
        if (label != null)
            letter = label.text;

        Transform child = transform.Find("Visual");
        if (child != null)
        {
            _mf = child.GetComponent<MeshFilter>();
            _mr = child.GetComponent<MeshRenderer>();
        }

        // Guarded: this used to run regardless and NRE on any cube without a
        // Visual child, taking the whole scene's Start with it.
        if (_mf == null || _mr == null)
        {
            Debug.LogError($"[LetterBox] '{name}' has no Visual child with a " +
                           "MeshFilter and MeshRenderer. This cube will not work.", this);
            return;
        }

        OrigMesh = _mf.mesh;
        OrigColor = _mr.material.color;
        ReadMeshAndColor();

        Debug.Log($"[LetterBox] {letter} - mesh {meshName}, colour {colorName}");
    }

    // Polled rather than pushed. ShapeEffector already knows the moment it
    // changes a cube, so this could be event-driven and save eight string
    // parses a frame - worth doing, but it is a change to ShapeEffector too.
    void Update()
    {
        ReadMeshAndColor();
    }

    void ReadMeshAndColor()
    {
        if (_mf != null && _mf.mesh != null)
            meshName = _mf.mesh.name.ToLower().Replace("instance", "").Trim();

        if (_mr == null) return;

        Color c = _mr.material.color;

        if (c == Color.red) colorName = "red";
        else if (c == Color.green) colorName = "green";
        else if (c == Color.blue) colorName = "blue";
        else colorName = TaskRules.NeutralColor;   // grey: untouched
    }
}