using UnityEngine;

namespace MRRegisterBridge
{
    public sealed class MRBridgeDemoControls : MonoBehaviour
    {
        public MRRegisterBridgeClient bridgeClient;
        public bool printSystemState = true;

        private void OnEnable()
        {
            if (bridgeClient != null)
            {
                bridgeClient.SystemStateReceived += OnSystemStateReceived;
                bridgeClient.AckReceived += OnAckReceived;
                bridgeClient.ConnectionStateChanged += OnConnectionStateChanged;
                bridgeClient.HeartbeatReceived += OnHeartbeatReceived;
            }
        }

        private void OnDisable()
        {
            if (bridgeClient != null)
            {
                bridgeClient.SystemStateReceived -= OnSystemStateReceived;
                bridgeClient.AckReceived -= OnAckReceived;
                bridgeClient.ConnectionStateChanged -= OnConnectionStateChanged;
                bridgeClient.HeartbeatReceived -= OnHeartbeatReceived;
            }
        }

        public void Connect()
        {
            if (bridgeClient != null)
            {
                bridgeClient.Connect();
            }
        }

        public void Disconnect()
        {
            if (bridgeClient != null)
            {
                bridgeClient.Disconnect();
            }
        }

        public void StartStream()
        {
            if (bridgeClient != null)
            {
                bridgeClient.StartStream();
            }
        }

        public void StopStream()
        {
            if (bridgeClient != null)
            {
                bridgeClient.StopStream();
            }
        }

        public void PauseStream()
        {
            if (bridgeClient != null)
            {
                bridgeClient.PauseStream();
            }
        }

        public void ResumeStream()
        {
            if (bridgeClient != null)
            {
                bridgeClient.ResumeStream();
            }
        }

        private void OnSystemStateReceived(SystemStateMessage state)
        {
            if (!printSystemState)
            {
                return;
            }
            Debug.Log(
                $"[MRBridge] State={state.state}, clients={state.clientCount}, stream={state.streamingEnabled}, " +
                $"targetHz={state.targetHz}, effectiveHz={state.effectiveHz:F3}, p95={state.latencyP95Ms:F3}ms, " +
                $"watchdogReaction={state.watchdogReactionMs:F3}ms");
        }

        private void OnAckReceived(AckMessage ack)
        {
            Debug.Log($"[MRBridge] Ack cmdId={ack.cmdId} accepted={ack.accepted} message={ack.message}");
        }

        private void OnConnectionStateChanged(bool up, string reason)
        {
            Debug.Log($"[MRBridge] Connection up={up}, reason={reason}");
        }

        private void OnHeartbeatReceived(HeartbeatMessage hb)
        {
            if (bridgeClient == null || !printSystemState)
            {
                return;
            }
            Debug.Log(
                $"[MRBridge] Heartbeat from={hb.source}, serverTs={hb.timestampUnixMs}, " +
                $"clockOffset={bridgeClient.EstimatedServerClockOffsetMs:F3}ms");
        }
    }
}
