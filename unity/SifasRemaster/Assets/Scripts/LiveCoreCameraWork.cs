using UnityEngine;

namespace LLAS.Scene.Live.Components
{
    // Re-creation of the game's camera component. The MV camera clips animate this object's position,
    // Euler rotation, and the float "clipFov" (attribute hash 2282594708 = CRC32("clipFov")).
    // LateUpdate 0x2F63E40 -> CorrectFov 0x2F63E44: fov = clipFov, then aspectCorrector.Correct().
    // Script order: LiveCoreCameraWork and CameraAspectCorrector have m_ExecutionOrder 0 (MonoScript in apk globalgamemanagers.assets, read with UnityPy), so
    // no [DefaultExecutionOrder]; it is the only LateUpdate writer of the main camera's fieldOfView, and the post stack reads
    // it at render time, after every LateUpdate.
    public class LiveCoreCameraWork : MonoBehaviour
    {
        public float clipFov = 30f;          // .ctor 0x2F63F0C
        public Camera target;
        public CameraAspectCorrector aspectCorrector;

        void LateUpdate()
        {
            if (target == null) return;
            target.fieldOfView = clipFov;
            if (aspectCorrector != null) aspectCorrector.Correct();
        }
    }

    // CameraAspectCorrector (TypeDef 14807). Default mode Standard (.ctor 0x2F5E174 writes mode=1, defaultOrthographicSize=-1).
    public class CameraAspectCorrector : MonoBehaviour
    {
        public enum CorrectionMode { Raw = 0, Standard = 1, Everything = 2 }
        const float StandardAspect = 1.7777778f, MaxAspect = 2.1653333f, LimitCorrection = 0.75f;
        public Camera target;
        public CorrectionMode mode = CorrectionMode.Standard;
        float defaultOrthographicSize = -1f;
        public float Correction { get; private set; }

        public float Aspect { get { return target.aspect; } }

        // get_DefaultOrthographicSize 0x2F5DD98: captured from the camera on first use
        public float DefaultOrthographicSize
        {
            get { if (defaultOrthographicSize < 0f) defaultOrthographicSize = target.orthographicSize; return defaultOrthographicSize; }
        }

        // UpdateCorrection 0x2F5DE88
        public void UpdateCorrection()
        {
            switch (mode)
            {
                case CorrectionMode.Raw: Correction = 1f; break;
                case CorrectionMode.Everything: Correction = Mathf.Min(Aspect / MaxAspect, LimitCorrection); break;
                case CorrectionMode.Standard: Correction = Mathf.Clamp(Aspect / StandardAspect, LimitCorrection, 1f); break;
            }
        }

        // Correct 0x2F5DDE0
        public void Correct()
        {
            UpdateCorrection();
            target.fieldOfView = target.fieldOfView / Correction;
            target.orthographicSize = DefaultOrthographicSize / Correction;
        }
    }
}
