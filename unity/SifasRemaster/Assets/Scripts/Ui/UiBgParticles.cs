// background/common root/particle/triangle_01 (PS 33 / PSR 36), values from library/ui_probe/bg_particles.md (typetree of the
// APK prefab). root/particle itself is an inert container (only the main module, renderer disabled) and stays as a Transform.
// scalingMode Local: the canvas scale is ignored, sizes and speeds are world units (1 unit = 75 reference px with the
// background camera's orthographic size 5).
using UnityEngine;

public static class UiBgParticles
{
    public static void Setup(GameObject go, int sortingOrder)
    {
        go.SetActive(false);                       // configure before the first Play (playOnAwake + prewarm)
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var m = ps.main;
        m.duration = 10f; m.loop = true; m.prewarm = true; m.playOnAwake = true; m.startDelay = 0f;
        m.startLifetime = new ParticleSystem.MinMaxCurve(8f, 10f);
        m.startSpeed = 0f;
        m.startSize3D = false; m.startSize = new ParticleSystem.MinMaxCurve(0.1f, 1.5f);
        m.startRotation3D = false; m.startRotation = new ParticleSystem.MinMaxCurve(0f, 6.283185f);
        m.startColor = new ParticleSystem.MinMaxGradient(new Color(1, 1, 1, 0.14901961f), new Color(1, 1, 1, 0.29803923f));
        m.gravityModifier = 0f;
        m.simulationSpace = ParticleSystemSimulationSpace.Local;
        m.scalingMode = ParticleSystemScalingMode.Local;
        m.maxParticles = 50;
        m.cullingMode = ParticleSystemCullingMode.PauseAndCatchup;

        var em = ps.emission; em.enabled = true;
        em.rateOverTime = 50f;
        em.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)20, (short)20, 1, 10f) });

        var sh = ps.shape; sh.enabled = true;
        sh.shapeType = ParticleSystemShapeType.Box; sh.scale = new Vector3(18f, 10f, 0f);
        sh.position = Vector3.zero; sh.rotation = Vector3.zero;

        var vel = ps.velocityOverLifetime; vel.enabled = true; vel.space = ParticleSystemSimulationSpace.Local;
        vel.x = new ParticleSystem.MinMaxCurve(0.25f, 0.75f); vel.y = new ParticleSystem.MinMaxCurve(0f, 0f); vel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

        var col = ps.colorOverLifetime; col.enabled = true;
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                  new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.2f), new GradientAlphaKey(1f, 0.8f), new GradientAlphaKey(0f, 1f) });
        col.color = g;

        var cbs = ps.colorBySpeed; cbs.enabled = true; cbs.range = new Vector2(0.5f, 2f);
        var g2 = new Gradient();
        g2.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                   new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.48235294f, 1f) });
        cbs.color = g2;

        var rot = ps.rotationOverLifetime; rot.enabled = true; rot.separateAxes = false;
        rot.z = new ParticleSystem.MinMaxCurve(0.5235988f, 1.0471976f);

        var ts = ps.textureSheetAnimation; ts.enabled = true;
        ts.mode = ParticleSystemAnimationMode.Grid; ts.numTilesX = 2; ts.numTilesY = 2;
        ts.animation = ParticleSystemAnimationType.WholeSheet; ts.timeMode = ParticleSystemAnimationTimeMode.Lifetime;
        ts.frameOverTime = new ParticleSystem.MinMaxCurve(0f, 0.49975f);

        var r = go.GetComponent<ParticleSystemRenderer>();
        r.renderMode = ParticleSystemRenderMode.Billboard; r.alignment = ParticleSystemRenderSpace.View;
        r.sortMode = ParticleSystemSortMode.None; r.minParticleSize = 0f; r.maxParticleSize = 0.5f;
        r.sortingOrder = sortingOrder;              // the game's "UIEffect Default" layer draws after "UI Backword 1"
        r.enableGPUInstancing = true;
        var tex = UiBuilder.LoadTexture(System.IO.Path.Combine(System.IO.Path.Combine(UiBuilder.ExportDir, "textures"), "tex_common_bgparticle_01.png"));
        if (tex != null) { tex.wrapMode = TextureWrapMode.Clamp; tex.filterMode = FilterMode.Bilinear; }
        r.material = new Material(Shader.Find("Sifas/UiParticleAlphaBlended")) { mainTexture = tex };
        go.layer = UiBackground.Layer;
        go.SetActive(true);
    }
}
