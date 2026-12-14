using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// -handcam <member id>,<Left|Right>,<front|side>: test aid for hand close-ups. Every frame, after every camera writer, the main
// camera sits 0.30 m from that member's SIFAS hand (in front of the member's hips, or out to that hand's side) and looks at it,
// fov 30, near clip 2 cm. The SIFAS skeleton keeps following the dance with -archd too (only its renderers are hidden), so the
// same arguments frame the arcade body (-archd) and ours identically. Use with -arcdof 0.
[DefaultExecutionOrder(3001)]
public class HandCam : MonoBehaviour
{
    Transform hips, hand, legL, legR; bool side, back; float sgn, dist = 0.30f, drop, elev;

    public static void Attach(GameObject host, Dictionary<int, Transform> memberRoots, Dictionary<int, int> memberIds)
    {
        var a = (ArcDance.Arg("-handcam") ?? "").Split(',');
        int id; if (a.Length < 2 || !int.TryParse(a[0], out id)) return;
        foreach (var kv in memberRoots)
        {
            int mid; if (!memberIds.TryGetValue(kv.Key, out mid) || mid != id) continue;
            var all = kv.Value.GetComponentsInChildren<Transform>(true);
            var hips = all.FirstOrDefault(x => x.name == "Hips" && x.parent != null && x.parent.name == "Hips_Position") ?? all.FirstOrDefault(x => x.name == "Hips");
            var hand = hips != null ? hips.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == (a[1] == "Head" ? "Head" : a[1] + "Hand")) : null;
            if (hand == null) { Debug.LogWarning("[HANDCAM] no " + a[1] + "Hand on member " + id); return; }
            var under = hips.GetComponentsInChildren<Transform>(true);
            var c = host.AddComponent<HandCam>(); c.hips = hips; c.hand = hand;
            c.legL = under.FirstOrDefault(x => x.name == "LeftUpLeg"); c.legR = under.FirstOrDefault(x => x.name == "RightUpLeg");
            c.side = a.Length > 2 && a[2] == "side"; c.sgn = a[1] == "Left" ? -1f : 1f;
            // -handcam <id>,Head,<front|side|back>[,<distance m>] (hair tests): framed on a point 0.2 m below the head bone (the
            // hair hanging on the shoulders); the side view from the member's right
            c.back = a.Length > 2 && a[2] == "back"; float d;
            if (a.Length > 3 && float.TryParse(a[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) && d > 0f) c.dist = d;
            if (a[1] == "Head") c.drop = 0.2f;
            // [,<elevation deg>[,<aim drop m>]] (12-14, neck / choker tests): the camera raised (+) or lowered (-) by that angle
            // about the aimed point, which sits that far below the bone (Head default 0.2)
            if (a.Length > 4 && float.TryParse(a[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) c.elev = d;
            if (a.Length > 5 && float.TryParse(a[5], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) c.drop = d;
            return;
        }
    }

    void LateUpdate()
    {
        var cam = Camera.main; if (cam == null || hand == null) return;
        if (legL == null || legR == null) return;
        // the body's facing from its thighs: member's right = RightUpLeg - LeftUpLeg, forward = right x up (Unity)
        var right = Vector3.ProjectOnPlane(legR.position - legL.position, Vector3.up).normalized;
        var fwd = Vector3.Cross(right, Vector3.up);
        var dir = side ? right * sgn : back ? -fwd : fwd;
        if (elev != 0f) dir = Quaternion.AngleAxis(elev, Vector3.Cross(dir, Vector3.up).normalized) * dir;
        var at = hand.position + Vector3.down * drop;
        cam.transform.position = at + dir * dist;
        cam.transform.rotation = Quaternion.LookRotation(at - cam.transform.position, Vector3.up);
        cam.fieldOfView = 30f; cam.nearClipPlane = 0.02f;
    }
}
