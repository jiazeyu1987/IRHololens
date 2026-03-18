using UnityEngine;

namespace MRRegisterBridge
{
    // Lightweight runtime overlay for field testing and acceptance checks.
    public sealed class MRBridgeRuntimeStatus : MonoBehaviour
    {
        public MRRegisterBridgeClient bridgeClient;
        public bool showOverlay = true;
        public Vector2 offset = new Vector2(12f, 12f);
        public int fontSize = 14;
        public Color textColor = Color.white;

        private GUIStyle _style;

        private void OnGUI()
        {
            if (!showOverlay || bridgeClient == null)
            {
                return;
            }
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label)
                {
                    fontSize = Mathf.Max(10, fontSize)
                };
            }
            _style.normal.textColor = textColor;

            string state = bridgeClient.LastSystemState != null ? bridgeClient.LastSystemState.state : "N/A";
            float targetHz = bridgeClient.LastSystemState != null ? bridgeClient.LastSystemState.targetHz : 0f;
            float effectiveHz = bridgeClient.LastSystemState != null ? bridgeClient.LastSystemState.effectiveHz : 0f;
            float p95 = bridgeClient.LastSystemState != null ? bridgeClient.LastSystemState.latencyP95Ms : 0f;
            float watchdog = bridgeClient.LastSystemState != null ? bridgeClient.LastSystemState.watchdogReactionMs : -1f;

            string text =
                $"MRBridge Connected: {bridgeClient.IsConnected}\n" +
                $"State: {state}\n" +
                $"Hz target/effective: {targetHz:F1} / {effectiveHz:F3}\n" +
                $"Latency P95 (ms): {p95:F3}\n" +
                $"Watchdog reaction (ms): {watchdog:F3}\n" +
                $"Rx/Tx/Drop: {bridgeClient.RxMessageCount}/{bridgeClient.TxMessageCount}/{bridgeClient.DroppedIncomingCount}\n" +
                $"Clock offset (ms): {bridgeClient.EstimatedServerClockOffsetMs:F3}\n" +
                $"Last error: {bridgeClient.LastConnectionError}";

            GUI.Label(new Rect(offset.x, offset.y, 900f, 220f), text, _style);
        }
    }
}
