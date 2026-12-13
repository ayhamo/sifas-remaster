// Auto-generated from SIFAS bundle typetrees by gen_stubs.py. Do not edit by hand.
// EXCEPTION (hand-added, re-add after regenerating): portCameraTargets + OnWillRenderObject below (port of 0x27BF944).
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using SifasStubTypes;

namespace LLAS.Components.AxisBillboard
{
    [Serializable] public partial class AxisBillboard : MonoBehaviour
    {
        // Port: cameraTargets (0x20), set only by Initialize 0x27BFF10 (PortStageComponents.Initialize). [NonSerialized] keeps the
        // bundle's serialized layout unchanged, so billboards that the game never Initialize()s keep null and never turn.
        [System.NonSerialized] public UnityEngine.Transform[] portCameraTargets;

        // AxisBillboard.OnWillRenderObject 0x27BF944: Unity sends it per camera that is about to draw this GameObject's renderer.
        // Target loop, then the split-screen SubCameraTransforms branch, then RunAxisBillboardY: global::PortStageComponents.
        void OnWillRenderObject()
        {
            global::PortStageComponents.OnWillRenderObject(transform, portCameraTargets, UnityEngine.Camera.current);
        }
    }

}
