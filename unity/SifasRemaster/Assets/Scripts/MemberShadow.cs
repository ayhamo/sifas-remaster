using System.Collections.Generic;
using UnityEngine;

namespace LLAS.Components.Members
{
    // Toe blob shadows, ported from the game's ShadowComponent (libil2cpp RVAs 0x2C966C0..0x2C96FA8).
    // Each frame: shadow = (toe.x, 0.01, toe.z), localScale = (s*scaleX, 1, s*scaleZ), s = Clamp(0.15 - toe.y, 0, 0.2).
    // When the stage effect supplies memberShadowPrefabs, the default shadow meshes are removed and one instance of
    // each prefab is made under each toe shadow; ApplyShadowIndex shows only the selected one (index 0 at start).
    [DefaultExecutionOrder(-550)]   // game script order
    public partial class ShadowComponent
    {
        const float HeightScaleLimit = 2.5e-05f;
        bool isInitialized;
        float scaleL = -float.MaxValue, scaleR = -float.MaxValue;
        int currentShadowIndex = -1;
        float shadowScaleX = 1f, shadowScaleZ = 1f;
        GameObject[] shadowsL, shadowsR;

        public void Initialize(IList<GameObject> prefabs)
        {
            if (prefabs != null && prefabs.Count > 0 && shadowL != null && shadowR != null)
            {
                DeleteDefaultShadows();
                shadowsL = new GameObject[prefabs.Count]; shadowsR = new GameObject[prefabs.Count];
                for (int i = 0; i < prefabs.Count; i++)
                {
                    shadowsL[i] = Instantiate(prefabs[i], shadowL);
                    shadowsR[i] = Instantiate(prefabs[i], shadowR);
                }
                isInitialized = true;
                ApplyShadowIndex(0);
                return;
            }
            isInitialized = true;
        }

        void DeleteDefaultShadows()
        {
            foreach (var t in new[] { shadowL, shadowR })
            {
                var r = t.GetComponent<Renderer>(); if (r != null) Destroy(r);
                var f = t.GetComponent<MeshFilter>(); if (f != null) Destroy(f);
            }
        }

        // ApplyShadowIndex 0x2C96C1C: if (current@0x44 == index || !isInitialized@0x38) return; current = index (0x2C96C4C);
        // then SetActive(i == index) over shadowsL@0x50 / shadowsR@0x58 with no null check.
        // DELIBERATE DEVIATION: `shadowsL == null` returns early without storing the index. With no memberShadowPrefabs the game
        // stores the index and then throws an NRE on the null array inside LiveCoreMemberManager.ApplyShadowParameters 0x2F6B7A4,
        // which skips that member's ApplyShadowScale and the remaining members for that frame (they catch up next frame, when
        // current == index). The port does not reproduce the exception.
        public void ApplyShadowIndex(int index)
        {
            if (currentShadowIndex == index || !isInitialized || shadowsL == null) return;
            currentShadowIndex = index;
            for (int i = 0; i < shadowsL.Length; i++) { shadowsL[i].SetActive(i == index); shadowsR[i].SetActive(i == index); }
        }

        public void ApplyShadowScale(float x, float z) { shadowScaleX = x; shadowScaleZ = z; }

        void LateUpdate()
        {
            if (!isInitialized || toeL == null || toeR == null || shadowL == null || shadowR == null) return;
            Vector3 l = toeL.position, r = toeR.position;
            shadowL.position = new Vector3(l.x, 0.01f, l.z);
            shadowR.position = new Vector3(r.x, 0.01f, r.z);
            UpdateScale(shadowL, ref scaleL, l.y);
            UpdateScale(shadowR, ref scaleR, r.y);
        }

        void UpdateScale(Transform target, ref float prev, float height)
        {
            float s = Mathf.Clamp(0.15f - height, 0f, 0.2f);
            float d = s - prev;
            if (d * d <= HeightScaleLimit) return;
            prev = s;
            target.localScale = new Vector3(s * shadowScaleX, 1f, s * shadowScaleZ);
        }
    }
}
