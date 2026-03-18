using System.Collections.Generic;
using UnityEngine;

namespace MRRegisterBridge
{
    /// <summary>
    /// Controls coexistence between MRRegister bridge mode and legacy local services.
    /// </summary>
    public sealed class MRBridgeIntegrationController : MonoBehaviour
    {
        public enum BridgeMode
        {
            Auto = 0,
            ForceBridge = 1,
            ForceLegacy = 2,
        }

        [Header("Mode")]
        public BridgeMode mode = BridgeMode.Auto;
        public MRRegisterBridgeClient bridgeClient;
        public bool autoConnectWhenForceBridge = true;

        [Header("Legacy Services To Toggle")]
        public MonoBehaviour[] legacyComponents;
        public GameObject[] legacyObjects;

        [Header("Behavior")]
        public bool disableLegacyWhenBridgeActive = true;
        public bool restoreOriginalStateWhenLegacyActive = true;
        public bool verboseLog = true;

        private readonly Dictionary<MonoBehaviour, bool> _legacyComponentInitialState = new Dictionary<MonoBehaviour, bool>();
        private readonly Dictionary<GameObject, bool> _legacyObjectInitialState = new Dictionary<GameObject, bool>();
        private bool _lastBridgeActive;
        private bool _initialized;

        private void Start()
        {
            CaptureInitialStates();
            ApplyMode(force: true);
        }

        private void Update()
        {
            if (mode == BridgeMode.ForceBridge && autoConnectWhenForceBridge && bridgeClient != null && !bridgeClient.IsConnected)
            {
                bridgeClient.Connect();
            }

            ApplyMode(force: false);
        }

        private void CaptureInitialStates()
        {
            _legacyComponentInitialState.Clear();
            if (legacyComponents != null)
            {
                foreach (var component in legacyComponents)
                {
                    if (component != null && !_legacyComponentInitialState.ContainsKey(component))
                    {
                        _legacyComponentInitialState[component] = component.enabled;
                    }
                }
            }

            _legacyObjectInitialState.Clear();
            if (legacyObjects != null)
            {
                foreach (var obj in legacyObjects)
                {
                    if (obj != null && !_legacyObjectInitialState.ContainsKey(obj))
                    {
                        _legacyObjectInitialState[obj] = obj.activeSelf;
                    }
                }
            }

            _initialized = true;
        }

        private bool IsBridgeActive()
        {
            switch (mode)
            {
                case BridgeMode.ForceBridge:
                    return true;
                case BridgeMode.ForceLegacy:
                    return false;
                case BridgeMode.Auto:
                default:
                    return bridgeClient != null && bridgeClient.IsConnected;
            }
        }

        private void ApplyMode(bool force)
        {
            if (!_initialized)
            {
                CaptureInitialStates();
            }

            bool bridgeActive = IsBridgeActive();
            if (!force && bridgeActive == _lastBridgeActive)
            {
                return;
            }

            _lastBridgeActive = bridgeActive;
            bool shouldDisableLegacy = disableLegacyWhenBridgeActive && bridgeActive;

            ToggleLegacyComponents(disable: shouldDisableLegacy);
            ToggleLegacyObjects(disable: shouldDisableLegacy);

            if (verboseLog)
            {
                Debug.Log($"[MRBridgeIntegration] mode={mode}, bridgeActive={bridgeActive}, disableLegacy={shouldDisableLegacy}");
            }
        }

        private void ToggleLegacyComponents(bool disable)
        {
            if (legacyComponents == null)
            {
                return;
            }

            foreach (var component in legacyComponents)
            {
                if (component == null)
                {
                    continue;
                }

                if (disable)
                {
                    component.enabled = false;
                    continue;
                }

                if (restoreOriginalStateWhenLegacyActive && _legacyComponentInitialState.TryGetValue(component, out var initial))
                {
                    component.enabled = initial;
                }
            }
        }

        private void ToggleLegacyObjects(bool disable)
        {
            if (legacyObjects == null)
            {
                return;
            }

            foreach (var obj in legacyObjects)
            {
                if (obj == null)
                {
                    continue;
                }

                if (disable)
                {
                    obj.SetActive(false);
                    continue;
                }

                if (restoreOriginalStateWhenLegacyActive && _legacyObjectInitialState.TryGetValue(obj, out var initial))
                {
                    obj.SetActive(initial);
                }
            }
        }
    }
}

