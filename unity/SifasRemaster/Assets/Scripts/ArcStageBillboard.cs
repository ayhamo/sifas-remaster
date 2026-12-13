using UnityEngine;

// Arcade stage billboard nodes (switch -arcstage): a draw of a node whose .mad node entry sets the billboard mode (entry byte
// +0x21, node +0xf8; arc_stage_export.py "bb") is drawn by 2e6be0 -> 2fbcf0 with rotation = camera frame x the node's local
// matrix and the node's world translation. Frames (camera 2ecf00): mode 1 / 5 +0x240 the yaw frame, 2 / 6 +0x200 the camera
// times Rz(-roll) (yaw and pitch), else +0x1c0 the camera rotation; modes 4..6 also add the camera position (no stage uses
// them). The frame axes in Unity world are ArcEfx.shader's billboard frames (the arcade world is Unity's mirrored in x, its view
// frame is Unity's view frame): yaw y = atan2(-n.x, -n.z), pitch p = asin(n.y) of n = the forward mirrored in x; columns
// F0 (-cy, 0, -sy), F1 (-sp sy, cp, sp cy), F2 (-cp sy, -sp, cp cy) (mode 1: p = 0); mode 3: the camera's right, up, back.
// st012 stageball (8 glow orbs, mode 2: hooked, their draws' mWV rotation is the identity), st006 moonball (2), st102-104
// st_ball_light (1). The mesh is baked at the rest world: per camera (Camera.onPreCull) its local matrix becomes
// Q K Mc^-1 with Q the frame in the stage root's axes, K = local x rest world^-1 (model space), the pivot the node's current one
// (ArcStageShow moves the mesh: a transform it wrote since the last frame is taken as the node's motion).
public class ArcStageBillboard : MonoBehaviour
{
    int mode;
    Matrix4x4 KM;                 // K Mc^-1 (Unity axes in, arcade local out)
    Vector3 p0;                   // the rest pivot in root space (Mc T_rest)
    Matrix4x4 anim = Matrix4x4.identity;   // the motion ArcStageShow wrote (root space), identity when static
    Vector3 wPos; Quaternion wRot; Vector3 wScl; bool wrote;
    static readonly Matrix4x4 McI = new Matrix4x4(new Vector4(-1, 0, 0, 0), new Vector4(0, 0, -1, 0), new Vector4(0, 1, 0, 0), new Vector4(0, 0, 0, 1)).transpose;

    public static void Attach(GameObject go, float[] bb)
    {
        if (bb == null || bb.Length < 13) return;
        var c = go.AddComponent<ArcStageBillboard>();
        c.mode = Mathf.RoundToInt(bb[0]);
        var K = Matrix4x4.identity;
        for (int r = 0; r < 3; r++) for (int col = 0; col < 3; col++) K[r, col] = bb[1 + r * 3 + col];
        c.KM = K * McI;
        c.p0 = new Vector3(-bb[10], bb[12], -bb[11]);   // Mc T: u = (-x, z, -y)
        if (c.mode >= 4) Debug.LogWarning("[ARCSTAGE] billboard " + go.name + " mode " + c.mode + ": the camera position term (modes 4..6) is not ported");
    }

    void OnEnable() { Camera.onPreCull += Face; }
    void OnDisable() { Camera.onPreCull -= Face; }

    void Face(Camera cam)
    {
        var t = transform;
        var root = t.parent;
        if (root == null || cam == null) return;
        if (!wrote || t.localPosition != wPos || t.localRotation != wRot || t.localScale != wScl)
            anim = Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale);   // ArcStageShow's motion (or the start)
        // the frame's columns in Unity world
        Vector3 F0, F1, F2;
        var ct = cam.transform;
        if (mode == 3 || mode == 7 || mode == 0) { F0 = ct.right; F1 = ct.up; F2 = -ct.forward; }
        else
        {
            var f = ct.forward;
            var n = new Vector3(-f.x, f.y, f.z).normalized;
            float yw = Mathf.Abs(Mathf.Abs(n.y) - 1f) < 1e-7f ? 0f : Mathf.Atan2(-n.x, -n.z);
            float sy = Mathf.Sin(yw), cy = Mathf.Cos(yw), sp = 0f, cp = 1f;
            if (mode == 2 || mode == 6) { float pt = Mathf.Asin(Mathf.Clamp(n.y, -1f, 1f)); sp = Mathf.Sin(pt); cp = Mathf.Cos(pt); }
            F0 = new Vector3(-cy, 0f, -sy); F1 = new Vector3(-sp * sy, cp, sp * cy); F2 = new Vector3(-cp * sy, -sp, cp * cy);
        }
        var Q = Matrix4x4.identity;
        Q.SetColumn(0, F0); Q.SetColumn(1, F1); Q.SetColumn(2, F2);
        Q = Matrix4x4.Rotate(Quaternion.Inverse(root.rotation)) * Q;   // into the stage root's axes (its scale applies as to every mesh)
        var m3 = Q * KM;
        var pivot = anim.MultiplyPoint3x4(p0);
        var tr = pivot - m3.MultiplyVector(p0);
        m3.SetColumn(3, new Vector4(tr.x, tr.y, tr.z, 1f));
        t.localPosition = tr;
        t.localRotation = m3.rotation;
        t.localScale = m3.lossyScale;
        wPos = t.localPosition; wRot = t.localRotation; wScl = t.localScale; wrote = true;
    }
}
