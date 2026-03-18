using UnityEngine;

namespace MRRegisterBridge
{
    public sealed class MRBridgePoseDriver : MonoBehaviour
    {
        [Header("Dependencies")]
        public MRRegisterBridgeClient bridgeClient;
        public Transform targetTransform;

        [Header("Apply Settings")]
        public bool applyOnTransformFrame = true;
        public bool scaleMillimeterToMeter = true;
        public Vector3 axisSign = new Vector3(1f, 1f, 1f);
        public bool applyRotation = true;
        public bool applyPosition = true;
        [Range(0f, 1f)] public float positionLerpFactor = 1f;
        [Range(0f, 1f)] public float rotationSlerpFactor = 1f;
        public bool freezeWhenSystemPaused = true;
        public float staleFrameTimeoutSeconds = 1.0f;
        public bool logStateChanges = false;

        private Matrix4x4 _latestMatrix = Matrix4x4.identity;
        private bool _hasNewPose;
        private float _lastFrameReceiveTime;
        private bool _systemPaused;
        private string _lastState = "";

        private void OnEnable()
        {
            if (targetTransform == null)
            {
                targetTransform = transform;
            }
            if (bridgeClient != null)
            {
                bridgeClient.TransformFrameReceived += OnTransformFrameReceived;
                bridgeClient.SystemStateReceived += OnSystemStateReceived;
            }
        }

        private void OnDisable()
        {
            if (bridgeClient != null)
            {
                bridgeClient.TransformFrameReceived -= OnTransformFrameReceived;
                bridgeClient.SystemStateReceived -= OnSystemStateReceived;
            }
        }

        private void LateUpdate()
        {
            if (!applyOnTransformFrame || targetTransform == null)
            {
                return;
            }
            if (freezeWhenSystemPaused && _systemPaused)
            {
                return;
            }
            if (_hasNewPose)
            {
                _hasNewPose = false;
                ApplyMatrix(_latestMatrix);
                return;
            }
            if (staleFrameTimeoutSeconds > 0f && Time.unscaledTime - _lastFrameReceiveTime > staleFrameTimeoutSeconds)
            {
                // Keep last stable pose when incoming frame is stale.
                return;
            }
        }

        private void OnTransformFrameReceived(TransformFrameMessage msg)
        {
            _latestMatrix = msg.matrix4x4;
            _hasNewPose = true;
            _lastFrameReceiveTime = Time.unscaledTime;
        }

        private void OnSystemStateReceived(SystemStateMessage state)
        {
            if (state == null)
            {
                return;
            }
            _lastState = state.state ?? "";
            _systemPaused = _lastState.StartsWith("PAUSED");
            if (logStateChanges)
            {
                Debug.Log($"[MRBridgePoseDriver] state={_lastState}, paused={_systemPaused}");
            }
        }

        public void ApplyMatrix(Matrix4x4 m)
        {
            Vector3 pos = new Vector3(
                m.m03 * axisSign.x,
                m.m13 * axisSign.y,
                m.m23 * axisSign.z);
            if (scaleMillimeterToMeter)
            {
                pos *= 0.001f;
            }

            Vector3 forward = new Vector3(m.m02 * axisSign.x, m.m12 * axisSign.y, m.m22 * axisSign.z);
            Vector3 up = new Vector3(m.m01 * axisSign.x, m.m11 * axisSign.y, m.m21 * axisSign.z);
            if (forward.sqrMagnitude < 1e-6f)
            {
                forward = targetTransform.forward;
            }
            if (up.sqrMagnitude < 1e-6f)
            {
                up = targetTransform.up;
            }
            Quaternion rot = Quaternion.LookRotation(forward.normalized, up.normalized);

            if (applyPosition)
            {
                if (positionLerpFactor >= 0.999f)
                {
                    targetTransform.position = pos;
                }
                else
                {
                    targetTransform.position = Vector3.Lerp(targetTransform.position, pos, Mathf.Clamp01(positionLerpFactor));
                }
            }
            if (applyRotation)
            {
                if (rotationSlerpFactor >= 0.999f)
                {
                    targetTransform.rotation = rot;
                }
                else
                {
                    targetTransform.rotation = Quaternion.Slerp(targetTransform.rotation, rot, Mathf.Clamp01(rotationSlerpFactor));
                }
            }
        }
    }
}
