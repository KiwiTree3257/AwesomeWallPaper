using UnityEngine;

namespace AwesomeWallpaper.DesktopInputBridge
{
    [DisallowMultipleComponent]
    public sealed class DesktopHubOcclusionFrameLimiter : MonoBehaviour
    {
        private static DesktopHubOcclusionFrameLimiter _instance;
        private static bool _automaticFrameLimitEnabled = true;
        private static int _occludedTargetFrameRate = 1;
        private UnityDesktopStateReceiver _receiver;
        private int _previousTargetFrameRate;
        private int _previousVSyncCount;
        private bool _hasAppliedLimit;

        public static bool AutomaticFrameLimitEnabled
        {
            get => _automaticFrameLimitEnabled;
            set
            {
                _automaticFrameLimitEnabled = value;
                if (_instance == null) return;
                if (!value) _instance.RestoreFrameRate();
                else if (_instance._receiver != null && _instance._receiver.IsDesktopOccluded) _instance.ApplyFrameRateLimit();
            }
        }

        public static int OccludedTargetFrameRate
        {
            get => _occludedTargetFrameRate;
            set
            {
                _occludedTargetFrameRate = Mathf.Max(1, value);
                if (_instance != null && _instance._hasAppliedLimit) Application.targetFrameRate = _occludedTargetFrameRate;
            }
        }

        private void Awake() { if (_instance != null && _instance != this) { Destroy(this); return; } _instance = this; }
        private void OnEnable()
        {
            _receiver = UnityDesktopStateReceiver.Instance;
            if (_receiver == null) return;
            _receiver.DesktopOcclusionChanged += OnDesktopOcclusionChanged;
            if (_receiver.HasDesktopOcclusionState) OnDesktopOcclusionChanged(_receiver.IsDesktopOccluded);
        }
        private void OnDisable() { if (_receiver != null) _receiver.DesktopOcclusionChanged -= OnDesktopOcclusionChanged; RestoreFrameRate(); _receiver = null; }
        private void OnDestroy() { if (_instance == this) _instance = null; }
        private void OnDesktopOcclusionChanged(bool occluded) { if (occluded && AutomaticFrameLimitEnabled) ApplyFrameRateLimit(); else RestoreFrameRate(); }
        private void ApplyFrameRateLimit()
        {
            if (!_hasAppliedLimit) { _previousTargetFrameRate = Application.targetFrameRate; _previousVSyncCount = QualitySettings.vSyncCount; _hasAppliedLimit = true; }
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = OccludedTargetFrameRate;
        }
        private void RestoreFrameRate()
        {
            if (!_hasAppliedLimit) return;
            Application.targetFrameRate = _previousTargetFrameRate;
            QualitySettings.vSyncCount = _previousVSyncCount;
            _hasAppliedLimit = false;
        }
    }
}
