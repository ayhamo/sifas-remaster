// Auto-generated from SIFAS bundle typetrees by gen_stubs.py. Do not edit by hand.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using SifasStubTypes;

namespace LLAS.Scene.Live.Components
{
    [Serializable] public partial class LightmapHolder : MonoBehaviour
    {
        public LightingScenarioData lightingScenariosData;
    }

    [Serializable] public partial class LiveCoreLossyScale : MonoBehaviour
    {
        public Vector3 offsetScale;
    }

    [Serializable] public partial class LiveCoreMemberAmbient : MonoBehaviour
    {
        public List<Material> materials;
    }

    [Serializable] public partial class LiveCoreMemberNodeScaling : MonoBehaviour
    {
        public string targetName;
        public List<NodeScaleValue> scaleValues;
        public List<NodeScaleValue> positionValues;
        public List<NodeScaleValue> rotationValues;
        public float heightScale;
    }

    [Serializable] public partial class LiveCoreMemberRimlight : MonoBehaviour
    {
        public List<Material> materials;
    }

    [Serializable] public partial class LiveCoreStageAmbient : MonoBehaviour
    {
        public List<Material> materials;
    }

    [Serializable] public partial class LiveCoreStageColoring : MonoBehaviour
    {
        public Material material;
        public Texture2D paletteTexture;
        public List<Texture> lightShaftTextures;
    }

    [Serializable] public partial class LiveCoreStageDisplay : MonoBehaviour
    {
        #pragma warning disable 0108, 0109   // hides Component.renderer in the editor compile only (CS0108 there, CS0109 in the player compile)
        public UnityEngine.Object renderer;
        #pragma warning restore 0108, 0109
        public List<StageDisplayMaterialReference> materialReferences;
        public Material material2DReference;
    }

    [Serializable] public partial class LiveCoreStageDisplayCamera : MonoBehaviour
    {
        public Camera displayCamera;
        public LLAS.Scene.Live.Components.LiveCoreStageDisplayCameraTraceSettings traceSettings;
    }

    [Serializable] public partial class LiveCoreStageDisplayCameraTraceSettings : ScriptableObject
    {
        public List<LiveDisplayCameraTracePattern> patterns;
    }

    [Serializable] public partial class LiveCoreStageEffect : MonoBehaviour
    {
        public LLAS.Scene.Live.Components.LiveCoreStageAmbient ambient;
        public List<LLAS.Scene.Live.Components.LiveCoreStageColoring> colorings;
        public List<LLAS.Scene.Live.Components.LiveCoreStageFlashLight> flashlights;
        public List<LLAS.Scene.Live.Components.LiveCoreStageDisplay> displays;
        public List<LLAS.Components.AxisBillboard.AxisBillboard> axisBillboards;
        public GameObject spotLightAreaPrefab;
        public List<GameObject> spotLightShaftPrefabs;
        public List<LLAS.Scene.Live.Components.LiveCoreStagePenlight> penlights;
        public LLAS.Scene.Live.Components.LiveCoreStageDisplayCamera displayCamera;
        public int displayCameraRTSize;
        public List<GameObject> memberShadowPrefabs;
        public List<LLAS.Scene.Live.Components.LivePropBasic> Props;
    }

    [Serializable] public partial class LiveCoreStageEmissive : MonoBehaviour
    {
        public List<Material> materials;
    }

    [Serializable] public partial class LiveCoreStageFlashLight : MonoBehaviour
    {
        public Material material;
        #pragma warning disable 0108, 0109   // hides Component.renderer in the editor compile only (CS0108 there, CS0109 in the player compile)
        public UnityEngine.Object renderer;
        #pragma warning restore 0108, 0109
    }

    [Serializable] public partial class LiveCoreStageModel : MonoBehaviour
    {
        public GameObject audiencesPoint;
        public LLAS.Scene.Live.Components.LiveCoreStageAmbient ambient;
        public List<LLAS.Scene.Live.Components.LiveCoreStageAmbient> ambients;
        public List<LLAS.Scene.Live.Components.LiveCoreStageEmissive> emissives;
    }

    [Serializable] public partial class LiveCoreStagePenlight : MonoBehaviour
    {
        public List<Material> materials;
    }

    // The game's hierarchy (dump.cs TypeDefIndex 14861-14868): LivePropBasic <- abstract LiveMemberPropBase <- Fan / MicrophoneStand /
    // Umbrella (/ TrailFan, not stubbed). It matters: the props' animation clips bind their clip* fields through the script
    // LiveMemberPropBase (e.g. ch0208_so2028 -> clipUV2Angle), and Unity only binds a component of that class or a subclass.
    // ambient / rimlight are inherited from LivePropBasic, as in the game.
    [Serializable] public abstract partial class LiveMemberPropBase : LivePropBasic
    {
    }

    [Serializable] public partial class LiveMemberPropFan : LiveMemberPropBase
    {
        public UnityEngine.Object meshRenderer;
        public float clipUV2Angle;
    }

    [Serializable] public partial class LiveMemberPropMicrophoneStand : LiveMemberPropBase
    {
        public List<LLAS.Scene.Live.Components.LivePropColoring> colors;
    }

    [Serializable] public partial class LiveMemberPropUmbrella : LiveMemberPropBase
    {
        public SkinnedMeshRenderer skinnedMeshRenderer;
        public float clipOpenWeight;
        public Color clipMainTintColor;
    }

    [Serializable] public partial class LivePropAmbient : MonoBehaviour
    {
        public List<Material> materials;
    }

    [Serializable] public partial class LivePropBasic : MonoBehaviour
    {
        public LLAS.Scene.Live.Components.LivePropAmbient ambient;
        public LLAS.Scene.Live.Components.LivePropRimlight rimlight;
    }

    [Serializable] public partial class LivePropColoring : MonoBehaviour
    {
        public Material material;
        public Texture2D paletteTexture;
        public List<Texture> lightShaftTextures;
    }

    [Serializable] public partial class LivePropRimlight : MonoBehaviour
    {
        public List<Material> materials;
    }

    [Serializable] public partial class LivePropScaler : MonoBehaviour
    {
        public Transform target;
    }

    [Serializable] public partial class MemberFacialAnimationDataTable : ScriptableObject
    {
        public List<AnimationData> datas;
    }

}
