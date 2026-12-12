using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Smallest sphere containing a set of points. Pure, no Unity state beyond
/// Vector3 maths - unit-testable like TaskRules.
///
/// Exact, not a bounding-box or Ritter approximation: the dwell radius feeds
/// thresholds of 1-2 cm, and a 10-20% overestimate there would decide
/// AtRest versus Hover on its own.
///
/// Iterative Welzl. Worst case O(n^4) but n is ~15 points (0.5s at 30Hz) and
/// the expected cost is near linear.
///
/// Pass centimetres. The degeneracy tolerances are tuned for that scale: in
/// metres, a millimetre-sized triangle would be mistaken for a straight line.
/// </summary>
public static class MinEnclosingSphere
{
    const float Eps = 1e-5f;

    /// <summary>Radius only, in the same units as the input.</summary>
    public static float Radius(IList<Vector3> points)
    {
        Compute(points, out _, out float r);
        return r;
    }

    public static void Compute(IList<Vector3> points, out Vector3 center, out float radius)
    {
        int n = points?.Count ?? 0;
        if (n == 0) { center = Vector3.zero; radius = 0f; return; }

        // Work relative to the first point. World positions are metres from
        // an arbitrary origin; differences of a few mm survive better this way.
        Vector3 origin = points[0];

        Vector3 c = Vector3.zero;
        float r = 0f;

        for (int i = 1; i < n; i++)
        {
            Vector3 pi = points[i] - origin;
            if (Inside(pi, c, r)) continue;

            c = pi; r = 0f;
            for (int j = 0; j < i; j++)
            {
                Vector3 pj = points[j] - origin;
                if (Inside(pj, c, r)) continue;

                Two(pi, pj, out c, out r);
                for (int k = 0; k < j; k++)
                {
                    Vector3 pk = points[k] - origin;
                    if (Inside(pk, c, r)) continue;

                    Three(pi, pj, pk, out c, out r);
                    for (int l = 0; l < k; l++)
                    {
                        Vector3 pl = points[l] - origin;
                        if (Inside(pl, c, r)) continue;

                        Four(pi, pj, pk, pl, out c, out r);
                    }
                }
            }
        }

        center = c + origin;
        radius = r;
    }

    static bool Inside(Vector3 p, Vector3 c, float r)
    {
        return (p - c).sqrMagnitude <= (r + Eps) * (r + Eps);
    }

    static void Two(Vector3 a, Vector3 b, out Vector3 c, out float r)
    {
        c = (a + b) * 0.5f;
        r = (a - b).magnitude * 0.5f;
    }

    // Circumcircle of a triangle, in its own plane. Collinear points have no
    // circumcircle; the farthest pair's sphere contains all three.
    static void Three(Vector3 a, Vector3 b, Vector3 p, out Vector3 c, out float r)
    {
        Vector3 ab = b - a, ap = p - a;
        Vector3 n = Vector3.Cross(ab, ap);
        float denom = 2f * n.sqrMagnitude;

        if (denom < Eps * Eps)
        {
            FarthestPair(a, b, p, out c, out r);
            return;
        }

        Vector3 offset = (ap.sqrMagnitude * Vector3.Cross(n, ab) +
                          ab.sqrMagnitude * Vector3.Cross(ap, n)) / denom;
        c = a + offset;
        r = offset.magnitude;
    }

    // Circumsphere of a tetrahedron. Coplanar points have none; fall back to
    // the smallest of the three-point spheres that contains all four.
    static void Four(Vector3 a, Vector3 b, Vector3 p, Vector3 q, out Vector3 c, out float r)
    {
        Vector3 u = b - a, v = p - a, w = q - a;
        float det = Vector3.Dot(u, Vector3.Cross(v, w));

        if (Mathf.Abs(det) > Eps * Eps * Eps)
        {
            Vector3 offset = (u.sqrMagnitude * Vector3.Cross(v, w) +
                              v.sqrMagnitude * Vector3.Cross(w, u) +
                              w.sqrMagnitude * Vector3.Cross(u, v)) / (2f * det);
            c = a + offset;
            r = offset.magnitude;
            return;
        }

        Vector3[] pts = { a, b, p, q };
        c = Vector3.zero;
        r = float.MaxValue;

        for (int i = 0; i < 4; i++)
        for (int j = i + 1; j < 4; j++)
        for (int k = j + 1; k < 4; k++)
        {
            Three(pts[i], pts[j], pts[k], out Vector3 tc, out float tr);
            if (tr >= r) continue;

            bool all = true;
            for (int m = 0; m < 4 && all; m++) all = Inside(pts[m], tc, tr);
            if (all) { c = tc; r = tr; }
        }
    }

    static void FarthestPair(Vector3 a, Vector3 b, Vector3 p, out Vector3 c, out float r)
    {
        float ab = (a - b).sqrMagnitude, ap = (a - p).sqrMagnitude, bp = (b - p).sqrMagnitude;
        if (ab >= ap && ab >= bp) Two(a, b, out c, out r);
        else if (ap >= bp) Two(a, p, out c, out r);
        else Two(b, p, out c, out r);
    }
}
